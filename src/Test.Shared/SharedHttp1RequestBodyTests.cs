namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.Http1;
    using CoreHttpMethod = WatsonWebserver.Core.HttpMethod;

    /// <summary>
    /// Wire-level coverage for HTTP/1.1 request bodies: whether the connection stays open after each way of reading a body,
    /// pipelined requests, and the chunk reader.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    public static class SharedHttp1RequestBodyTests
    {
        private const int _TimeoutMs = 5000;
        private const string _Body = "0123456789";

        /// <summary>
        /// Get the request body tests.
        /// </summary>
        /// <returns>Ordered shared test cases.</returns>
        public static IReadOnlyList<SharedNamedTestCase> GetTests()
        {
            List<SharedNamedTestCase> tests = new List<SharedNamedTestCase>();

            foreach (string path in new string[] { "/data-async", "/data-sync", "/data-exact", "/read-body", "/echo" })
            {
                tests.Add(Create("HTTP/1.1 :: Connection stays open after the body is read by " + path, () => TestReuseAsync(path, false, 10)));
            }

            tests.Add(Create("HTTP/1.1 :: Connection stays open after a 3 MB body is read from Data", () => TestReuseAsync("/data-async", false, 3000000)));
            tests.Add(Create("HTTP/1.1 TLS :: Connection stays open after a 3 MB body is read from Data", () => TestReuseAsync("/data-async", true, 3000000)));
            tests.Add(Create("HTTP/1.1 :: Connection closes when the body was not read", () => TestClosedAsync("/data-ignored", true, "Connection: keep-alive")));
            tests.Add(Create("HTTP/1.1 :: Connection closes when part of the body was not read", () => TestClosedAsync("/data-partial", true, "Connection: keep-alive")));
            tests.Add(Create("HTTP/1.1 :: Connection closes when the response was sent before the body was read", () => TestClosedAsync("/data-late", true, "Connection: keep-alive")));
            tests.Add(Create("HTTP/1.1 :: Connection closes after a body read from Data when the client asks for it", () => TestClosedAsync("/data-async", true, "Connection: close")));
            tests.Add(Create("HTTP/1.1 :: Connection closes after a body read from Data when keep-alive is off", () => TestClosedAsync("/data-async", false, "Connection: keep-alive")));
            tests.Add(Create("HTTP/1.1 :: Pipelined uploads read from Data are all answered", TestPipelinedUploadsAsync));
            tests.Add(Create("HTTP/1.1 :: Pipelined requests without a body are all answered", TestPipelinedGetsAsync));
            tests.Add(Create("HTTP/1.1 :: A pipelined request that arrives in two parts is answered", TestPipelinedSplitAsync));
            tests.Add(Create("HTTP/1.1 :: Connection stays open after a chunked upload", TestChunkedReuseAsync));
            tests.Add(Create("HTTP/1.1 :: A disconnect after the body was read from Data cancels the request", TestDisconnectAsync));
            tests.Add(Create("HTTP/1.1 chunk reader :: Chunks of every size arrive whole", TestChunkSizesAsync));
            tests.Add(Create("HTTP/1.1 chunk reader :: A large declared length reserves little memory", TestDeclaredLengthAsync));

            tests.Add(Create("HTTP/1.1 :: Stop closes an idle keep-alive connection", () => TestStopAsync(false, false)));
            tests.Add(Create("HTTP/1.1 :: Dispose closes an idle keep-alive connection", () => TestStopAsync(true, false)));
            tests.Add(Create("HTTP/1.1 TLS :: Stop closes an idle keep-alive connection", () => TestStopAsync(false, true)));
            tests.Add(Create("HTTP/1.1 :: A request in progress at Stop is answered, then the connection closes", TestStopInProgressAsync));

            const string chunked = "Transfer-Encoding: chunked\r\n";
            const string end = "0\r\n\r\n";

            // A correct chunked body: such a request may be refused for its headers only.
            const string hello = "5\r\nhello\r\n" + end;
            AddFraming(tests, "Trailers are read with the body", chunked, "5\r\nhello\r\n0\r\nX-A: 1\r\nX-B: 2\r\n\r\n", "200");
            AddFraming(tests, "Chunk extensions and leading zeros are accepted", chunked, "0005 ;a=\"b\"\r\nhello\r\n0;c\r\n\r\n", "200");
            AddFraming(tests, "Transfer-Encoding gzip, chunked is accepted", "Transfer-Encoding: gzip, Chunked\r\n", "5\r\nhello\r\n" + end, "200");
            AddFraming(tests, "Transfer-Encoding over two lines is one list", "Transfer-Encoding: gzip\r\n" + chunked, "5\r\nhello\r\n" + end, "200");
            AddFraming(tests, "A request hidden in the trailers is refused", chunked, "5\r\nhello\r\n0\r\nX-A: 1\r\n", "400");
            AddFraming(tests, "A trailer name with a space is refused", chunked, "0\r\nGET /x: 1\r\n\r\n", "400");
            AddFraming(tests, "A folded trailer is refused", chunked, "0\r\nX-A: 1\r\n b: 2\r\n\r\n", "400");
            AddFraming(tests, "Trailers of more than 64 KB are refused", chunked, "0\r\nX-A: " + new string('t', 66000) + "\r\n\r\n", "400");
            AddFraming(tests, "Many trailers of more than 64 KB together are refused", chunked, "0\r\n" + string.Concat(Enumerable.Repeat("X-A: " + new string('t', 995) + "\r\n", 66)) + "\r\n", "400");
            AddFraming(tests, "A trailer without a name is refused", chunked, "0\r\n: 1\r\n\r\n", "400");
            AddFraming(tests, "A trailer with a CR alone is refused", chunked, "0\r\nX-A: 1\rX-B: 2\r\n\r\n", "400");
            AddFraming(tests, "A chunk size line with an LF alone in it is refused", chunked, "5;a\nb\r\nhello\r\n" + end, "400");
            AddFraming(tests, "A chunk size line with a CR alone is refused", chunked, "5;a\rb\r\nhello\r\n" + end, "400");
            AddFraming(tests, "Bytes after the data of a chunk are refused", chunked, "5\r\nhelloMORE\r\n" + end, "400");
            AddFraming(tests, "A chunk size line of more than 8 KB is refused", chunked, new string('0', 9000) + "5\r\nhello\r\n" + end, "400");
            AddFraming(tests, "A chunk size line that ends in LF alone is refused", chunked, "5;a\nhello\r\n" + end, "400");
            AddFraming(tests, "Chunk data that ends in LF alone is refused", chunked, "5\r\nhello\n" + end, "400");
            foreach (string size in new string[] { "", " 5", "+5", "-5", "0x5", "5 5", "FFFFFFFF", "80000000", "100000005" })
                AddFraming(tests, "Chunk size '" + size + "' is refused", chunked, size + "\r\nhello\r\n" + end, "400");
            foreach (string value in new string[] { "gzip", "identity", "xchunked", "identity, chunked", "chunked, identity", "chunked, chunked", "" })
                AddFraming(tests, "Transfer-Encoding '" + value + "' is refused", "Transfer-Encoding: " + value + "\r\n", hello, "400");
            AddFraming(tests, "Transfer-Encoding chunked on two lines is refused", chunked + chunked, hello, "400");
            AddFraming(tests, "A space before the colon of a header is refused", "Transfer-Encoding : chunked\r\n", hello, "400");
            AddFraming(tests, "A tab before the colon of a header is refused", "Transfer-Encoding\t: chunked\r\n", hello, "400");
            AddFraming(tests, "A CR alone in a header is refused", "X-A: 1\rTransfer-Encoding: chunked\r\n", hello, "400");
            AddFraming(tests, "Content-Length with a sign is refused", "Content-Length: +5\r\n", "hello", "400");

            return tests.ToArray();
        }

        #region Framing

        private static void AddFraming(List<SharedNamedTestCase> tests, string name, string headers, string body, string status)
        {
            tests.Add(Create("HTTP/1.1 framing :: " + name, () => TestFramingAsync(headers, body, status)));
        }

        /// <summary>
        /// Send a request with another one right after it.  The second is answered only when the first is accepted.
        /// </summary>
        private static async Task TestFramingAsync(string headers, string body, string status)
        {
            int next = 0;
            Action<Webserver> routes = server =>
            {
                server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/first", async (HttpContextBase context) =>
                {
                    byte[] data = await context.Request.ReadBodyAsync(context.Token).ConfigureAwait(false);
                    await context.Response.Send(Encoding.UTF8.GetString(data), context.Token).ConfigureAwait(false);
                });
                server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.GET, "/next", async (HttpContextBase context) =>
                {
                    Interlocked.Increment(ref next);
                    await context.Response.Send("next", context.Token).ConfigureAwait(false);
                });
            };

            using (LoopbackServerHost host = new LoopbackServerHost(false, false, false, routes, settings => settings.IO.EnableKeepAlive = true))
            using (TcpClient client = new TcpClient())
            {
                await host.StartAsync().ConfigureAwait(false);

                using (Stream stream = await ConnectAsync(client, host.Port, false).ConfigureAwait(false))
                {
                    await SendAsync(stream, "POST /first HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: keep-alive\r\n" + headers + "\r\n" + body
                        + "GET /next HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: keep-alive\r\n\r\n").ConfigureAwait(false);
                    RawAnswer answer = await ReadAnswerAsync(stream).ConfigureAwait(false);
                    AssertContains("http/1.1 " + status, answer.Head.ToLowerInvariant(), "The answer");

                    if (status == "200")
                    {
                        AssertEqual("hello", answer.Body, "The body");
                        AssertEqual("next", (await ReadAnswerAsync(stream).ConfigureAwait(false)).Body, "The next request");
                    }
                    else
                    {
                        // Unread bytes can turn the close into a reset.
                        try
                        {
                            AssertEqual("-1", (await ReadByteAsync(stream).ConfigureAwait(false)).ToString(), "The byte after the answer");
                        }
                        catch (IOException)
                        {
                        }

                        AssertEqual("0", next.ToString(), "Requests handled after the refused one");
                    }
                }
            }
        }

        #endregion

        #region Stop

        /// <summary>
        /// After Stop, a connection that waits for its next request is closed, and nothing that is sent on it is answered.
        /// </summary>
        private static async Task TestStopAsync(bool dispose, bool tls)
        {
            int served = 0;
            Action<Webserver> routes = server =>
            {
                server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.GET, "/hello", async (HttpContextBase context) =>
                {
                    Interlocked.Increment(ref served);
                    await context.Response.Send("hello", context.Token).ConfigureAwait(false);
                });
            };

            using (LoopbackServerHost host = new LoopbackServerHost(tls, false, false, routes, settings => settings.IO.EnableKeepAlive = true))
            using (TcpClient client = new TcpClient())
            {
                await host.StartAsync().ConfigureAwait(false);
                const string request = "GET /hello HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: keep-alive\r\n\r\n";

                using (Stream stream = await ConnectAsync(client, host.Port, tls).ConfigureAwait(false))
                {
                    await SendAsync(stream, request).ConfigureAwait(false);
                    AssertEqual("hello", (await ReadAnswerAsync(stream).ConfigureAwait(false)).Body, "The answer before the stop");

                    if (dispose) host.Server.Dispose();
                    else host.Server.Stop();

                    AssertEqual("-1", (await ReadByteAsync(stream).ConfigureAwait(false)).ToString(), "The connection after the stop");
                    try
                    {
                        await SendAsync(stream, request).ConfigureAwait(false);
                        AssertEqual("-1", (await ReadByteAsync(stream).ConfigureAwait(false)).ToString(), "The answer to a request after the stop");
                    }
                    catch (IOException)
                    {
                    }

                    AssertEqual("1", served.ToString(), "Requests served");
                }
            }
        }

        /// <summary>
        /// Stop does not cut short a request that is being handled.
        /// </summary>
        private static async Task TestStopInProgressAsync()
        {
            TaskCompletionSource entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<Webserver> routes = server =>
            {
                server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.GET, "/slow", async (HttpContextBase context) =>
                {
                    entered.TrySetResult();
                    await release.Task.ConfigureAwait(false);
                    await context.Response.Send("done").ConfigureAwait(false);
                });
            };

            using (LoopbackServerHost host = new LoopbackServerHost(false, false, false, routes, settings => settings.IO.EnableKeepAlive = true))
            using (TcpClient client = new TcpClient())
            {
                await host.StartAsync().ConfigureAwait(false);

                using (Stream stream = await ConnectAsync(client, host.Port, false).ConfigureAwait(false))
                {
                    await SendAsync(stream, "GET /slow HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: keep-alive\r\n\r\n").ConfigureAwait(false);
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    host.Server.Stop();
                    release.SetResult();

                    AssertEqual("done", (await ReadAnswerAsync(stream).ConfigureAwait(false)).Body, "The answer to the request in progress");
                    AssertEqual("-1", (await ReadByteAsync(stream).ConfigureAwait(false)).ToString(), "The connection after the answer");
                }
            }
        }

        #endregion

        #region Connection-Reuse

        private static async Task TestReuseAsync(string path, bool tls, int size)
        {
            using (LoopbackServerHost host = CreateHost(tls, true))
            using (TcpClient client = new TcpClient())
            {
                await host.StartAsync().ConfigureAwait(false);

                using (Stream stream = await ConnectAsync(client, host.Port, tls).ConfigureAwait(false))
                {
                    string body = new string('x', size);

                    for (int i = 0; i < 3; i++)
                    {
                        await SendAsync(stream, Request(path, body, "Connection: keep-alive")).ConfigureAwait(false);
                        RawAnswer answer = await ReadAnswerAsync(stream).ConfigureAwait(false);
                        AssertEqual(path == "/echo" ? body : size.ToString(), answer.Body, "Answer " + i);
                        AssertContains("connection: keep-alive", answer.Head.ToLowerInvariant(), "Answer " + i);
                    }
                }
            }
        }

        private static async Task TestClosedAsync(string path, bool keepAlive, string header)
        {
            using (LoopbackServerHost host = CreateHost(false, keepAlive))
            using (TcpClient client = new TcpClient())
            {
                await host.StartAsync().ConfigureAwait(false);

                using (Stream stream = await ConnectAsync(client, host.Port, false).ConfigureAwait(false))
                {
                    await SendAsync(stream, Request(path, _Body, header)).ConfigureAwait(false);
                    RawAnswer answer = await ReadAnswerAsync(stream).ConfigureAwait(false);
                    AssertContains("connection: close", answer.Head.ToLowerInvariant(), "The answer");
                    AssertEqual("-1", (await ReadByteAsync(stream).ConfigureAwait(false)).ToString(), "The byte after the answer");
                }
            }
        }

        private static async Task TestChunkedReuseAsync()
        {
            using (LoopbackServerHost host = CreateHost(false, true))
            using (TcpClient client = new TcpClient())
            {
                await host.StartAsync().ConfigureAwait(false);

                using (Stream stream = await ConnectAsync(client, host.Port, false).ConfigureAwait(false))
                {
                    int[] chunks = new int[] { 1, 65536, 1500000, 3 };
                    StringBuilder request = new StringBuilder("POST /chunks HTTP/1.1\r\nHost: 127.0.0.1\r\nTransfer-Encoding: chunked\r\nConnection: keep-alive\r\n\r\n");
                    foreach (int chunk in chunks) request.Append(chunk.ToString("X")).Append("\r\n").Append(new string('c', chunk)).Append("\r\n");
                    request.Append("0\r\n\r\n");

                    for (int i = 0; i < 2; i++)
                    {
                        await SendAsync(stream, request.ToString()).ConfigureAwait(false);
                        AssertEqual("1565540", (await ReadAnswerAsync(stream).ConfigureAwait(false)).Body, "Bytes of upload " + i);
                    }
                }
            }
        }

        private static async Task TestDisconnectAsync()
        {
            TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            Action<Webserver> routes = server => server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/slow", async (HttpContextBase context) =>
            {
                await ReadToEndAsync(context.Request.Data, 4096).ConfigureAwait(false);
                started.TrySetResult(true);

                try
                {
                    await Task.Delay(_TimeoutMs * 2, context.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    canceled.TrySetResult(true);
                }
            });

            using (LoopbackServerHost host = new LoopbackServerHost(false, false, false, routes, settings => settings.IO.EnableKeepAlive = true))
            {
                await host.StartAsync().ConfigureAwait(false);

                using (TcpClient client = new TcpClient())
                {
                    Stream stream = await ConnectAsync(client, host.Port, false).ConfigureAwait(false);
                    await SendAsync(stream, Request("/slow", _Body, "Connection: keep-alive")).ConfigureAwait(false);
                    await WithTimeoutAsync(started.Task, "The handler did not start.").ConfigureAwait(false);
                }

                await WithTimeoutAsync(canceled.Task, "The request was not canceled after the client disconnected.").ConfigureAwait(false);
            }
        }

        #endregion

        #region Pipelining

        private static async Task TestPipelinedUploadsAsync()
        {
            using (LoopbackServerHost host = CreateHost(false, true))
            using (TcpClient client = new TcpClient())
            {
                await host.StartAsync().ConfigureAwait(false);

                using (Stream stream = await ConnectAsync(client, host.Port, false).ConfigureAwait(false))
                {
                    StringBuilder requests = new StringBuilder();
                    for (int i = 1; i <= 4; i++) requests.Append(Request("/data-async", new string('p', i * 3000), "Connection: keep-alive"));
                    await SendAsync(stream, requests.ToString()).ConfigureAwait(false);
                    for (int i = 1; i <= 4; i++) AssertEqual((i * 3000).ToString(), (await ReadAnswerAsync(stream).ConfigureAwait(false)).Body, "Pipelined upload " + i);
                }
            }
        }

        private static async Task TestPipelinedGetsAsync()
        {
            using (LoopbackServerHost host = CreateHost(false, true))
            using (TcpClient client = new TcpClient())
            {
                await host.StartAsync().ConfigureAwait(false);

                using (Stream stream = await ConnectAsync(client, host.Port, false).ConfigureAwait(false))
                {
                    string request = "GET /hello HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: keep-alive\r\n\r\n";
                    await SendAsync(stream, request + request + request).ConfigureAwait(false);
                    for (int i = 0; i < 3; i++) AssertEqual("hello", (await ReadAnswerAsync(stream).ConfigureAwait(false)).Body, "Pipelined request " + i);
                }
            }
        }

        private static async Task TestPipelinedSplitAsync()
        {
            using (LoopbackServerHost host = CreateHost(false, true))
            using (TcpClient client = new TcpClient())
            {
                await host.StartAsync().ConfigureAwait(false);

                using (Stream stream = await ConnectAsync(client, host.Port, false).ConfigureAwait(false))
                {
                    string request = Request("/data-async", _Body, "Connection: keep-alive");

                    for (int cut = 1; cut < request.Length; cut += 7)
                    {
                        await SendAsync(stream, request + request.Substring(0, cut)).ConfigureAwait(false);
                        AssertEqual("10", (await ReadAnswerAsync(stream).ConfigureAwait(false)).Body, "First request, cut " + cut);
                        await SendAsync(stream, request.Substring(cut)).ConfigureAwait(false);
                        AssertEqual("10", (await ReadAnswerAsync(stream).ConfigureAwait(false)).Body, "Second request, cut " + cut);
                    }
                }
            }
        }

        #endregion

        #region Chunk-Reader

        private static async Task TestChunkSizesAsync()
        {
            foreach (int size in new int[] { 1, 65535, 65536, 65537, 1048575, 1048576, 1048577, 5000000 })
            {
                byte[] payload = new byte[size];
                new Random(size).NextBytes(payload);

                using (MemoryStream message = new MemoryStream())
                {
                    message.Write(Encoding.ASCII.GetBytes(size.ToString("x") + ";name=value\r\n"));
                    message.Write(payload);
                    message.Write(Encoding.ASCII.GetBytes("\r\n0\r\n\r\n"));
                    message.Position = 0;

                    Chunk chunk = await Http1ChunkReader.ReadAsync(message, 4096).ConfigureAwait(false);
                    Chunk last = await Http1ChunkReader.ReadAsync(message, 4096).ConfigureAwait(false);
                    if (chunk.IsFinal || chunk.Length != size || !chunk.Data.AsSpan().SequenceEqual(payload)) throw new InvalidOperationException("A chunk of " + size + " bytes did not arrive whole.");
                    if (chunk.Metadata != "name=value") throw new InvalidOperationException("The chunk extension is " + chunk.Metadata + ".");
                    if (!last.IsFinal || message.Position != message.Length) throw new InvalidOperationException("The end after a chunk of " + size + " bytes was not read.");
                }
            }
        }

        private static async Task TestDeclaredLengthAsync()
        {
            using (MemoryStream message = new MemoryStream(Encoding.ASCII.GetBytes("40000000\r\nonly this")))
            {
                long before = GC.GetTotalAllocatedBytes(true);
                bool refused = false;

                try
                {
                    await Http1ChunkReader.ReadAsync(message, 65536).ConfigureAwait(false);
                }
                catch (MalformedHttpRequestException)
                {
                    refused = true;
                }

                long allocated = GC.GetTotalAllocatedBytes(true) - before;
                if (!refused) throw new InvalidOperationException("A chunk that ended early was accepted.");
                if (allocated > 64 * 1048576) throw new InvalidOperationException("A declared length of 1 GB allocated " + allocated + " bytes.");
            }
        }

        #endregion

        #region Helpers

        private static SharedNamedTestCase Create(string name, Func<Task> run)
        {
            return new SharedNamedTestCase(name, run);
        }

        private static LoopbackServerHost CreateHost(bool tls, bool keepAlive)
        {
            return new LoopbackServerHost(tls, false, false, ConfigureRoutes, settings => settings.IO.EnableKeepAlive = keepAlive);
        }

        private static void ConfigureRoutes(Webserver server)
        {
            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.GET, "/hello", async (HttpContextBase context) =>
                await context.Response.Send("hello", context.Token).ConfigureAwait(false));

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/data-async", async (HttpContextBase context) =>
            {
                long count = await ReadToEndAsync(context.Request.Data, 65536).ConfigureAwait(false);
                await context.Response.Send(count.ToString(), context.Token).ConfigureAwait(false);
            });

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/data-sync", async (HttpContextBase context) =>
            {
                byte[] buffer = new byte[4096];
                long count = 0;
                int read;
                while ((read = context.Request.Data.Read(buffer, 0, buffer.Length)) > 0) count += read;
                await context.Response.Send(count.ToString(), context.Token).ConfigureAwait(false);
            });

            // Reads what Content-Length declares and does not look for the end.
            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/data-exact", async (HttpContextBase context) =>
            {
                byte[] buffer = new byte[context.Request.ContentLength];
                await context.Request.Data.ReadExactlyAsync(buffer, context.Token).ConfigureAwait(false);
                await context.Response.Send(buffer.Length.ToString(), context.Token).ConfigureAwait(false);
            });

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/read-body", async (HttpContextBase context) =>
            {
                byte[] body = await context.Request.ReadBodyAsync(context.Token).ConfigureAwait(false);
                await context.Response.Send(body.Length.ToString(), context.Token).ConfigureAwait(false);
            });

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/echo", async (HttpContextBase context) =>
                await context.Response.Send(context.Request.ContentLength, context.Request.Data, context.Token).ConfigureAwait(false));

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/data-ignored", async (HttpContextBase context) =>
                await context.Response.Send("ignored", context.Token).ConfigureAwait(false));

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/data-partial", async (HttpContextBase context) =>
            {
                await context.Request.Data.ReadExactlyAsync(new byte[_Body.Length - 1], context.Token).ConfigureAwait(false);
                await context.Response.Send("partial", context.Token).ConfigureAwait(false);
            });

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/data-late", async (HttpContextBase context) =>
            {
                await context.Response.Send("late", context.Token).ConfigureAwait(false);

                try
                {
                    await ReadToEndAsync(context.Request.Data, 4096).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException || e is ObjectDisposedException)
                {
                    // The connection is closed already.
                }
            });

            server.Routes.PostAuthentication.Static.Add(CoreHttpMethod.POST, "/chunks", async (HttpContextBase context) =>
            {
                long count = 0;
                Chunk chunk;

                do
                {
                    chunk = await context.Request.ReadChunk(context.Token).ConfigureAwait(false);
                    count += chunk.Length;
                }
                while (!chunk.IsFinal);

                await context.Response.Send(count.ToString(), context.Token).ConfigureAwait(false);
            });
        }

        private static async Task<long> ReadToEndAsync(Stream data, int bufferSize)
        {
            byte[] buffer = new byte[bufferSize];
            long count = 0;
            int read;
            while ((read = await data.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0) count += read;
            return count;
        }

        private static string Request(string path, string body, string header)
        {
            return "POST " + path + " HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Length: " + body.Length + "\r\n" + header + "\r\n\r\n" + body;
        }

        private static async Task<Stream> ConnectAsync(TcpClient client, int port, bool tls)
        {
            await client.ConnectAsync("127.0.0.1", port).ConfigureAwait(false);
            if (!tls) return client.GetStream();

            SslStream secure = new SslStream(client.GetStream(), false, (sender, certificate, chain, errors) => true);
            await secure.AuthenticateAsClientAsync("localhost").ConfigureAwait(false);
            return secure;
        }

        private static async Task SendAsync(Stream stream, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }

        private static async Task<int> ReadByteAsync(Stream stream)
        {
            byte[] one = new byte[1];

            using (CancellationTokenSource timeout = new CancellationTokenSource(_TimeoutMs))
            {
                try
                {
                    return await stream.ReadAsync(one.AsMemory(), timeout.Token).ConfigureAwait(false) < 1 ? -1 : one[0];
                }
                catch (OperationCanceledException)
                {
                    throw new InvalidOperationException("The server neither answered nor closed the connection within " + _TimeoutMs + " ms.");
                }
                catch (IOException)
                {
                    // Closed with unread bytes: a reset instead of an orderly end.
                    return -1;
                }
            }
        }

        private static async Task<RawAnswer> ReadAnswerAsync(Stream stream)
        {
            StringBuilder head = new StringBuilder();

            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                int value = await ReadByteAsync(stream).ConfigureAwait(false);
                if (value < 0) throw new InvalidOperationException("The connection ended within the headers of an answer: '" + head + "'.");
                head.Append((char)value);
            }

            int length = 0;
            foreach (string line in head.ToString().Split("\r\n"))
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = Int32.Parse(line.Substring(15).Trim());
            }

            byte[] body = new byte[length];

            using (CancellationTokenSource timeout = new CancellationTokenSource(_TimeoutMs))
            {
                await stream.ReadExactlyAsync(body, timeout.Token).ConfigureAwait(false);
            }

            return new RawAnswer(head.ToString(), Encoding.ASCII.GetString(body));
        }

        private static async Task WithTimeoutAsync(Task task, string message)
        {
            if (await Task.WhenAny(task, Task.Delay(_TimeoutMs)).ConfigureAwait(false) != task) throw new InvalidOperationException(message);
        }

        private static void AssertEqual(string expected, string actual, string what)
        {
            if (!String.Equals(expected, actual, StringComparison.Ordinal))
                throw new InvalidOperationException(what + ": expected '" + Shorten(expected) + "' and got '" + Shorten(actual) + "'.");
        }

        private static void AssertContains(string expected, string actual, string what)
        {
            if (!actual.Contains(expected, StringComparison.Ordinal)) throw new InvalidOperationException(what + " lacks '" + expected + "': " + actual);
        }

        private static string Shorten(string text)
        {
            return text.Length > 100 ? text.Substring(0, 100) + "..." : text;
        }

        private sealed class RawAnswer
        {
            internal string Head { get; }

            internal string Body { get; }

            internal RawAnswer(string head, string body)
            {
                Head = head;
                Body = body;
            }
        }

        #endregion
    }
}
