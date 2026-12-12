namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.IO;
    using System.Net.Http;
    using System.Net.Quic;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.Hpack;
    using WatsonWebserver.Core.Http2;
    using WatsonWebserver.Core.Http3;
    using WatsonWebserver.Core.Settings;
    using CoreHttpMethod = WatsonWebserver.Core.HttpMethod;

    /// <summary>
    /// Protocol compliance coverage for response framing (RFC 9110, 9112, 9113, 9114), response field validation,
    /// default response headers, and streaming request bodies on HTTP/2 and HTTP/3.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    public static class SharedProtocolComplianceTests
    {
        #region Private-Members

        private const int _TimeoutMs = 15000;
        private const string _HelloBody = "hello world";
        private const string _ChunkedBody = "part 1\npart 2\n";
        private const string _InjectedValue = "a\r\nSet-Cookie: evil=1";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Get the protocol compliance tests.
        /// </summary>
        /// <returns>Ordered shared test cases.</returns>
        public static IReadOnlyList<SharedNamedTestCase> GetTests()
        {
            List<SharedNamedTestCase> tests = new List<SharedNamedTestCase>();

            tests.Add(new SharedNamedTestCase("Defaults :: Default response headers are only the CORS headers", TestDefaultHeaderSetAsync));
            tests.Add(new SharedNamedTestCase("Defaults :: Default header with CR/LF fails settings validation", TestDefaultHeaderValidationAsync));
            tests.Add(new SharedNamedTestCase("HTTP/3 :: SETTINGS omits MAX_FIELD_SECTION_SIZE when unlimited", TestHttp3SettingsSerializationAsync));

            tests.Add(new SharedNamedTestCase("HTTP/1.1 :: Default response headers exclude request-only fields", TestHttp1DefaultHeadersAsync));
            tests.Add(new SharedNamedTestCase("HTTP/1.1 :: 204 carries no Content-Length, Transfer-Encoding, or body", TestHttp1NoContentAsync));
            tests.Add(new SharedNamedTestCase("HTTP/1.1 :: 204 discards a body the handler sends", TestHttp1NoContentWithBodyAsync));
            tests.Add(new SharedNamedTestCase("HTTP/1.1 :: 304 carries no Content-Length or body", TestHttp1NotModifiedAsync));
            tests.Add(new SharedNamedTestCase("HTTP/1.1 :: HEAD carries Content-Length and no body", TestHttp1HeadAsync));
            tests.Add(new SharedNamedTestCase("HTTP/1.1 :: Chunked response drops an application Content-Length", TestHttp1ChunkedDropsContentLengthAsync));
            tests.Add(new SharedNamedTestCase("HTTP/1.1 :: Header value with CR/LF is not sent", TestHttp1InvalidHeaderAsync));

            tests.Add(new SharedNamedTestCase("HTTP/2 :: Chunked response without headers omits content-length", TestHttp2ChunkedSimpleAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 :: Chunked response with default headers omits content-length", TestHttp2ChunkedWithDefaultsAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 :: Chunked response with trailers", TestHttp2ChunkedTrailersAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 :: Chunked response drops an application content-length", TestHttp2ChunkedDropsContentLengthAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 :: 204 ends the stream on HEADERS without content-length", TestHttp2NoContentAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 :: 304 ends the stream on HEADERS", TestHttp2NotModifiedAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 :: HEAD sends no DATA", TestHttp2HeadAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 :: Header value with CR/LF is not sent", TestHttp2InvalidHeaderAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 :: Non-digit content-length is rejected", TestHttp2SignedContentLengthAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 :: ReadChunk returns a buffered body", TestHttp2ReadChunkBufferedAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 streaming :: Handler runs before the body ends", TestHttp2StreamingEarlyResponseAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 streaming :: Duplex echo", TestHttp2StreamingDuplexAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 streaming :: Stream credit is returned only as the handler reads", TestHttp2StreamingBackpressureAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 streaming :: Body shorter than content-length resets the stream", TestHttp2StreamingShortBodyAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 streaming :: Body longer than content-length resets the stream", TestHttp2StreamingLongBodyAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 streaming :: Client reset fails the pending read", TestHttp2StreamingClientResetAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 streaming :: Request trailers are available after the body", TestHttp2StreamingTrailersAsync));
            tests.Add(new SharedNamedTestCase("HTTP/2 streaming :: Body over MaxRequestBodySize is cancelled", TestHttp2StreamingMaxBodyAsync));

            tests.Add(new SharedNamedTestCase("HTTP/3 :: SETTINGS from the server omit MAX_FIELD_SECTION_SIZE", TestHttp3ServerSettingsAsync));
            tests.Add(new SharedNamedTestCase("HTTP/3 :: Chunked response omits content-length", TestHttp3ChunkedAsync));
            tests.Add(new SharedNamedTestCase("Server :: Restarting immediately after Stop keeps listening", TestImmediateRestartKeepsListeningAsync));
            tests.Add(new SharedNamedTestCase("HTTP/3 :: 204 and HEAD send no DATA", TestHttp3NoContentAndHeadAsync));
            tests.Add(new SharedNamedTestCase("HTTP/3 :: Start always leaves the accept loop running", TestHttp3StartKeepsAcceptLoopAsync));
            tests.Add(new SharedNamedTestCase("HTTP/3 :: Header value with CR/LF is not sent", TestHttp3InvalidHeaderAsync));
            tests.Add(new SharedNamedTestCase("HTTP/3 :: ReadChunk returns a buffered body", TestHttp3ReadChunkBufferedAsync));
            tests.Add(new SharedNamedTestCase("HTTP/3 :: Content-length mismatch is a stream error", TestHttp3ContentLengthMismatchAsync));
            tests.Add(new SharedNamedTestCase("HTTP/3 :: Control frame on a request stream closes the connection", TestHttp3ControlFrameOnRequestStreamAsync));
            tests.Add(new SharedNamedTestCase("HTTP/3 :: Stream ending inside a DATA frame is rejected", TestHttp3TruncatedDataAsync));
            tests.Add(new SharedNamedTestCase("HTTP/3 :: Invalid QPACK static index closes the connection", TestHttp3InvalidStaticIndexAsync));
            tests.Add(new SharedNamedTestCase("HTTP/3 streaming :: Handler runs before the body ends", TestHttp3StreamingEarlyResponseAsync));
            tests.Add(new SharedNamedTestCase("HTTP/3 streaming :: Duplex echo", TestHttp3StreamingDuplexAsync));

            tests.Add(new SharedNamedTestCase("curl :: HTTP/2 chunked, 204, and HEAD responses", TestCurlHttp2Async));
            tests.Add(new SharedNamedTestCase("curl :: HTTP/3 chunked response", TestCurlHttp3Async));

            return tests.ToArray();
        }

        #endregion

        #region Defaults

        private static Task TestDefaultHeaderSetAsync()
        {
            HeaderSettings headers = new HeaderSettings();
            Dictionary<string, string> defaults = headers.DefaultHeaders;

            string[] expected = new string[]
            {
                WebserverConstants.HeaderAccessControlAllowOrigin,
                WebserverConstants.HeaderAccessControlAllowMethods,
                WebserverConstants.HeaderAccessControlAllowHeaders,
                WebserverConstants.HeaderAccessControlExposeHeaders
            };

            AssertEquals(expected.Length, defaults.Count, "Default header count. Actual: " + String.Join(", ", defaults.Keys));
            for (int i = 0; i < expected.Length; i++)
            {
                AssertTrue(defaults.ContainsKey(expected[i]), "Default headers should contain " + expected[i] + ".");
            }

            return Task.CompletedTask;
        }

        private static Task TestDefaultHeaderValidationAsync()
        {
            WebserverSettings settings = new WebserverSettings("127.0.0.1", 0, false);
            settings.Headers.DefaultHeaders["X-Bad"] = _InjectedValue;

            using (Webserver server = new Webserver(settings, DefaultRouteAsync))
            {
                bool threw = false;
                try
                {
                    server.Start();
                }
                catch (WebserverConfigurationException)
                {
                    threw = true;
                }
                finally
                {
                    if (server.IsListening) server.Stop();
                }

                AssertTrue(threw, "Starting with a CR/LF default header value should throw WebserverConfigurationException.");
            }

            return Task.CompletedTask;
        }

        private static Task TestHttp3SettingsSerializationAsync()
        {
            Http3Settings unlimited = new Http3Settings();
            AssertTrue(!ContainsSettingIdentifier(Http3SettingsSerializer.SerializePayload(unlimited), 0x6), "MAX_FIELD_SECTION_SIZE should not be advertised when it is 0.");

            Http3Settings limited = new Http3Settings();
            limited.MaxFieldSectionSize = 32768;
            byte[] payload = Http3SettingsSerializer.SerializePayload(limited);
            AssertTrue(ContainsSettingIdentifier(payload, 0x6), "MAX_FIELD_SECTION_SIZE should be advertised when set.");
            AssertEquals(32768L, Http3SettingsSerializer.ParsePayload(payload).MaxFieldSectionSize, "Round-tripped MAX_FIELD_SECTION_SIZE.");
            return Task.CompletedTask;
        }

        #endregion

        #region HTTP/1.1

        private static async Task TestHttp1DefaultHeadersAsync()
        {
            Http1RawResponse response = await SendHttp1Async("GET", "/c/hello", null).ConfigureAwait(false);
            AssertEquals(200, response.StatusCode, "Status.");
            string[] forbidden = new string[] { "Accept", "Accept-Language", "Accept-Charset", "Cache-Control", "Host" };
            for (int i = 0; i < forbidden.Length; i++)
            {
                AssertTrue(response.Headers.Get(forbidden[i]) == null, "Response should not carry the request-only or caching default '" + forbidden[i] + "'.");
            }

            AssertEquals("*", response.Headers.Get("Access-Control-Allow-Origin"), "CORS default should remain.");
            AssertEquals(_HelloBody, response.Body, "Body.");
        }

        private static async Task TestHttp1NoContentAsync()
        {
            Http1RawResponse response = await SendHttp1Async("GET", "/c/204", null).ConfigureAwait(false);
            AssertEquals(204, response.StatusCode, "Status.");
            AssertTrue(response.Headers.Get("Content-Length") == null, "204 must not carry Content-Length (RFC 9110 section 8.6).");
            AssertTrue(response.Headers.Get("Transfer-Encoding") == null, "204 must not carry Transfer-Encoding (RFC 9112 section 6.1).");
            AssertEquals(String.Empty, response.Body, "204 body.");
        }

        private static async Task TestHttp1NoContentWithBodyAsync()
        {
            Http1RawResponse response = await SendHttp1Async("GET", "/c/204-body", null).ConfigureAwait(false);
            AssertEquals(204, response.StatusCode, "Status.");
            AssertTrue(response.Headers.Get("Content-Length") == null, "204 must not carry Content-Length.");
            AssertEquals(String.Empty, response.Body, "204 body must be empty even when the handler sends data.");
        }

        private static async Task TestHttp1NotModifiedAsync()
        {
            Http1RawResponse response = await SendHttp1Async("GET", "/c/304", null).ConfigureAwait(false);
            AssertEquals(304, response.StatusCode, "Status.");
            AssertTrue(response.Headers.Get("Content-Length") == null, "304 without a representation length must not carry Content-Length: 0.");
            AssertEquals(String.Empty, response.Body, "304 body.");
        }

        private static async Task TestHttp1HeadAsync()
        {
            Http1RawResponse response = await SendHttp1Async("HEAD", "/c/hello", null).ConfigureAwait(false);
            AssertEquals(200, response.StatusCode, "Status.");
            AssertEquals(_HelloBody.Length.ToString(), response.Headers.Get("Content-Length"), "HEAD Content-Length should describe the GET body.");
            AssertEquals(String.Empty, response.Body, "HEAD body.");
        }

        private static async Task TestHttp1ChunkedDropsContentLengthAsync()
        {
            Http1RawResponse response = await SendHttp1Async("GET", "/c/chunked-with-length", null).ConfigureAwait(false);
            AssertEquals(200, response.StatusCode, "Status.");
            AssertTrue(response.Headers.Get("Content-Length") == null, "Content-Length must not be sent with Transfer-Encoding (RFC 9112 section 6.2).");
            AssertEquals("chunked", response.Headers.Get("Transfer-Encoding"), "Transfer-Encoding.");
        }

        private static async Task TestHttp1InvalidHeaderAsync()
        {
            Http1RawResponse response = await SendHttp1Async("GET", "/c/bad-header", null).ConfigureAwait(false);
            AssertTrue(response.Raw.IndexOf("evil=1", StringComparison.Ordinal) < 0, "The injected header must not reach the wire.");
            AssertTrue(response.Headers.Get("X-Injected") == null, "The invalid header must be removed.");
            AssertEquals(500, response.StatusCode, "Sending an invalid header should fail the handler.");
        }

        private static async Task<Http1RawResponse> SendHttp1Async(string method, string path, Action<WebserverSettings> configure)
        {
            using (LoopbackServerHost host = new LoopbackServerHost(false, false, false, ConfigureRoutes, configure))
            {
                await host.StartAsync().ConfigureAwait(false);

                using (TcpClient client = new TcpClient())
                {
                    await client.ConnectAsync("127.0.0.1", host.Port).ConfigureAwait(false);
                    using (NetworkStream stream = client.GetStream())
                    {
                        string request = method + " " + path + " HTTP/1.1\r\nHost: 127.0.0.1:" + host.Port + "\r\nConnection: close\r\n\r\n";
                        byte[] requestBytes = Encoding.ASCII.GetBytes(request);
                        await stream.WriteAsync(requestBytes, 0, requestBytes.Length).ConfigureAwait(false);

                        using (MemoryStream received = new MemoryStream())
                        using (CancellationTokenSource cts = new CancellationTokenSource(_TimeoutMs))
                        {
                            byte[] buffer = new byte[8192];
                            while (true)
                            {
                                int read = await stream.ReadAsync(buffer, 0, buffer.Length, cts.Token).ConfigureAwait(false);
                                if (read < 1) break;
                                received.Write(buffer, 0, read);
                            }

                            return Http1RawResponse.Parse(Encoding.ASCII.GetString(received.ToArray()));
                        }
                    }
                }
            }
        }

        #endregion

        #region HTTP/2

        private static async Task TestHttp2ChunkedSimpleAsync()
        {
            Http2RawStreamResult result = await SendHttp2GetAsync("/c/chunked", "GET", settings => settings.Headers.DefaultHeaders = new Dictionary<string, string>()).ConfigureAwait(false);
            AssertEquals("200", result.Headers.Get(":status"), "Status.");
            AssertTrue(result.Headers.Get("content-length") == null, "A chunked HTTP/2 response must not declare the first chunk's length. Actual: " + result.Headers.Get("content-length"));
            AssertEquals(_ChunkedBody, result.BodyString, "Body.");
            AssertTrue(result.EndStream, "Stream should end.");
        }

        private static async Task TestHttp2ChunkedWithDefaultsAsync()
        {
            Http2RawStreamResult result = await SendHttp2GetAsync("/c/chunked", "GET", null).ConfigureAwait(false);
            AssertEquals("200", result.Headers.Get(":status"), "Status.");
            AssertTrue(result.Headers.Get("content-length") == null, "A chunked HTTP/2 response must not declare content-length.");
            AssertEquals(_ChunkedBody, result.BodyString, "Body.");
        }

        private static async Task TestHttp2ChunkedTrailersAsync()
        {
            Http2RawStreamResult result = await SendHttp2GetAsync("/c/chunked-trailers", "GET", null).ConfigureAwait(false);
            AssertEquals("200", result.Headers.Get(":status"), "Status.");
            AssertTrue(result.Headers.Get("content-length") == null, "content-length.");
            AssertEquals(_ChunkedBody, result.BodyString, "Body.");
            AssertEquals("abc", result.Trailers.Get("x-checksum"), "Trailer.");
        }

        private static async Task TestHttp2ChunkedDropsContentLengthAsync()
        {
            Http2RawStreamResult result = await SendHttp2GetAsync("/c/chunked-with-length", "GET", null).ConfigureAwait(false);
            AssertEquals("200", result.Headers.Get(":status"), "Status.");
            AssertTrue(result.Headers.Get("content-length") == null, "An application content-length must not be forwarded on a chunked response.");
        }

        private static async Task TestHttp2NoContentAsync()
        {
            Http2RawStreamResult result = await SendHttp2GetAsync("/c/204-body", "GET", null).ConfigureAwait(false);
            AssertEquals("204", result.Headers.Get(":status"), "Status.");
            AssertTrue(result.EndStreamOnHeaders, "204 should end the stream on HEADERS.");
            AssertEquals(0, result.DataFrameCount, "204 DATA frames.");
            AssertTrue(result.Headers.Get("content-length") == null, "204 must not carry content-length.");
        }

        private static async Task TestHttp2NotModifiedAsync()
        {
            Http2RawStreamResult result = await SendHttp2GetAsync("/c/304", "GET", null).ConfigureAwait(false);
            AssertEquals("304", result.Headers.Get(":status"), "Status.");
            AssertTrue(result.EndStreamOnHeaders, "304 should end the stream on HEADERS.");
            AssertEquals(0, result.DataFrameCount, "304 DATA frames.");
            AssertTrue(result.Headers.Get("content-length") == null, "304 should not carry content-length: 0.");
        }

        private static async Task TestHttp2HeadAsync()
        {
            Http2RawStreamResult result = await SendHttp2GetAsync("/c/hello", "HEAD", null).ConfigureAwait(false);
            AssertEquals("200", result.Headers.Get(":status"), "Status.");
            AssertEquals(0, result.DataFrameCount, "HEAD DATA frames.");
            string contentLength = result.Headers.Get("content-length");
            AssertTrue(contentLength == null || contentLength == _HelloBody.Length.ToString(), "HEAD content-length should describe the GET body. Actual: " + contentLength);
        }

        private static async Task TestHttp2InvalidHeaderAsync()
        {
            Http2RawStreamResult result = await SendHttp2GetAsync("/c/bad-header", "GET", null).ConfigureAwait(false);
            AssertTrue(result.Headers.Get("x-injected") == null, "The invalid header must be removed.");
            AssertTrue(result.Headers.Get("set-cookie") == null, "No injected field.");
            AssertEquals("500", result.Headers.Get(":status"), "Sending an invalid header should fail the handler.");
        }

        private static async Task TestHttp2SignedContentLengthAsync()
        {
            using (LoopbackServerHost host = new LoopbackServerHost(false, true, false, ConfigureRoutes))
            {
                await host.StartAsync().ConfigureAwait(false);
                using (Http2RawTestClient client = await Http2RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    await client.SendHeadersAsync(1, "POST", "/c/read-chunk", Headers("content-length", "+5"), false).ConfigureAwait(false);
                    await client.SendDataAsync(1, Encoding.UTF8.GetBytes("hello"), true).ConfigureAwait(false);
                    Http2RawStreamResult result = await client.ReadStreamAsync(1, _TimeoutMs).ConfigureAwait(false);
                    bool rejected = result.ResetCode == Http2ErrorCode.ProtocolError || result.GoAwayCode == Http2ErrorCode.ProtocolError;
                    AssertTrue(rejected, "content-length '+5' is not 1*DIGIT and must be treated as malformed.");
                }
            }
        }

        private static async Task TestHttp2ReadChunkBufferedAsync()
        {
            using (LoopbackServerHost host = new LoopbackServerHost(false, true, false, ConfigureRoutes))
            {
                await host.StartAsync().ConfigureAwait(false);
                using (Http2RawTestClient client = await Http2RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    await client.SendHeadersAsync(1, "POST", "/c/read-chunk", Headers("content-length", "10"), false).ConfigureAwait(false);
                    await client.SendDataAsync(1, Encoding.UTF8.GetBytes("hello"), false).ConfigureAwait(false);
                    await client.SendDataAsync(1, Encoding.UTF8.GetBytes("world"), true).ConfigureAwait(false);
                    Http2RawStreamResult result = await client.ReadStreamAsync(1, _TimeoutMs).ConfigureAwait(false);
                    AssertEquals("200", result.Headers.Get(":status"), "Status.");
                    AssertEquals("helloworld|final", result.BodyString, "ReadChunk should return the body and end with a final chunk.");
                }
            }
        }

        private static async Task TestHttp2StreamingEarlyResponseAsync()
        {
            using (LoopbackServerHost host = new LoopbackServerHost(false, true, false, ConfigureRoutes, EnableStreaming))
            {
                await host.StartAsync().ConfigureAwait(false);
                using (Http2RawTestClient client = await Http2RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    await client.SendHeadersAsync(1, "POST", "/c/early", null, false).ConfigureAwait(false);
                    await client.SendDataAsync(1, Encoding.UTF8.GetBytes("first"), false).ConfigureAwait(false);

                    Http2RawStreamResult result = await client.ReadStreamAsync(1, _TimeoutMs).ConfigureAwait(false);
                    AssertEquals("200", result.Headers.Get(":status"), "Status.");
                    AssertEquals("got:first", result.BodyString, "The handler should respond while the request is still open.");
                    AssertTrue(result.EndStream, "The response should end the stream.");

                    // RFC 9113 section 8.1: having responded, the server asks the client to stop with RST_STREAM(NO_ERROR).
                    Http2ErrorCode? reset = null;
                    Stopwatch stopwatch = Stopwatch.StartNew();
                    while (reset == null && stopwatch.ElapsedMilliseconds < _TimeoutMs)
                    {
                        Http2RawFrame frame = await client.ReadFrameAsync(_TimeoutMs).ConfigureAwait(false);
                        if (frame.Header.Type == Http2FrameType.RstStream && frame.Header.StreamIdentifier == 1)
                        {
                            reset = Http2FrameSerializer.ReadRstStreamFrame(frame).ErrorCode;
                        }
                    }

                    AssertTrue(reset == Http2ErrorCode.NoError, "Expected RST_STREAM(NO_ERROR) after the early response. Actual: " + reset);

                    await client.SendHeadersAsync(3, "GET", "/c/hello", null, true).ConfigureAwait(false);
                    Http2RawStreamResult second = await client.ReadStreamAsync(3, _TimeoutMs).ConfigureAwait(false);
                    AssertEquals(_HelloBody, second.BodyString, "The connection should remain usable.");
                }
            }
        }

        private static async Task TestHttp2StreamingDuplexAsync()
        {
            using (LoopbackServerHost host = new LoopbackServerHost(false, true, false, ConfigureRoutes, EnableStreaming))
            {
                await host.StartAsync().ConfigureAwait(false);
                using (Http2RawTestClient client = await Http2RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    await client.SendHeadersAsync(1, "POST", "/c/duplex", null, false).ConfigureAwait(false);

                    string[] messages = new string[] { "alpha", "bravo", "charlie" };
                    bool headersSeen = false;
                    for (int i = 0; i < messages.Length; i++)
                    {
                        await client.SendDataAsync(1, Encoding.UTF8.GetBytes(messages[i]), false).ConfigureAwait(false);

                        while (true)
                        {
                            Http2RawFrame frame = await client.ReadFrameAsync(_TimeoutMs).ConfigureAwait(false);
                            if (frame.Header.StreamIdentifier != 1) continue;
                            if (frame.Header.Type == Http2FrameType.Headers)
                            {
                                NameValueCollection headers = DecodeHpack(frame.Payload);
                                AssertEquals("200", headers.Get(":status"), "Status.");
                                AssertTrue(headers.Get("content-length") == null, "A streamed response must not declare content-length.");
                                headersSeen = true;
                                continue;
                            }

                            AssertEquals(Http2FrameType.Data, frame.Header.Type, "Expected DATA on stream 1.");
                            AssertEquals(messages[i], Encoding.UTF8.GetString(frame.Payload), "Echoed message " + i + " should arrive before the request ends.");
                            break;
                        }
                    }

                    AssertTrue(headersSeen, "Response HEADERS.");
                    await client.SendDataAsync(1, Array.Empty<byte>(), true).ConfigureAwait(false);
                    Http2RawStreamResult tail = await client.ReadStreamAsync(1, _TimeoutMs).ConfigureAwait(false);
                    AssertTrue(tail.EndStream, "The response should end after the request ends.");
                    AssertTrue(tail.ResetCode == null, "No reset expected after a complete exchange.");
                }
            }
        }

        private static async Task TestHttp2StreamingBackpressureAsync()
        {
            TaskCompletionSource<bool> gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            const int window = 16384;

            Action<Webserver> routes = server =>
            {
                server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/c/gated", async ctx =>
                {
                    await gate.Task.ConfigureAwait(false);
                    byte[] body = await ctx.Request.ReadBodyAsync(ctx.Token).ConfigureAwait(false);
                    await ctx.Response.Send("len=" + body.Length, ctx.Token).ConfigureAwait(false);
                });
            };

            Action<WebserverSettings> configure = settings =>
            {
                settings.Protocols.StreamRequestBodies = true;
                settings.Protocols.Http2.InitialWindowSize = window;
            };

            using (LoopbackServerHost host = new LoopbackServerHost(false, true, false, routes, configure))
            {
                await host.StartAsync().ConfigureAwait(false);
                using (Http2RawTestClient client = await Http2RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    await client.SendHeadersAsync(1, "POST", "/c/gated", null, false).ConfigureAwait(false);
                    await client.SendDataAsync(1, new byte[window], false).ConfigureAwait(false);

                    // The PING acknowledgement follows everything the read loop sent while handling the DATA frame.
                    List<Http2RawFrame> beforeRead = await client.PingAsync(_TimeoutMs).ConfigureAwait(false);
                    await Task.Delay(200).ConfigureAwait(false);
                    beforeRead.AddRange(await client.PingAsync(_TimeoutMs).ConfigureAwait(false));
                    for (int i = 0; i < beforeRead.Count; i++)
                    {
                        bool streamUpdate = beforeRead[i].Header.Type == Http2FrameType.WindowUpdate && beforeRead[i].Header.StreamIdentifier == 1;
                        AssertTrue(!streamUpdate, "Stream credit must not be returned before the handler reads the body.");
                    }

                    gate.TrySetResult(true);

                    bool sawStreamUpdate = false;
                    Stopwatch stopwatch = Stopwatch.StartNew();
                    while (!sawStreamUpdate && stopwatch.ElapsedMilliseconds < _TimeoutMs)
                    {
                        Http2RawFrame frame = await client.ReadFrameAsync(_TimeoutMs).ConfigureAwait(false);
                        sawStreamUpdate = frame.Header.Type == Http2FrameType.WindowUpdate && frame.Header.StreamIdentifier == 1;
                    }

                    AssertTrue(sawStreamUpdate, "Stream credit should be returned once the handler reads.");

                    await client.SendDataAsync(1, new byte[100], true).ConfigureAwait(false);
                    Http2RawStreamResult result = await client.ReadStreamAsync(1, _TimeoutMs).ConfigureAwait(false);
                    AssertEquals("len=" + (window + 100), result.BodyString, "Body length.");
                }
            }
        }

        private static Task TestHttp2StreamingShortBodyAsync()
        {
            return RunHttp2StreamingLengthMismatchAsync("10", "12345");
        }

        private static Task TestHttp2StreamingLongBodyAsync()
        {
            return RunHttp2StreamingLengthMismatchAsync("3", "12345");
        }

        private static async Task RunHttp2StreamingLengthMismatchAsync(string declared, string sent)
        {
            TaskCompletionSource<bool> readFailed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<Webserver> routes = server => AddReadFailureRoute(server, readFailed);

            using (LoopbackServerHost host = new LoopbackServerHost(false, true, false, routes, EnableStreaming))
            {
                await host.StartAsync().ConfigureAwait(false);
                using (Http2RawTestClient client = await Http2RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    await client.SendHeadersAsync(1, "POST", "/c/read-fail", Headers("content-length", declared), false).ConfigureAwait(false);
                    await client.SendDataAsync(1, Encoding.UTF8.GetBytes(sent), true).ConfigureAwait(false);

                    Http2RawStreamResult result = await client.ReadStreamAsync(1, _TimeoutMs).ConfigureAwait(false);
                    AssertTrue(result.ResetCode == Http2ErrorCode.ProtocolError, "RFC 9113 section 8.1.1: expected RST_STREAM(PROTOCOL_ERROR). Actual reset: " + result.ResetCode + " goaway: " + result.GoAwayCode + " status: " + result.Headers.Get(":status"));
                    AssertTrue(await NeverSucceedsAsync(readFailed.Task).ConfigureAwait(false), "The handler must not receive a body from a reset stream.");
                }
            }
        }

        private static async Task TestHttp2StreamingClientResetAsync()
        {
            TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> readFailed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            Action<Webserver> routes = server =>
            {
                server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/c/reset", async ctx =>
                {
                    Chunk first = await ctx.Request.ReadChunk(ctx.Token).ConfigureAwait(false);
                    started.TrySetResult(first.Data != null && first.Data.Length > 0);
                    try
                    {
                        using (CancellationTokenSource cts = new CancellationTokenSource(_TimeoutMs))
                        {
                            await ctx.Request.ReadChunk(cts.Token).ConfigureAwait(false);
                        }
                    }
                    catch (IOException)
                    {
                        readFailed.TrySetResult(true);
                        throw;
                    }
                    catch (OperationCanceledException)
                    {
                        readFailed.TrySetResult(true);
                        throw;
                    }

                    readFailed.TrySetResult(false);
                    await ctx.Response.Send("unexpected", ctx.Token).ConfigureAwait(false);
                });
            };

            using (LoopbackServerHost host = new LoopbackServerHost(false, true, false, routes, EnableStreaming))
            {
                await host.StartAsync().ConfigureAwait(false);
                using (Http2RawTestClient client = await Http2RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    await client.SendHeadersAsync(1, "POST", "/c/reset", null, false).ConfigureAwait(false);
                    await client.SendDataAsync(1, Encoding.UTF8.GetBytes("x"), false).ConfigureAwait(false);
                    AssertTrue(await WaitAsync(started.Task).ConfigureAwait(false), "The handler should receive the first chunk.");

                    Stopwatch stopwatch = Stopwatch.StartNew();
                    await client.SendResetAsync(1, Http2ErrorCode.Cancel).ConfigureAwait(false);
                    AssertTrue(await WaitAsync(readFailed.Task).ConfigureAwait(false), "The pending read should fail after the client resets the stream.");
                    AssertTrue(stopwatch.ElapsedMilliseconds < _TimeoutMs - 500, "The read should fail promptly, not by timing out.");

                    await client.SendHeadersAsync(3, "POST", "/c/reset", null, true).ConfigureAwait(false);
                    await client.PingAsync(_TimeoutMs).ConfigureAwait(false);
                }
            }
        }

        private static async Task TestHttp2StreamingTrailersAsync()
        {
            Action<Webserver> routes = server =>
            {
                server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/c/trailers", async ctx =>
                {
                    byte[] body = await ctx.Request.ReadBodyAsync(ctx.Token).ConfigureAwait(false);
                    await ctx.Response.Send(Encoding.UTF8.GetString(body) + "|" + ctx.Request.Trailers.Get("x-trailer"), ctx.Token).ConfigureAwait(false);
                });
            };

            using (LoopbackServerHost host = new LoopbackServerHost(false, true, false, routes, EnableStreaming))
            {
                await host.StartAsync().ConfigureAwait(false);
                using (Http2RawTestClient client = await Http2RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    await client.SendHeadersAsync(1, "POST", "/c/trailers", null, false).ConfigureAwait(false);
                    await client.SendDataAsync(1, Encoding.UTF8.GetBytes("payload"), false).ConfigureAwait(false);
                    await client.SendTrailersAsync(1, Headers("x-trailer", "done")).ConfigureAwait(false);

                    Http2RawStreamResult result = await client.ReadStreamAsync(1, _TimeoutMs).ConfigureAwait(false);
                    AssertEquals("payload|done", result.BodyString, "Body and trailer.");
                }
            }
        }

        private static async Task TestHttp2StreamingMaxBodyAsync()
        {
            TaskCompletionSource<bool> readFailed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<Webserver> routes = server => AddReadFailureRoute(server, readFailed);
            Action<WebserverSettings> configure = settings =>
            {
                settings.Protocols.StreamRequestBodies = true;
                settings.IO.MaxRequestBodySize = 8;
            };

            using (LoopbackServerHost host = new LoopbackServerHost(false, true, false, routes, configure))
            {
                await host.StartAsync().ConfigureAwait(false);
                using (Http2RawTestClient client = await Http2RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    await client.SendHeadersAsync(1, "POST", "/c/read-fail", null, false).ConfigureAwait(false);
                    await client.SendDataAsync(1, Encoding.UTF8.GetBytes("0123456789abcdef"), true).ConfigureAwait(false);
                    Http2RawStreamResult result = await client.ReadStreamAsync(1, _TimeoutMs).ConfigureAwait(false);
                    AssertTrue(result.ResetCode == Http2ErrorCode.Cancel, "Expected RST_STREAM(CANCEL) for an oversized body. Actual: " + result.ResetCode);
                    AssertTrue(await NeverSucceedsAsync(readFailed.Task).ConfigureAwait(false), "The handler must not receive a body from a reset stream.");
                }
            }
        }

        private static async Task<Http2RawStreamResult> SendHttp2GetAsync(string path, string method, Action<WebserverSettings> configure)
        {
            using (LoopbackServerHost host = new LoopbackServerHost(false, true, false, ConfigureRoutes, configure))
            {
                await host.StartAsync().ConfigureAwait(false);
                using (Http2RawTestClient client = await Http2RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    await client.SendHeadersAsync(1, method, path, null, true).ConfigureAwait(false);
                    Http2RawStreamResult result = await client.ReadStreamAsync(1, _TimeoutMs).ConfigureAwait(false);
                    Http2SharedTestUtilities.AssertContentLengthMatchesData(result.Headers, result.Body.Length, method == "HEAD");
                    return result;
                }
            }
        }

        private static void EnableStreaming(WebserverSettings settings)
        {
            settings.Protocols.StreamRequestBodies = true;
        }

        private static List<HpackHeaderField> Headers(string name, string value)
        {
            List<HpackHeaderField> headers = new List<HpackHeaderField>();
            headers.Add(new HpackHeaderField { Name = name, Value = value });
            return headers;
        }

        private static NameValueCollection DecodeHpack(byte[] block)
        {
            NameValueCollection headers = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
            List<HpackHeaderField> fields = HpackCodec.Decode(block);
            for (int i = 0; i < fields.Count; i++) headers.Add(fields[i].Name, fields[i].Value);
            return headers;
        }

        #endregion

        #region HTTP/3

        private static async Task TestHttp3ServerSettingsAsync()
        {
            if (!Http3RawTestClient.IsAvailable()) return;

            using (LoopbackServerHost host = new LoopbackServerHost(true, false, true, ConfigureRoutes))
            {
                await host.StartAsync().ConfigureAwait(false);
                await using (Http3RawTestClient client = await Http3RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    AssertTrue(!ContainsSettingIdentifier(client.ServerSettingsPayload, 0x6), "The server should not advertise MAX_FIELD_SECTION_SIZE=0.");
                }
            }
        }

        private static async Task TestHttp3ChunkedAsync()
        {
            if (!Http3RawTestClient.IsAvailable()) return;

            Http3RawResponse response = await SendHttp3Async("GET", "/c/chunked-trailers", null, null).ConfigureAwait(false);
            AssertEquals("200", response.Headers.Get(":status"), "Status.");
            AssertTrue(response.Headers.Get("content-length") == null, "A chunked HTTP/3 response must not declare content-length.");
            AssertEquals(_ChunkedBody, response.BodyString, "Body.");
            AssertEquals("abc", response.Trailers.Get("x-checksum"), "Trailer.");
        }

        private static async Task TestHttp3StartKeepsAcceptLoopAsync()
        {
            if (!Http3RawTestClient.IsAvailable()) return;

            // Start() once raced its own accept loop, which left HTTP/3 dead in a few percent of starts or fewer.  Look at
            // the loop's task directly, because connecting to enough servers to hit the race takes minutes.
            System.Reflection.FieldInfo acceptLoop = typeof(WatsonWebserver.Webserver).GetField(
                "_AcceptQuicConnections",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            AssertTrue(acceptLoop != null, "The accept loop field exists.");

            using (LoopbackServerHost host = new LoopbackServerHost(true, false, true, delegate { }))
            {
                // The host is never started; it supplies a free port and a certificate, which is slow to create.
                for (int i = 0; i < 3000; i++)
                {
                    WebserverSettings settings = new WebserverSettings("127.0.0.1", host.Port, true);
                    settings.Protocols.EnableHttp3 = true;
                    settings.Ssl.SslCertificate = host.Server.Settings.Ssl.SslCertificate;

                    WatsonWebserver.Webserver server = new WatsonWebserver.Webserver(settings, context => Task.CompletedTask);
                    server.Start();
                    await Task.Delay(1).ConfigureAwait(false);
                    bool running = !((Task)acceptLoop.GetValue(server)).IsCompleted;
                    server.Stop();
                    AssertTrue(running, "HTTP/3 accept loop running after start " + i + ".");
                }
            }
        }

        private static async Task TestImmediateRestartKeepsListeningAsync()
        {
            using (LoopbackServerHost host = new LoopbackServerHost(false, false, false, delegate { }))
            {
                // The accept loop of the stopped run once marked the restarted server as not listening.
                host.Server.Start();
                for (int i = 0; i < 2000; i++)
                {
                    host.Server.Stop();
                    host.Server.Start();
                    await Task.Delay(1).ConfigureAwait(false);
                    AssertTrue(host.Server.IsListening, "Listening after restart " + i + ".");
                }

                using (HttpClient client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(5);
                    for (int i = 0; i < 3; i++)
                    {
                        using (HttpResponseMessage response = await client.GetAsync(host.BaseAddress).ConfigureAwait(false))
                        {
                            AssertEquals("404", ((int)response.StatusCode).ToString(), "Status after restarting.");
                        }
                    }
                }
            }
        }

        private static async Task TestHttp3NoContentAndHeadAsync()
        {
            if (!Http3RawTestClient.IsAvailable()) return;

            Http3RawResponse noContent = await SendHttp3Async("GET", "/c/204-body", null, null).ConfigureAwait(false);
            AssertEquals("204", noContent.Headers.Get(":status"), "Status.");
            AssertEquals(0, noContent.DataFrameCount, "204 DATA frames.");
            AssertTrue(noContent.Headers.Get("content-length") == null, "204 must not carry content-length.");

            Http3RawResponse notModified = await SendHttp3Async("GET", "/c/304", null, null).ConfigureAwait(false);
            AssertEquals("304", notModified.Headers.Get(":status"), "Status.");
            AssertEquals(0, notModified.DataFrameCount, "304 DATA frames.");

            Http3RawResponse head = await SendHttp3Async("HEAD", "/c/hello", null, null).ConfigureAwait(false);
            AssertEquals("200", head.Headers.Get(":status"), "Status.");
            AssertEquals(0, head.DataFrameCount, "HEAD DATA frames.");
        }

        private static async Task TestHttp3InvalidHeaderAsync()
        {
            if (!Http3RawTestClient.IsAvailable()) return;

            Http3RawResponse response = await SendHttp3Async("GET", "/c/bad-header", null, null).ConfigureAwait(false);
            AssertTrue(response.Headers.Get("x-injected") == null, "The invalid header must be removed.");
            AssertEquals("500", response.Headers.Get(":status"), "Sending an invalid header should fail the handler.");
        }

        private static async Task TestHttp3ReadChunkBufferedAsync()
        {
            if (!Http3RawTestClient.IsAvailable()) return;

            Http3RawResponse response = await SendHttp3Async("POST", "/c/read-chunk", Encoding.UTF8.GetBytes("helloworld"), null).ConfigureAwait(false);
            AssertEquals("200", response.Headers.Get(":status"), "Status.");
            AssertEquals("helloworld|final", response.BodyString, "ReadChunk should return the body and end with a final chunk.");
        }

        private static async Task TestHttp3ContentLengthMismatchAsync()
        {
            if (!Http3RawTestClient.IsAvailable()) return;

            using (LoopbackServerHost host = new LoopbackServerHost(true, false, true, ConfigureRoutes))
            {
                await host.StartAsync().ConfigureAwait(false);
                await using (Http3RawTestClient client = await Http3RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    await using (QuicStream stream = await client.OpenRequestStreamAsync().ConfigureAwait(false))
                    {
                        List<Http3HeaderField> headers = new List<Http3HeaderField>();
                        headers.Add(new Http3HeaderField { Name = "content-length", Value = "10" });
                        await client.WriteHeadersAsync(stream, "POST", "/c/read-chunk", headers, false).ConfigureAwait(false);
                        await Http3RawTestClient.WriteDataAsync(stream, Encoding.UTF8.GetBytes("12345"), true).ConfigureAwait(false);

                        long? errorCode = await ReadStreamErrorAsync(stream).ConfigureAwait(false);
                        AssertTrue(errorCode == (long)Http3ErrorCode.MessageError, "RFC 9114 section 4.1.2: expected H3_MESSAGE_ERROR. Actual: " + errorCode);
                    }

                    Http3RawResponse second = await SendOnConnectionAsync(client, "GET", "/c/hello", null).ConfigureAwait(false);
                    AssertEquals(_HelloBody, second.BodyString, "A stream error must leave the connection usable.");
                }
            }
        }

        private static async Task TestHttp3ControlFrameOnRequestStreamAsync()
        {
            if (!Http3RawTestClient.IsAvailable()) return;

            using (LoopbackServerHost host = new LoopbackServerHost(true, false, true, ConfigureRoutes))
            {
                await host.StartAsync().ConfigureAwait(false);
                await using (Http3RawTestClient client = await Http3RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    await using (QuicStream stream = await client.OpenRequestStreamAsync().ConfigureAwait(false))
                    {
                        byte[] settingsFrame = Http3FrameSerializer.SerializeFrame(Http3SettingsSerializer.CreateSettingsFrame(new Http3Settings()));
                        await Http3RawTestClient.WriteRawAsync(stream, settingsFrame, false).ConfigureAwait(false);
                        await client.WriteHeadersAsync(stream, "GET", "/c/hello", null, true).ConfigureAwait(false);

                        long? errorCode = await ReadStreamErrorAsync(stream).ConfigureAwait(false);
                        AssertTrue(errorCode == (long)Http3ErrorCode.FrameUnexpected, "RFC 9114 section 7.2.4: expected H3_FRAME_UNEXPECTED. Actual: " + errorCode);
                    }
                }
            }
        }

        private static async Task TestHttp3TruncatedDataAsync()
        {
            if (!Http3RawTestClient.IsAvailable()) return;

            using (LoopbackServerHost host = new LoopbackServerHost(true, false, true, ConfigureRoutes))
            {
                await host.StartAsync().ConfigureAwait(false);
                await using (Http3RawTestClient client = await Http3RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    await using (QuicStream stream = await client.OpenRequestStreamAsync().ConfigureAwait(false))
                    {
                        await client.WriteHeadersAsync(stream, "POST", "/c/read-chunk", null, false).ConfigureAwait(false);
                        byte[] header = Http3FrameSerializer.SerializeFrameHeader((long)Http3FrameType.Data, 100);
                        byte[] partial = new byte[header.Length + 10];
                        Buffer.BlockCopy(header, 0, partial, 0, header.Length);
                        await Http3RawTestClient.WriteRawAsync(stream, partial, true).ConfigureAwait(false);

                        long? errorCode = await ReadStreamErrorAsync(stream).ConfigureAwait(false);
                        AssertTrue(errorCode == (long)Http3ErrorCode.FrameError, "RFC 9114 section 7.1: expected H3_FRAME_ERROR. Actual: " + errorCode);
                    }
                }
            }
        }

        private static async Task TestHttp3InvalidStaticIndexAsync()
        {
            if (!Http3RawTestClient.IsAvailable()) return;

            using (LoopbackServerHost host = new LoopbackServerHost(true, false, true, ConfigureRoutes))
            {
                await host.StartAsync().ConfigureAwait(false);
                await using (Http3RawTestClient client = await Http3RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    await using (QuicStream stream = await client.OpenRequestStreamAsync().ConfigureAwait(false))
                    {
                        // Indexed field line referencing static index 163; the static table has 99 entries.
                        byte[] headerBlock = new byte[] { 0x00, 0x00, 0xFF, 0x64 };
                        byte[] frame = Http3FrameSerializer.SerializeFrame(Http3MessageSerializer.CreateHeadersFrame(headerBlock));
                        await Http3RawTestClient.WriteRawAsync(stream, frame, true).ConfigureAwait(false);

                        long? errorCode = await ReadStreamErrorAsync(stream).ConfigureAwait(false);
                        AssertTrue(errorCode == (long)Http3ErrorCode.QpackDecompressionFailed, "RFC 9204 section 3.1: expected QPACK_DECOMPRESSION_FAILED. Actual: " + errorCode);
                    }
                }
            }
        }

        private static async Task TestHttp3StreamingEarlyResponseAsync()
        {
            if (!Http3RawTestClient.IsAvailable()) return;

            using (LoopbackServerHost host = new LoopbackServerHost(true, false, true, ConfigureRoutes, EnableStreaming))
            {
                await host.StartAsync().ConfigureAwait(false);
                await using (Http3RawTestClient client = await Http3RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    await using (QuicStream stream = await client.OpenRequestStreamAsync().ConfigureAwait(false))
                    {
                        await client.WriteHeadersAsync(stream, "POST", "/c/early", null, false).ConfigureAwait(false);
                        await Http3RawTestClient.WriteDataAsync(stream, Encoding.UTF8.GetBytes("first"), false).ConfigureAwait(false);

                        Http3RawResponse response = await Http3RawTestClient.ReadRawResponseAsync(stream, _TimeoutMs).ConfigureAwait(false);
                        AssertEquals("200", response.Headers.Get(":status"), "Status.");
                        AssertEquals("got:first", response.BodyString, "The handler should respond while the request is still open.");

                        // RFC 9114 section 4.1: the server stops reading with H3_NO_ERROR, so later writes fail.
                        long? stopCode = null;
                        Stopwatch stopwatch = Stopwatch.StartNew();
                        while (stopCode == null && stopwatch.ElapsedMilliseconds < _TimeoutMs)
                        {
                            try
                            {
                                await Http3RawTestClient.WriteDataAsync(stream, new byte[1024], false).ConfigureAwait(false);
                                await Task.Delay(20).ConfigureAwait(false);
                            }
                            catch (QuicException e)
                            {
                                stopCode = e.ApplicationErrorCode;
                            }
                        }

                        AssertTrue(stopCode == (long)Http3ErrorCode.NoError, "Expected STOP_SENDING(H3_NO_ERROR). Actual: " + stopCode);
                    }

                    Http3RawResponse second = await SendOnConnectionAsync(client, "GET", "/c/hello", null).ConfigureAwait(false);
                    AssertEquals(_HelloBody, second.BodyString, "The connection should remain usable.");
                }
            }
        }

        private static async Task TestHttp3StreamingDuplexAsync()
        {
            if (!Http3RawTestClient.IsAvailable()) return;

            using (LoopbackServerHost host = new LoopbackServerHost(true, false, true, ConfigureRoutes, EnableStreaming))
            {
                await host.StartAsync().ConfigureAwait(false);
                await using (Http3RawTestClient client = await Http3RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    await using (QuicStream stream = await client.OpenRequestStreamAsync().ConfigureAwait(false))
                    {
                        await client.WriteHeadersAsync(stream, "POST", "/c/duplex", null, false).ConfigureAwait(false);

                        string[] messages = new string[] { "alpha", "bravo", "charlie" };
                        using (CancellationTokenSource cts = new CancellationTokenSource(_TimeoutMs))
                        {
                            for (int i = 0; i < messages.Length; i++)
                            {
                                await Http3RawTestClient.WriteDataAsync(stream, Encoding.UTF8.GetBytes(messages[i]), false).ConfigureAwait(false);

                                while (true)
                                {
                                    Http3Frame frame = await Http3FrameSerializer.ReadFrameAsync(stream, cts.Token).ConfigureAwait(false);
                                    if (frame.Header.Type == (long)Http3FrameType.Headers)
                                    {
                                        NameValueCollection headers = Http3RawTestClient.DecodeHeaders(frame.Payload);
                                        AssertEquals("200", headers.Get(":status"), "Status.");
                                        AssertTrue(headers.Get("content-length") == null, "A streamed response must not declare content-length.");
                                        continue;
                                    }

                                    AssertEquals((long)Http3FrameType.Data, frame.Header.Type, "Expected DATA.");
                                    AssertEquals(messages[i], Encoding.UTF8.GetString(frame.Payload), "Echoed message " + i + " should arrive before the request ends.");
                                    break;
                                }
                            }
                        }

                        stream.CompleteWrites();
                        Http3RawResponse tail = await Http3RawTestClient.ReadRawResponseAsync(stream, _TimeoutMs).ConfigureAwait(false);
                        AssertEquals(0, tail.Body.Length, "No further body after the request ends.");
                    }
                }
            }
        }

        private static async Task<Http3RawResponse> SendHttp3Async(string method, string path, byte[] body, Action<WebserverSettings> configure)
        {
            using (LoopbackServerHost host = new LoopbackServerHost(true, false, true, ConfigureRoutes, configure))
            {
                await host.StartAsync().ConfigureAwait(false);
                await using (Http3RawTestClient client = await Http3RawTestClient.ConnectAsync(host.Port).ConfigureAwait(false))
                {
                    return await SendOnConnectionAsync(client, method, path, body).ConfigureAwait(false);
                }
            }
        }

        private static async Task<Http3RawResponse> SendOnConnectionAsync(Http3RawTestClient client, string method, string path, byte[] body)
        {
            await using (QuicStream stream = await client.OpenRequestStreamAsync().ConfigureAwait(false))
            {
                List<Http3HeaderField> headers = null;
                if (body != null)
                {
                    headers = new List<Http3HeaderField>();
                    headers.Add(new Http3HeaderField { Name = "content-length", Value = body.Length.ToString() });
                }

                await client.WriteHeadersAsync(stream, method, path, headers, body == null).ConfigureAwait(false);
                if (body != null) await Http3RawTestClient.WriteDataAsync(stream, body, true).ConfigureAwait(false);
                return await Http3RawTestClient.ReadRawResponseAsync(stream, _TimeoutMs).ConfigureAwait(false);
            }
        }

        private static async Task<long?> ReadStreamErrorAsync(QuicStream stream)
        {
            try
            {
                Http3RawResponse response = await Http3RawTestClient.ReadRawResponseAsync(stream, _TimeoutMs).ConfigureAwait(false);
                throw new InvalidOperationException("Expected the request stream to fail, but received status " + response.Headers.Get(":status") + ".");
            }
            catch (QuicException e)
            {
                return e.ApplicationErrorCode;
            }
        }

        #endregion

        #region curl

        private static async Task TestCurlHttp2Async()
        {
            string version = RunCurl("--version", out int versionExit);
            if (versionExit != 0 || version.IndexOf("HTTP2", StringComparison.OrdinalIgnoreCase) < 0) return;

            using (LoopbackServerHost host = new LoopbackServerHost(true, true, false, ConfigureRoutes))
            {
                await host.StartAsync().ConfigureAwait(false);
                string baseUrl = "https://127.0.0.1:" + host.Port;

                string chunked = RunCurl("-k --http2 -sS --max-time 10 -w \"|%{http_code}|%{http_version}\" " + baseUrl + "/c/chunked", out int chunkedExit);
                AssertEquals(0, chunkedExit, "curl HTTP/2 chunked exit code. Output: " + chunked);
                AssertEquals(_ChunkedBody + "|200|2", chunked, "curl HTTP/2 chunked output.");

                string noContent = RunCurl("-k --http2 -sS --max-time 10 -w \"|%{http_code}\" " + baseUrl + "/c/204-body", out int noContentExit);
                AssertEquals(0, noContentExit, "curl HTTP/2 204 exit code. Output: " + noContent);
                AssertEquals("|204", noContent, "curl HTTP/2 204 output.");

                string head = RunCurl("-k --http2 -sS -I --max-time 10 " + baseUrl + "/c/hello", out int headExit);
                AssertEquals(0, headExit, "curl HTTP/2 HEAD exit code. Output: " + head);
            }
        }

        private static async Task TestCurlHttp3Async()
        {
            if (!Http3RawTestClient.IsAvailable()) return;
            string version = RunCurl("--version", out int versionExit);
            if (versionExit != 0 || version.IndexOf("HTTP3", StringComparison.OrdinalIgnoreCase) < 0) return;

            using (LoopbackServerHost host = new LoopbackServerHost(true, false, true, ConfigureRoutes))
            {
                await host.StartAsync().ConfigureAwait(false);
                string output = RunCurl("-k --http3-only -sS --max-time 10 -w \"|%{http_code}|%{http_version}\" https://localhost:" + host.Port + "/c/chunked", out int exit);
                AssertEquals(0, exit, "curl HTTP/3 chunked exit code. Output: " + output);
                AssertEquals(_ChunkedBody + "|200|3", output, "curl HTTP/3 chunked output.");
            }
        }

        private static string RunCurl(string arguments, out int exitCode)
        {
            exitCode = -1;
            ProcessStartInfo startInfo = new ProcessStartInfo();
            startInfo.FileName = OperatingSystem.IsWindows() ? "curl.exe" : "curl";
            startInfo.Arguments = arguments;
            startInfo.UseShellExecute = false;
            startInfo.RedirectStandardOutput = true;
            startInfo.RedirectStandardError = true;
            startInfo.CreateNoWindow = true;

            try
            {
                using (Process process = Process.Start(startInfo))
                {
                    Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                    Task<string> stderr = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(20000))
                    {
                        try { process.Kill(); } catch (Exception) { }
                        return "curl timed out";
                    }

                    exitCode = process.ExitCode;
                    return stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return "curl not found";
            }
        }

        #endregion

        #region Routes

        private static void ConfigureRoutes(Webserver server)
        {
            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.GET, "/c/hello", SendHelloAsync);
            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.HEAD, "/c/hello", SendHelloAsync);

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.GET, "/c/chunked", async ctx =>
            {
                ctx.Response.StatusCode = 200;
                ctx.Response.ChunkedTransfer = true;
                await ctx.Response.SendChunk(Encoding.UTF8.GetBytes("part 1\n"), false, ctx.Token).ConfigureAwait(false);
                await ctx.Response.SendChunk(Encoding.UTF8.GetBytes("part 2\n"), false, ctx.Token).ConfigureAwait(false);
                await ctx.Response.SendChunk(Array.Empty<byte>(), true, ctx.Token).ConfigureAwait(false);
            });

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.GET, "/c/chunked-trailers", async ctx =>
            {
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "text/plain";
                ctx.Response.ChunkedTransfer = true;
                ctx.Response.Trailers.Add("x-checksum", "abc");
                await ctx.Response.SendChunk(Encoding.UTF8.GetBytes("part 1\n"), false, ctx.Token).ConfigureAwait(false);
                await ctx.Response.SendChunk(Encoding.UTF8.GetBytes("part 2\n"), true, ctx.Token).ConfigureAwait(false);
            });

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.GET, "/c/chunked-with-length", async ctx =>
            {
                ctx.Response.StatusCode = 200;
                ctx.Response.ChunkedTransfer = true;
                ctx.Response.Headers.Add("Content-Length", "5");
                await ctx.Response.SendChunk(Encoding.UTF8.GetBytes("part 1\n"), false, ctx.Token).ConfigureAwait(false);
                await ctx.Response.SendChunk(Encoding.UTF8.GetBytes("part 2\n"), true, ctx.Token).ConfigureAwait(false);
            });

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.GET, "/c/204", async ctx =>
            {
                ctx.Response.StatusCode = 204;
                await ctx.Response.Send(ctx.Token).ConfigureAwait(false);
            });

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.GET, "/c/204-body", async ctx =>
            {
                ctx.Response.StatusCode = 204;
                await ctx.Response.Send("this body must not be sent", ctx.Token).ConfigureAwait(false);
            });

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.GET, "/c/304", async ctx =>
            {
                ctx.Response.StatusCode = 304;
                await ctx.Response.Send(ctx.Token).ConfigureAwait(false);
            });

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.GET, "/c/bad-header", async ctx =>
            {
                ctx.Response.StatusCode = 200;
                ctx.Response.Headers.Add("X-Injected", _InjectedValue);
                await ctx.Response.Send("ok", ctx.Token).ConfigureAwait(false);
            });

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/c/read-chunk", async ctx =>
            {
                StringBuilder builder = new StringBuilder();
                bool sawFinal = false;
                for (int i = 0; i < 1000 && !sawFinal; i++)
                {
                    Chunk chunk = await ctx.Request.ReadChunk(ctx.Token).ConfigureAwait(false);
                    if (chunk.Data != null) builder.Append(Encoding.UTF8.GetString(chunk.Data));
                    sawFinal = chunk.IsFinal;
                }

                await ctx.Response.Send(builder.ToString() + (sawFinal ? "|final" : "|no-final"), ctx.Token).ConfigureAwait(false);
            });

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/c/early", async ctx =>
            {
                Chunk first = await ctx.Request.ReadChunk(ctx.Token).ConfigureAwait(false);
                string text = first.Data != null ? Encoding.UTF8.GetString(first.Data) : String.Empty;
                await ctx.Response.Send("got:" + text, ctx.Token).ConfigureAwait(false);
            });

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/c/duplex", async ctx =>
            {
                ctx.Response.StatusCode = 200;
                ctx.Response.ChunkedTransfer = true;
                while (true)
                {
                    Chunk chunk = await ctx.Request.ReadChunk(ctx.Token).ConfigureAwait(false);
                    if (chunk.Data != null && chunk.Data.Length > 0)
                    {
                        await ctx.Response.SendChunk(chunk.Data, false, ctx.Token).ConfigureAwait(false);
                    }

                    if (chunk.IsFinal) break;
                }

                await ctx.Response.SendChunk(Array.Empty<byte>(), true, ctx.Token).ConfigureAwait(false);
            });
        }

        private static void AddReadFailureRoute(Webserver server, TaskCompletionSource<bool> readFailed)
        {
            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/c/read-fail", async ctx =>
            {
                try
                {
                    await ctx.Request.ReadBodyAsync(ctx.Token).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    readFailed.TrySetResult(true);
                    throw;
                }
                catch (OperationCanceledException)
                {
                    // The reset cancels the request before or during the read.
                    readFailed.TrySetResult(true);
                    throw;
                }

                readFailed.TrySetResult(false);
                await ctx.Response.Send("unexpected", ctx.Token).ConfigureAwait(false);
            });
        }

        private static Task SendHelloAsync(HttpContextBase ctx)
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/plain";
            return ctx.Response.Send(_HelloBody, ctx.Token);
        }

        private static Task DefaultRouteAsync(HttpContextBase ctx)
        {
            ctx.Response.StatusCode = 404;
            return ctx.Response.Send(ctx.Token);
        }

        #endregion

        #region Helpers

        private static bool ContainsSettingIdentifier(byte[] payload, long identifier)
        {
            int offset = 0;
            while (offset < payload.Length)
            {
                long id = Http3VarInt.Decode(payload, offset, out int idLength);
                offset += idLength;
                Http3VarInt.Decode(payload, offset, out int valueLength);
                offset += valueLength;
                if (id == identifier) return true;
            }

            return false;
        }

        private static async Task<bool> WaitAsync(Task<bool> task)
        {
            Task completed = await Task.WhenAny(task, Task.Delay(_TimeoutMs)).ConfigureAwait(false);
            return completed == task && task.Result;
        }

        private static async Task<bool> NeverSucceedsAsync(Task<bool> readFailed)
        {
            // The handler either fails its read or is cancelled before it runs; it must never read a whole body.
            Task completed = await Task.WhenAny(readFailed, Task.Delay(1000)).ConfigureAwait(false);
            return completed != readFailed || readFailed.Result;
        }

        private static void AssertTrue(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static void AssertEquals<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new Exception(message + " Expected: " + expected + " Actual: " + actual);
            }
        }

        #endregion
    }
}
