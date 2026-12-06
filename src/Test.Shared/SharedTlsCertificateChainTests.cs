namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.Settings;
    using CoreHttpMethod = WatsonWebserver.Core.HttpMethod;

    /// <summary>
    /// TLS certificate chain delivery: the server sends its leaf followed by the configured or PFX-supplied
    /// intermediates, never the root, on TCP and QUIC, and picks up replaced certificates on new connections.
    /// The client trusts only the test root and is given no intermediates of its own.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    public static class SharedTlsCertificateChainTests
    {
        private const string _Path = "/tls";

        /// <summary>
        /// Get the TLS certificate chain tests.
        /// </summary>
        /// <returns>Ordered shared test cases.</returns>
        public static IReadOnlyList<SharedNamedTestCase> GetTests()
        {
            List<SharedNamedTestCase> tests = new List<SharedNamedTestCase>();

            tests.Add(new SharedNamedTestCase("HTTP/1.1 :: SslCertificateChain intermediates are sent and the chain validates", TestHttp1ExplicitChainAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 :: SslCertificateChain intermediates are sent and the chain validates", TestHttp2ExplicitChainAsync));
            tests.Add(new SharedNamedTestCase("HTTP/3 :: SslCertificateChain intermediates are sent and the chain validates", TestHttp3ExplicitChainAsync));
            tests.Add(new SharedNamedTestCase("A self-signed root in SslCertificateChain is not sent", TestRootInChainNotSentAsync));
            tests.Add(new SharedNamedTestCase("PFX with password and root :: leaf has the key, chain holds only the intermediate, chain is sent", TestPfxWithPasswordAndRootAsync));
            tests.Add(new SharedNamedTestCase("PFX without password :: chain from the file is sent", TestPfxWithoutPasswordAsync));
            tests.Add(new SharedNamedTestCase("PFX :: assigning SslCertificate clears the chain loaded from the file", TestPfxChainClearedOnAssignAsync));
            tests.Add(new SharedNamedTestCase("PFX :: an explicit SslCertificateChain is kept when the file loads", TestPfxKeepsExplicitChainAsync));
            tests.Add(new SharedNamedTestCase("Hot swap :: new connections get the replaced certificate and chain", TestHotSwapAsync));
            tests.Add(new SharedNamedTestCase("Hot swap :: changing the SslCertificateChain collection in place applies to new connections", TestInPlaceChainChangeAsync));
            tests.Add(new SharedNamedTestCase("No chain :: self-signed leaf is served as before", TestNoChainSelfSignedAsync));

            return tests.ToArray();
        }

        #region Explicit-Chain

        private static Task TestHttp1ExplicitChainAsync()
        {
            return RunExplicitChainAsync(HttpVersion.Version11, false, false);
        }

        private static Task TestHttp2ExplicitChainAsync()
        {
            return RunExplicitChainAsync(HttpVersion.Version20, true, false);
        }

        private static async Task TestHttp3ExplicitChainAsync()
        {
            if (!Http3RawTestClient.IsAvailable())
            {
                Console.WriteLine("    QUIC is not available on this host; HTTP/3 chain delivery not exercised.");
                return;
            }

            await RunExplicitChainAsync(HttpVersion.Version30, true, true).ConfigureAwait(false);
        }

        private static async Task RunExplicitChainAsync(Version version, bool enableHttp2, bool enableHttp3)
        {
            using (TestCertificateChain chain = TestCertificateChain.Create("explicit"))
            using (LoopbackServerHost host = new LoopbackServerHost(true, enableHttp2, enableHttp3, ConfigureRoutes, settings => UseChain(settings, chain, false)))
            {
                await host.StartAsync().ConfigureAwait(false);

                using (TlsChainProbeClient client = new TlsChainProbeClient(chain.Root, version))
                {
                    TlsChainObservation observed = await client.GetAsync(Url(host)).ConfigureAwait(false);
                    AssertServedChain(observed, chain, version);
                }
            }
        }

        private static async Task TestRootInChainNotSentAsync()
        {
            using (TestCertificateChain chain = TestCertificateChain.Create("with-root"))
            using (LoopbackServerHost host = new LoopbackServerHost(true, false, false, ConfigureRoutes, settings => UseChain(settings, chain, true)))
            {
                await host.StartAsync().ConfigureAwait(false);

                using (TlsChainProbeClient client = new TlsChainProbeClient(chain.Root, HttpVersion.Version11))
                {
                    TlsChainObservation observed = await client.GetAsync(Url(host)).ConfigureAwait(false);
                    AssertServedChain(observed, chain, HttpVersion.Version11);
                }
            }
        }

        #endregion

        #region PFX

        private static Task TestPfxWithPasswordAndRootAsync()
        {
            return RunPfxAsync("pfx-pass", "s3cret!", true);
        }

        private static Task TestPfxWithoutPasswordAsync()
        {
            return RunPfxAsync("pfx-nopass", null, false);
        }

        private static async Task RunPfxAsync(string label, string password, bool includeRoot)
        {
            using (TestCertificateChain chain = TestCertificateChain.Create(label))
            {
                string pfxPath = WritePfx(chain, password, includeRoot);

                try
                {
                    // Settings-level checks first, on an independent instance.
                    SslSettings ssl = new SslSettings();
                    ssl.PfxCertificateFile = pfxPath;
                    ssl.PfxCertificatePassword = password;

                    X509Certificate2 loaded = ssl.SslCertificate;
                    AssertTrue(loaded != null, "The PFX should load a certificate.");
                    AssertTrue(loaded.HasPrivateKey, "The certificate loaded from the PFX should be the one with the private key.");
                    AssertEquals(chain.Leaf.Thumbprint, loaded.Thumbprint, "The loaded certificate should be the leaf.");

                    X509Certificate2Collection loadedChain = ssl.SslCertificateChain;
                    AssertTrue(loadedChain != null && loadedChain.Count == 1, "The chain loaded from the PFX should hold exactly one certificate. Actual: " + (loadedChain == null ? "null" : loadedChain.Count.ToString()));
                    AssertEquals(chain.Intermediate.Thumbprint, loadedChain[0].Thumbprint, "The chain loaded from the PFX should hold the intermediate and not the root.");

                    using (LoopbackServerHost host = new LoopbackServerHost(true, true, false, ConfigureRoutes, settings =>
                    {
                        settings.Ssl.SslCertificate = null;
                        settings.Ssl.PfxCertificateFile = pfxPath;
                        settings.Ssl.PfxCertificatePassword = password;
                    }))
                    {
                        await host.StartAsync().ConfigureAwait(false);

                        using (TlsChainProbeClient client = new TlsChainProbeClient(chain.Root, HttpVersion.Version11))
                        {
                            TlsChainObservation observed = await client.GetAsync(Url(host)).ConfigureAwait(false);
                            AssertServedChain(observed, chain, HttpVersion.Version11);
                        }

                        using (TlsChainProbeClient client = new TlsChainProbeClient(chain.Root, HttpVersion.Version20))
                        {
                            TlsChainObservation observed = await client.GetAsync(Url(host)).ConfigureAwait(false);
                            AssertServedChain(observed, chain, HttpVersion.Version20);
                        }
                    }
                }
                finally
                {
                    TryDelete(pfxPath);
                }
            }
        }

        private static Task TestPfxChainClearedOnAssignAsync()
        {
            using (TestCertificateChain chain = TestCertificateChain.Create("pfx-clear"))
            using (X509Certificate2 replacement = LoopbackCertificateFactory.Create("localhost"))
            {
                string pfxPath = WritePfx(chain, null, false);

                try
                {
                    SslSettings ssl = new SslSettings();
                    ssl.PfxCertificateFile = pfxPath;

                    AssertTrue(ssl.SslCertificate != null, "The PFX should load.");
                    AssertTrue(ssl.SslCertificateChain != null && ssl.SslCertificateChain.Count == 1, "The PFX chain should load.");

                    ssl.SslCertificate = replacement;
                    AssertTrue(ReferenceEquals(replacement, ssl.SslCertificate), "The assigned certificate should be returned.");
                    AssertTrue(ssl.SslCertificateChain == null, "Assigning SslCertificate should clear the intermediates that came from the PFX, which belong to the old leaf.");
                }
                finally
                {
                    TryDelete(pfxPath);
                }
            }

            return Task.CompletedTask;
        }

        private static Task TestPfxKeepsExplicitChainAsync()
        {
            using (TestCertificateChain chain = TestCertificateChain.Create("pfx-keep"))
            using (TestCertificateChain other = TestCertificateChain.Create("pfx-other"))
            {
                string pfxPath = WritePfx(chain, null, false);

                try
                {
                    X509Certificate2Collection explicitChain = new X509Certificate2Collection(other.Intermediate);

                    SslSettings ssl = new SslSettings();
                    ssl.SslCertificateChain = explicitChain;
                    ssl.PfxCertificateFile = pfxPath;

                    AssertEquals(chain.Leaf.Thumbprint, ssl.SslCertificate.Thumbprint, "The PFX leaf should load.");
                    AssertTrue(ReferenceEquals(explicitChain, ssl.SslCertificateChain), "A chain set by the caller should not be replaced by the PFX contents.");

                    ssl.SslCertificate = chain.Leaf;
                    AssertTrue(ReferenceEquals(explicitChain, ssl.SslCertificateChain), "Assigning SslCertificate should not clear a chain set by the caller.");
                }
                finally
                {
                    TryDelete(pfxPath);
                }
            }

            return Task.CompletedTask;
        }

        #endregion

        #region Hot-Swap

        private static async Task TestHotSwapAsync()
        {
            using (TestCertificateChain chainA = TestCertificateChain.Create("swap-a"))
            using (TestCertificateChain chainB = TestCertificateChain.Create("swap-b"))
            using (LoopbackServerHost host = new LoopbackServerHost(true, true, false, ConfigureRoutes, settings => UseChain(settings, chainA, false)))
            {
                await host.StartAsync().ConfigureAwait(false);

                using (TlsChainProbeClient openClient = new TlsChainProbeClient(chainA.Root, HttpVersion.Version20))
                {
                    TlsChainObservation before = await openClient.GetAsync(Url(host)).ConfigureAwait(false);
                    AssertServedChain(before, chainA, HttpVersion.Version20);

                    host.Server.Settings.Ssl.SslCertificate = chainB.Leaf;
                    host.Server.Settings.Ssl.SslCertificateChain = new X509Certificate2Collection(chainB.Intermediate);

                    using (TlsChainProbeClient newClient = new TlsChainProbeClient(chainB.Root, HttpVersion.Version20))
                    {
                        TlsChainObservation after = await newClient.GetAsync(Url(host)).ConfigureAwait(false);
                        AssertServedChain(after, chainB, HttpVersion.Version20);
                    }

                    // The connection opened before the swap keeps working on certificate A.
                    TlsChainObservation reused = await openClient.GetAsync(Url(host)).ConfigureAwait(false);
                    AssertEquals(1, reused.HandshakeCount, "The open connection should be reused without a new handshake.");
                    AssertEquals(200, reused.StatusCode, "The open connection should keep serving requests.");
                    AssertEquals(chainA.Leaf.Thumbprint, reused.LeafThumbprint, "The open connection should still be on certificate A.");
                }
            }
        }

        private static async Task TestInPlaceChainChangeAsync()
        {
            using (TestCertificateChain chainA = TestCertificateChain.Create("inplace-a"))
            using (TestCertificateChain chainB = TestCertificateChain.Create("inplace-b"))
            {
                X509Certificate2Collection shared = new X509Certificate2Collection(chainA.Intermediate);

                using (LoopbackServerHost host = new LoopbackServerHost(true, false, false, ConfigureRoutes, settings =>
                {
                    settings.Ssl.SslCertificate = chainA.Leaf;
                    settings.Ssl.SslCertificateChain = shared;
                }))
                {
                    await host.StartAsync().ConfigureAwait(false);

                    using (TlsChainProbeClient client = new TlsChainProbeClient(chainA.Root, HttpVersion.Version11))
                    {
                        AssertServedChain(await client.GetAsync(Url(host)).ConfigureAwait(false), chainA, HttpVersion.Version11);
                    }

                    // Same collection instance, new contents, then a new leaf.
                    shared.Clear();
                    shared.Add(chainB.Intermediate);
                    host.Server.Settings.Ssl.SslCertificate = chainB.Leaf;

                    using (TlsChainProbeClient client = new TlsChainProbeClient(chainB.Root, HttpVersion.Version11))
                    {
                        AssertServedChain(await client.GetAsync(Url(host)).ConfigureAwait(false), chainB, HttpVersion.Version11);
                    }
                }
            }
        }

        #endregion

        #region No-Chain

        private static async Task TestNoChainSelfSignedAsync()
        {
            using (LoopbackServerHost host = new LoopbackServerHost(true, true, false, ConfigureRoutes))
            {
                await host.StartAsync().ConfigureAwait(false);

                X509Certificate2 selfSigned = host.Server.Settings.Ssl.SslCertificate;
                AssertTrue(host.Server.Settings.Ssl.SslCertificateChain == null, "No chain should be configured by default.");

                Version[] versions = new Version[] { HttpVersion.Version11, HttpVersion.Version20 };
                foreach (Version version in versions)
                {
                    using (TlsChainProbeClient client = new TlsChainProbeClient(selfSigned, version))
                    {
                        TlsChainObservation observed = await client.GetAsync(Url(host)).ConfigureAwait(false);
                        AssertEquals(200, observed.StatusCode, "The request should succeed. " + observed.ToString());
                        AssertEquals(version, observed.ProtocolVersion, "The response version should match. " + observed.ToString());
                        AssertEquals(selfSigned.Thumbprint, observed.LeafThumbprint, "The self-signed certificate should be served. " + observed.ToString());
                        AssertEquals(0, observed.SentThumbprints.Count, "Nothing should be sent after a self-signed leaf. " + observed.ToString());
                        AssertTrue(observed.ChainBuilds, "The self-signed certificate should validate when trusted directly. " + observed.ToString());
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

        private static void UseChain(WebserverSettings settings, TestCertificateChain chain, bool includeRoot)
        {
            X509Certificate2Collection intermediates = new X509Certificate2Collection(chain.Intermediate);
            if (includeRoot) intermediates.Add(chain.Root);

            settings.Ssl.SslCertificate = chain.Leaf;
            settings.Ssl.SslCertificateChain = intermediates;
        }

        private static string Url(LoopbackServerHost host)
        {
            return "https://127.0.0.1:" + host.Port.ToString() + _Path;
        }

        private static void AssertServedChain(TlsChainObservation observed, TestCertificateChain chain, Version version)
        {
            string detail = " " + observed.ToString();

            AssertEquals(200, observed.StatusCode, "The request should succeed." + detail);
            AssertEquals(version, observed.ProtocolVersion, "The response should use the requested HTTP version." + detail);
            AssertEquals(chain.Leaf.Thumbprint, observed.LeafThumbprint, "The configured leaf should be served." + detail);
            AssertTrue(observed.SentThumbprints.Contains(chain.Intermediate.Thumbprint), "The intermediate should be sent after the leaf." + detail);
            AssertTrue(!observed.SentThumbprints.Contains(chain.Root.Thumbprint), "The root should not be sent." + detail);
            AssertEquals(1, observed.SentThumbprints.Count, "Exactly one certificate should follow the leaf." + detail);
            AssertTrue(observed.ChainBuilds, "A client that trusts only the root should build the chain from what the server sent." + detail);
        }

        private static string WritePfx(TestCertificateChain chain, string password, bool includeRoot)
        {
            string path = Path.Combine(Path.GetTempPath(), "watson-tls-chain-" + Guid.NewGuid().ToString("N") + ".pfx");
            File.WriteAllBytes(path, chain.ExportPfx(password, includeRoot));
            return path;
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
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
