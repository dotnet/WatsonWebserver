namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using CoreHttpMethod = WatsonWebserver.Core.HttpMethod;

    /// <summary>
    /// Response.Send(long, Stream) owns the supplied stream and disposes it however the send ends, on every protocol,
    /// but leaves the request body stream, which belongs to the connection, open.
    /// </summary>
    public static class SharedResponseStreamDisposalTests
    {
        private const string _Path = "/stream";

        /// <summary>
        /// Get the response stream disposal tests.
        /// </summary>
        /// <returns>Ordered shared test cases.</returns>
        public static IReadOnlyList<SharedNamedTestCase> GetTests()
        {
            List<SharedNamedTestCase> tests = new List<SharedNamedTestCase>();

            foreach (Version version in new Version[] { HttpVersion.Version11, HttpVersion.Version20, HttpVersion.Version30 })
            {
                Version captured = version;
                string prefix = "HTTP/" + (version.Major == 1 ? "1.1" : version.Major.ToString()) + " :: ";

                Add(tests, prefix + "stream is disposed after a complete response", captured, host => TestCompleteAsync(host, captured, true));
                Add(tests, prefix + "non-seekable stream is disposed after a complete response", captured, host => TestCompleteAsync(host, captured, false));
                Add(tests, prefix + "stream is disposed when the content length is zero", captured, host => TestNoBodyAsync(host, captured, "GET", 0, 200));
                Add(tests, prefix + "stream is disposed for a HEAD response", captured, host => TestNoBodyAsync(host, captured, "HEAD", 1000, 200));
                Add(tests, prefix + "stream is disposed for a 204 response", captured, host => TestNoBodyAsync(host, captured, "GET", 1000, 204));
                Add(tests, prefix + "stream is disposed when reading it fails", captured, host => TestReadFailureAsync(host, captured));
                Add(tests, prefix + "stream is disposed when the client abandons the download", captured, host => TestClientAbandonsAsync(host, captured));
                Add(tests, prefix + "stream is disposed when the send is rejected", captured, host => TestRejectedSendAsync(host, captured));
                Add(tests, prefix + "request body passed to Send leaves the connection usable", captured, host => TestRequestBodyAsync(host, captured));
            }

            return tests.ToArray();
        }

        private static void Add(List<SharedNamedTestCase> tests, string name, Version version, Func<LoopbackServerHost, Task> test)
        {
            tests.Add(new SharedNamedTestCase(name, async () =>
            {
                bool http3 = version == HttpVersion.Version30;
                if (http3 && !Http3RawTestClient.IsAvailable())
                {
                    Console.WriteLine("    QUIC is not available on this host; HTTP/3 stream disposal not exercised.");
                    return;
                }

                using (LoopbackServerHost host = new LoopbackServerHost(true, version != HttpVersion.Version11, http3, server => { }))
                {
                    await host.StartAsync().ConfigureAwait(false);
                    await test(host).ConfigureAwait(false);
                }
            }));
        }

        private static async Task TestCompleteAsync(LoopbackServerHost host, Version version, bool canSeek)
        {
            DisposalTrackingStream stream = new DisposalTrackingStream(200000, canSeek);
            Serve(host, CoreHttpMethod.GET, ctx => ctx.Response.Send(200000, stream, ctx.Token));

            using (HttpClient client = CreateClient(host))
            using (HttpResponseMessage response = await client.SendAsync(Request(version, "GET")).ConfigureAwait(false))
            {
                AssertTrue(response.Version == version, "negotiated " + response.Version);
                AssertTrue((await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false)).Length == 200000, "complete body");
            }

            await AssertDisposedAsync(stream).ConfigureAwait(false);
        }

        private static async Task TestNoBodyAsync(LoopbackServerHost host, Version version, string method, long length, int status)
        {
            DisposalTrackingStream stream = new DisposalTrackingStream(length);
            Serve(host, method == "HEAD" ? CoreHttpMethod.HEAD : CoreHttpMethod.GET, ctx =>
            {
                ctx.Response.StatusCode = status;
                return ctx.Response.Send(length, stream, ctx.Token);
            });

            using (HttpClient client = CreateClient(host))
            using (HttpResponseMessage response = await client.SendAsync(Request(version, method)).ConfigureAwait(false))
            {
                AssertTrue((int)response.StatusCode == status, "status " + (int)response.StatusCode);
                AssertTrue((await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false)).Length == 0, "empty body");
            }

            await AssertDisposedAsync(stream).ConfigureAwait(false);
        }

        private static async Task TestReadFailureAsync(LoopbackServerHost host, Version version)
        {
            DisposalTrackingStream stream = new DisposalTrackingStream(1000000, true, 100000);
            Serve(host, CoreHttpMethod.GET, ctx => ctx.Response.Send(1000000, stream, ctx.Token));

            using (HttpClient client = CreateClient(host))
            {
                try
                {
                    using (HttpResponseMessage response = await client.SendAsync(Request(version, "GET")).ConfigureAwait(false))
                    {
                        await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (e is HttpRequestException || e is IOException || e is OperationCanceledException)
                {
                    // The response is cut off; the client reports that differently on each protocol. Disposing the
                    // client below also ends responses that the server left incomplete.
                }
            }

            await AssertDisposedAsync(stream).ConfigureAwait(false);
        }

        private static async Task TestClientAbandonsAsync(LoopbackServerHost host, Version version)
        {
            // Far larger than any buffer or flow-control window, so the server is still sending when the client leaves.
            long length = 1024L * 1024 * 1024;
            DisposalTrackingStream stream = new DisposalTrackingStream(length);
            Serve(host, CoreHttpMethod.GET, ctx => ctx.Response.Send(length, stream, ctx.Token));

            using (HttpClient client = CreateClient(host))
            using (HttpResponseMessage response = await client.SendAsync(Request(version, "GET"), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
            using (Stream body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            {
                AssertTrue(await body.ReadAsync(new byte[1024], 0, 1024).ConfigureAwait(false) > 0, "received some of the body");
            }

            await AssertDisposedAsync(stream).ConfigureAwait(false);
            AssertTrue(stream.BytesRead < length, "the download was cut short");
        }

        private static async Task TestRejectedSendAsync(LoopbackServerHost host, Version version)
        {
            DisposalTrackingStream stream = new DisposalTrackingStream(1000);
            Serve(host, CoreHttpMethod.GET, async ctx =>
            {
                ctx.Response.ChunkedTransfer = true;

                try
                {
                    await ctx.Response.Send(1000, stream, ctx.Token).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    await ctx.Response.SendChunk(new byte[] { 1 }, true, ctx.Token).ConfigureAwait(false);
                }
            });

            using (HttpClient client = CreateClient(host))
            using (HttpResponseMessage response = await client.SendAsync(Request(version, "GET")).ConfigureAwait(false))
            {
                AssertTrue((await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false)).Length == 1, "Send was rejected and the handler recovered");
            }

            await AssertDisposedAsync(stream).ConfigureAwait(false);
        }

        private static async Task TestRequestBodyAsync(LoopbackServerHost host, Version version)
        {
            Serve(host, CoreHttpMethod.POST, ctx => ctx.Response.Send(ctx.Request.ContentLength, ctx.Request.Data, ctx.Token));

            using (HttpClient client = CreateClient(host))
            {
                foreach (int size in new int[] { 0, 5000, 0, 5000 })
                {
                    using (HttpRequestMessage request = Request(version, "POST"))
                    {
                        request.Content = new ByteArrayContent(new byte[size]);
                        using (HttpResponseMessage response = await client.SendAsync(request).ConfigureAwait(false))
                        {
                            AssertTrue(response.StatusCode == HttpStatusCode.OK, "echo status " + (int)response.StatusCode);
                            AssertTrue((await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false)).Length == size, "echo of " + size + " bytes");
                        }
                    }
                }
            }
        }

        private static void Serve(LoopbackServerHost host, CoreHttpMethod method, Func<HttpContextBase, Task> handler)
        {
            host.Server.Routes.PreAuthentication.Static.Add(method, _Path, handler);
        }

        private static HttpClient CreateClient(LoopbackServerHost host)
        {
            HttpClientHandler handler = new HttpClientHandler();
            handler.ServerCertificateCustomValidationCallback = (message, certificate, chain, errors) => true;
            HttpClient client = new HttpClient(handler);
            client.BaseAddress = host.BaseAddress;
            client.Timeout = TimeSpan.FromSeconds(10);
            return client;
        }

        private static HttpRequestMessage Request(Version version, string method)
        {
            HttpRequestMessage request = new HttpRequestMessage(new System.Net.Http.HttpMethod(method), _Path);
            request.Version = version;
            request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
            return request;
        }

        private static async Task AssertDisposedAsync(DisposalTrackingStream stream)
        {
            Task first = await Task.WhenAny(stream.Disposed, Task.Delay(5000)).ConfigureAwait(false);
            AssertTrue(first == stream.Disposed, "the stream was disposed");
        }

        private static void AssertTrue(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Assertion failed: " + message + ".");
        }
    }
}
