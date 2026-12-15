namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Net.Security;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.Settings;
    using CoreHttpMethod = WatsonWebserver.Core.HttpMethod;

    /// <summary>
    /// Per-handshake certificate selection (<see cref="SslSettings.CertificateSelector"/>): the certificate is
    /// chosen by the server name the client sends, a null answer falls back to the configured certificate, the
    /// selector may await, and a selector that throws or times out fails only its own handshake.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    public static class SharedTlsCertificateSelectorTests
    {
        private const string _Path = "/tls";

        /// <summary>
        /// Get the TLS certificate selector tests.
        /// </summary>
        /// <returns>Ordered shared test cases.</returns>
        public static IReadOnlyList<SharedNamedTestCase> GetTests()
        {
            List<SharedNamedTestCase> tests = new List<SharedNamedTestCase>();

            tests.Add(new SharedNamedTestCase("Settings :: CertificateSelector defaults to null and the timeout to 30000 ms, clamped", TestSettingsDefaultsAsync));
            tests.Add(new SharedNamedTestCase("HTTP/1.1 :: the certificate is selected by SNI and its chain is sent", TestHttp1SelectsBySniAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 :: the certificate is selected by SNI and ALPN still negotiates h2", TestHttp2SelectsBySniAsync));
            tests.Add(new SharedNamedTestCase("HTTP/3 :: the QUIC listener calls the selector with IsQuic", TestHttp3SelectorAsync));
            tests.Add(new SharedNamedTestCase("Context :: server name, endpoints, and an empty name for an IP connection", TestContextValuesAsync));
            tests.Add(new SharedNamedTestCase("Null answer :: SslCertificate and SslCertificateChain are served as before", TestNullFallsBackAsync));
            tests.Add(new SharedNamedTestCase("Async :: a selector that completes later is awaited by the handshake", TestAsyncSelectorAsync));
            tests.Add(new SharedNamedTestCase("Failure :: a throwing selector fails that handshake only, the listener keeps serving", TestThrowingSelectorAsync));
            tests.Add(new SharedNamedTestCase("Failure :: a selector over CertificateSelectorTimeoutMs fails with TimeoutException, the listener keeps serving", TestTimedOutSelectorAsync));
            tests.Add(new SharedNamedTestCase("Runtime :: assigning and clearing the selector applies to new handshakes; open connections keep theirs", TestRuntimeAssignmentAsync));

            return tests.ToArray();
        }

        #region Settings

        private static Task TestSettingsDefaultsAsync()
        {
            SslSettings ssl = new SslSettings();
            AssertTrue(ssl.CertificateSelector == null, "CertificateSelector should default to null.");
            AssertEquals(30000, ssl.CertificateSelectorTimeoutMs, "CertificateSelectorTimeoutMs default.");

            ssl.CertificateSelectorTimeoutMs = 1;
            AssertEquals(SslSettings.MinCertificateSelectorTimeoutMs, ssl.CertificateSelectorTimeoutMs, "The timeout should clamp to the minimum.");

            ssl.CertificateSelectorTimeoutMs = Int32.MaxValue;
            AssertEquals(SslSettings.MaxCertificateSelectorTimeoutMs, ssl.CertificateSelectorTimeoutMs, "The timeout should clamp to the maximum.");

            ssl.CertificateSelectorTimeoutMs = 2500;
            AssertEquals(2500, ssl.CertificateSelectorTimeoutMs, "An in-range timeout should be kept.");
            return Task.CompletedTask;
        }

        #endregion

        #region Selection

        private static Task TestHttp1SelectsBySniAsync()
        {
            return RunSelectsBySniAsync(HttpVersion.Version11, false);
        }

        private static Task TestHttp2SelectsBySniAsync()
        {
            return RunSelectsBySniAsync(HttpVersion.Version20, true);
        }

        private static async Task RunSelectsBySniAsync(Version version, bool enableHttp2)
        {
            using (TestCertificateChain alpha = TestCertificateChain.Create("sni-alpha"))
            using (TestCertificateChain beta = TestCertificateChain.Create("sni-beta"))
            using (TestCertificateChain fallback = TestCertificateChain.Create("sni-default"))
            {
                SslStreamCertificateContext alphaContext = ContextFor(alpha);
                SslStreamCertificateContext betaContext = ContextFor(beta);

                using (LoopbackServerHost host = new LoopbackServerHost(true, enableHttp2, false, ConfigureRoutes, settings =>
                {
                    UseChain(settings, fallback);
                    settings.Ssl.CertificateSelector = (SslCertificateSelectionContext context, CancellationToken token) =>
                    {
                        if (String.Equals(context.ServerName, "alpha.test", StringComparison.OrdinalIgnoreCase)) return new ValueTask<SslStreamCertificateContext>(alphaContext);
                        if (String.Equals(context.ServerName, "beta.test", StringComparison.OrdinalIgnoreCase)) return new ValueTask<SslStreamCertificateContext>(betaContext);
                        return new ValueTask<SslStreamCertificateContext>((SslStreamCertificateContext)null);
                    };
                }))
                {
                    await host.StartAsync().ConfigureAwait(false);

                    await ExpectChainAsync(host, "alpha.test", alpha, version).ConfigureAwait(false);
                    await ExpectChainAsync(host, "beta.test", beta, version).ConfigureAwait(false);
                    await ExpectChainAsync(host, "other.test", fallback, version).ConfigureAwait(false);
                }
            }
        }

        private static async Task TestHttp3SelectorAsync()
        {
            if (!Http3RawTestClient.IsAvailable())
            {
                Console.WriteLine("    QUIC is not available on this host; HTTP/3 certificate selection not exercised.");
                return;
            }

            using (TestCertificateChain quic = TestCertificateChain.Create("sni-quic"))
            using (TestCertificateChain fallback = TestCertificateChain.Create("sni-quic-default"))
            {
                SslStreamCertificateContext quicContext = ContextFor(quic);
                int quicCalls = 0;

                using (LoopbackServerHost host = new LoopbackServerHost(true, true, true, ConfigureRoutes, settings =>
                {
                    UseChain(settings, fallback);
                    settings.Ssl.CertificateSelector = (SslCertificateSelectionContext context, CancellationToken token) =>
                    {
                        if (!context.IsQuic) return new ValueTask<SslStreamCertificateContext>((SslStreamCertificateContext)null);
                        Interlocked.Increment(ref quicCalls);
                        return new ValueTask<SslStreamCertificateContext>(quicContext);
                    };
                }))
                {
                    await host.StartAsync().ConfigureAwait(false);

                    using (TlsChainProbeClient client = new TlsChainProbeClient(quic.Root, HttpVersion.Version30))
                    {
                        TlsChainObservation observed = await client.GetAsync("https://127.0.0.1:" + host.Port.ToString() + _Path).ConfigureAwait(false);
                        AssertServedChain(observed, quic, HttpVersion.Version30);
                    }

                    AssertTrue(Volatile.Read(ref quicCalls) >= 1, "The QUIC handshake should call the selector with IsQuic set.");

                    using (TlsChainProbeClient client = new TlsChainProbeClient(fallback.Root, HttpVersion.Version20))
                    {
                        TlsChainObservation observed = await client.GetAsync("https://127.0.0.1:" + host.Port.ToString() + _Path).ConfigureAwait(false);
                        AssertServedChain(observed, fallback, HttpVersion.Version20);
                    }
                }
            }
        }

        private static async Task TestContextValuesAsync()
        {
            using (TestCertificateChain fallback = TestCertificateChain.Create("sni-context"))
            {
                ConcurrentQueue<SslCertificateSelectionContext> seen = new ConcurrentQueue<SslCertificateSelectionContext>();

                using (LoopbackServerHost host = new LoopbackServerHost(true, false, false, ConfigureRoutes, settings =>
                {
                    UseChain(settings, fallback);
                    settings.Ssl.CertificateSelector = (SslCertificateSelectionContext context, CancellationToken token) =>
                    {
                        seen.Enqueue(context);
                        return new ValueTask<SslStreamCertificateContext>((SslStreamCertificateContext)null);
                    };
                }))
                {
                    await host.StartAsync().ConfigureAwait(false);

                    await ExpectChainAsync(host, "Context.Example.Test", fallback, HttpVersion.Version11).ConfigureAwait(false);

                    using (TlsChainProbeClient client = new TlsChainProbeClient(fallback.Root, HttpVersion.Version11))
                    {
                        TlsChainObservation observed = await client.GetAsync("https://127.0.0.1:" + host.Port.ToString() + _Path).ConfigureAwait(false);
                        AssertServedChain(observed, fallback, HttpVersion.Version11);
                    }

                    SslCertificateSelectionContext[] contexts = seen.ToArray();
                    AssertEquals(2, contexts.Length, "One selector call per handshake.");

                    SslCertificateSelectionContext named = contexts[0];
                    AssertTrue(String.Equals(named.ServerName, "context.example.test", StringComparison.OrdinalIgnoreCase), "The SNI server name should be passed. Got: " + named.ServerName);
                    AssertEquals(named.ServerName, named.ClientHello.ServerName, "ServerName should match the client hello.");
                    AssertTrue(!named.IsQuic, "A TCP handshake is not QUIC.");
                    AssertTrue(named.LocalEndPoint != null && named.LocalEndPoint.Port == host.Port, "The local endpoint should be the listener's.");
                    AssertTrue(named.RemoteEndPoint != null && IPAddress.IsLoopback(named.RemoteEndPoint.Address), "The remote endpoint should be the loopback client.");

                    SslCertificateSelectionContext unnamed = contexts[1];
                    AssertEquals(String.Empty, unnamed.ServerName, "A client connecting to an IP literal sends no server name.");
                    AssertTrue(unnamed.LocalEndPoint != null && IPAddress.IsLoopback(unnamed.LocalEndPoint.Address), "The local address should be available to choose an IP certificate.");
                }
            }
        }

        private static async Task TestNullFallsBackAsync()
        {
            using (TestCertificateChain fallback = TestCertificateChain.Create("sni-null"))
            {
                int calls = 0;

                using (LoopbackServerHost host = new LoopbackServerHost(true, true, false, ConfigureRoutes, settings =>
                {
                    UseChain(settings, fallback);
                    settings.Ssl.CertificateSelector = (SslCertificateSelectionContext context, CancellationToken token) =>
                    {
                        Interlocked.Increment(ref calls);
                        return new ValueTask<SslStreamCertificateContext>((SslStreamCertificateContext)null);
                    };
                }))
                {
                    await host.StartAsync().ConfigureAwait(false);

                    await ExpectChainAsync(host, "any.test", fallback, HttpVersion.Version11).ConfigureAwait(false);
                    await ExpectChainAsync(host, "any.test", fallback, HttpVersion.Version20).ConfigureAwait(false);
                    AssertEquals(2, Volatile.Read(ref calls), "The selector should run once per handshake.");
                }
            }
        }

        private static async Task TestAsyncSelectorAsync()
        {
            using (TestCertificateChain selected = TestCertificateChain.Create("sni-async"))
            using (TestCertificateChain fallback = TestCertificateChain.Create("sni-async-default"))
            {
                SslStreamCertificateContext selectedContext = ContextFor(selected);

                using (LoopbackServerHost host = new LoopbackServerHost(true, true, false, ConfigureRoutes, settings =>
                {
                    UseChain(settings, fallback);
                    settings.Ssl.CertificateSelector = async (SslCertificateSelectionContext context, CancellationToken token) =>
                    {
                        await Task.Delay(300, token).ConfigureAwait(false);
                        return selectedContext;
                    };
                }))
                {
                    await host.StartAsync().ConfigureAwait(false);
                    await ExpectChainAsync(host, "slow.test", selected, HttpVersion.Version20).ConfigureAwait(false);
                }
            }
        }

        #endregion

        #region Failures

        private static async Task TestThrowingSelectorAsync()
        {
            using (TestCertificateChain good = TestCertificateChain.Create("sni-throw-good"))
            using (TestCertificateChain fallback = TestCertificateChain.Create("sni-throw-default"))
            {
                SslStreamCertificateContext goodContext = ContextFor(good);
                ConcurrentQueue<Exception> reported = new ConcurrentQueue<Exception>();

                using (LoopbackServerHost host = new LoopbackServerHost(true, true, false, ConfigureRoutes, settings =>
                {
                    UseChain(settings, fallback);
                    settings.Ssl.CertificateSelector = (SslCertificateSelectionContext context, CancellationToken token) =>
                    {
                        if (context.ServerName == "boom.test") throw new InvalidOperationException("selector failure for test");
                        return new ValueTask<SslStreamCertificateContext>(goodContext);
                    };
                }))
                {
                    host.Server.Events.ExceptionEncountered += (object sender, ExceptionEventArgs args) => reported.Enqueue(args.Exception);
                    await host.StartAsync().ConfigureAwait(false);

                    await ExpectHandshakeFailureAsync(host, "boom.test", fallback).ConfigureAwait(false);
                    await ExpectChainAsync(host, "fine.test", good, HttpVersion.Version20).ConfigureAwait(false);
                    await ExpectChainAsync(host, "fine.test", good, HttpVersion.Version11).ConfigureAwait(false);

                    AssertTrue(await WaitForAsync(() => ContainsException<InvalidOperationException>(reported)).ConfigureAwait(false),
                        "The selector's exception should be reported through ExceptionEncountered.");
                }
            }
        }

        private static async Task TestTimedOutSelectorAsync()
        {
            using (TestCertificateChain good = TestCertificateChain.Create("sni-timeout-good"))
            using (TestCertificateChain fallback = TestCertificateChain.Create("sni-timeout-default"))
            {
                SslStreamCertificateContext goodContext = ContextFor(good);
                ConcurrentQueue<Exception> reported = new ConcurrentQueue<Exception>();

                using (LoopbackServerHost host = new LoopbackServerHost(true, false, false, ConfigureRoutes, settings =>
                {
                    UseChain(settings, fallback);
                    settings.Ssl.CertificateSelectorTimeoutMs = 300;
                    settings.Ssl.CertificateSelector = async (SslCertificateSelectionContext context, CancellationToken token) =>
                    {
                        if (context.ServerName == "hang.test")
                        {
                            // Ignores the token on purpose: Watson must abandon it at the timeout.
                            await Task.Delay(10000, CancellationToken.None).ConfigureAwait(false);
                        }

                        return goodContext;
                    };
                }))
                {
                    host.Server.Events.ExceptionEncountered += (object sender, ExceptionEventArgs args) => reported.Enqueue(args.Exception);
                    await host.StartAsync().ConfigureAwait(false);

                    DateTime started = DateTime.UtcNow;
                    await ExpectHandshakeFailureAsync(host, "hang.test", fallback).ConfigureAwait(false);
                    AssertTrue(DateTime.UtcNow - started < TimeSpan.FromSeconds(8), "The handshake should fail at the selector timeout, not wait for the selector.");

                    await ExpectChainAsync(host, "fine.test", good, HttpVersion.Version11).ConfigureAwait(false);

                    AssertTrue(await WaitForAsync(() => ContainsException<TimeoutException>(reported)).ConfigureAwait(false),
                        "The timeout should be reported as a TimeoutException.");
                }
            }
        }

        #endregion

        #region Runtime

        private static async Task TestRuntimeAssignmentAsync()
        {
            using (TestCertificateChain selected = TestCertificateChain.Create("sni-runtime-selected"))
            using (TestCertificateChain fallback = TestCertificateChain.Create("sni-runtime-default"))
            {
                SslStreamCertificateContext selectedContext = ContextFor(selected);

                using (LoopbackServerHost host = new LoopbackServerHost(true, true, false, ConfigureRoutes, settings => UseChain(settings, fallback)))
                {
                    await host.StartAsync().ConfigureAwait(false);

                    await ExpectChainAsync(host, "runtime.test", fallback, HttpVersion.Version20).ConfigureAwait(false);

                    host.Server.Settings.Ssl.CertificateSelector = (SslCertificateSelectionContext context, CancellationToken token) =>
                        new ValueTask<SslStreamCertificateContext>(selectedContext);

                    using (TlsChainProbeClient open = new TlsChainProbeClient(selected.Root, HttpVersion.Version20, host.Port))
                    {
                        AssertServedChain(await open.GetAsync(UrlFor(host, "runtime.test")).ConfigureAwait(false), selected, HttpVersion.Version20);

                        host.Server.Settings.Ssl.CertificateSelector = null;
                        await ExpectChainAsync(host, "runtime.test", fallback, HttpVersion.Version20).ConfigureAwait(false);

                        TlsChainObservation reused = await open.GetAsync(UrlFor(host, "runtime.test")).ConfigureAwait(false);
                        AssertEquals(1, reused.HandshakeCount, "The open connection should be reused without a new handshake.");
                        AssertEquals(200, reused.StatusCode, "The open connection should keep serving requests.");
                        AssertEquals(selected.Leaf.Thumbprint, reused.LeafThumbprint, "The open connection should keep the selected certificate.");
                    }
                }
            }
        }

        #endregion

        #region Helpers

        private static void ConfigureRoutes(Webserver server)
        {
            server.Routes.PreAuthentication.Static.Add(CoreHttpMethod.GET, _Path, async (HttpContextBase ctx) =>
            {
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "text/plain";
                await ctx.Response.Send("ok", ctx.Token).ConfigureAwait(false);
            });
        }

        private static void UseChain(WebserverSettings settings, TestCertificateChain chain)
        {
            settings.Ssl.SslCertificate = chain.Leaf;
            settings.Ssl.SslCertificateChain = new X509Certificate2Collection(chain.Intermediate);
        }

        private static SslStreamCertificateContext ContextFor(TestCertificateChain chain)
        {
            return SslStreamCertificateContext.Create(chain.Leaf, new X509Certificate2Collection(chain.Intermediate), true);
        }

        private static string UrlFor(LoopbackServerHost host, string serverName)
        {
            return "https://" + serverName + ":" + host.Port.ToString() + _Path;
        }

        private static async Task ExpectChainAsync(LoopbackServerHost host, string serverName, TestCertificateChain chain, Version version)
        {
            using (TlsChainProbeClient client = new TlsChainProbeClient(chain.Root, version, host.Port))
            {
                TlsChainObservation observed = await client.GetAsync(UrlFor(host, serverName)).ConfigureAwait(false);
                AssertServedChain(observed, chain, version);
            }
        }

        private static async Task ExpectHandshakeFailureAsync(LoopbackServerHost host, string serverName, TestCertificateChain anyRoot)
        {
            using (TlsChainProbeClient client = new TlsChainProbeClient(anyRoot.Root, HttpVersion.Version11, host.Port))
            {
                try
                {
                    TlsChainObservation observed = await client.GetAsync(UrlFor(host, serverName)).ConfigureAwait(false);
                    throw new InvalidOperationException("The handshake for " + serverName + " should have failed. " + observed.ToString());
                }
                catch (HttpRequestException)
                {
                }
            }
        }

        private static bool ContainsException<T>(ConcurrentQueue<Exception> reported) where T : Exception
        {
            foreach (Exception e in reported)
            {
                for (Exception current = e; current != null; current = current.InnerException)
                {
                    if (current is T) return true;
                }
            }

            return false;
        }

        private static async Task<bool> WaitForAsync(Func<bool> condition)
        {
            for (int i = 0; i < 50; i++)
            {
                if (condition()) return true;
                await Task.Delay(100).ConfigureAwait(false);
            }

            return condition();
        }

        private static void AssertServedChain(TlsChainObservation observed, TestCertificateChain chain, Version version)
        {
            string detail = " " + observed.ToString();

            AssertEquals(200, observed.StatusCode, "The request should succeed." + detail);
            AssertEquals(version, observed.ProtocolVersion, "The response should use the requested HTTP version." + detail);
            AssertEquals(chain.Leaf.Thumbprint, observed.LeafThumbprint, "The expected leaf should be served." + detail);
            AssertTrue(observed.SentThumbprints.Contains(chain.Intermediate.Thumbprint), "The intermediate should be sent after the leaf." + detail);
            AssertTrue(!observed.SentThumbprints.Contains(chain.Root.Thumbprint), "The root should not be sent." + detail);
            AssertTrue(observed.ChainBuilds, "A client that trusts only the root should build the chain." + detail);
        }

        private static void AssertTrue(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void AssertEquals<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new InvalidOperationException(message + " Expected: " + Convert.ToString(expected) + " Actual: " + Convert.ToString(actual));
            }
        }

        #endregion
    }
}
