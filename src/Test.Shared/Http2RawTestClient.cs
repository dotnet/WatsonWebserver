namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver.Core.Hpack;
    using WatsonWebserver.Core.Http2;

    /// <summary>
    /// Minimal frame-level HTTP/2 prior-knowledge client for wire-level tests.
    /// It acknowledges SETTINGS and answers nothing else on its own, so tests see every frame the server sends.
    /// </summary>
    public sealed class Http2RawTestClient : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Connected network stream.
        /// </summary>
        public NetworkStream Stream
        {
            get
            {
                return _Stream;
            }
        }

        /// <summary>
        /// Authority sent with requests.
        /// </summary>
        public string Authority
        {
            get
            {
                return _Authority;
            }
        }

        #endregion

        #region Private-Members

        private readonly TcpClient _Client;
        private readonly NetworkStream _Stream;
        private readonly string _Authority;
        private readonly Queue<Http2RawFrame> _Pending = new Queue<Http2RawFrame>();

        #endregion

        #region Constructors-and-Factories

        private Http2RawTestClient(TcpClient client, int port)
        {
            _Client = client;
            _Stream = client.GetStream();
            _Authority = "127.0.0.1:" + port.ToString();
        }

        /// <summary>
        /// Connect and complete the prior-knowledge handshake.
        /// </summary>
        /// <param name="port">Server port.</param>
        /// <returns>Connected client.</returns>
        public static async Task<Http2RawTestClient> ConnectAsync(int port)
        {
            TcpClient client = new TcpClient();
            try
            {
                await client.ConnectAsync("127.0.0.1", port).ConfigureAwait(false);
                Http2RawTestClient raw = new Http2RawTestClient(client, port);
                await Http2SharedTestUtilities.PerformClientHandshakeAsync(raw._Stream).ConfigureAwait(false);
                return raw;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Send a request HEADERS frame.
        /// </summary>
        /// <param name="streamId">Stream identifier.</param>
        /// <param name="method">Request method.</param>
        /// <param name="path">Request path.</param>
        /// <param name="additionalHeaders">Extra regular headers, or null.</param>
        /// <param name="endStream">Set END_STREAM.</param>
        /// <returns>Task.</returns>
        public Task SendHeadersAsync(int streamId, string method, string path, List<HpackHeaderField> additionalHeaders, bool endStream)
        {
            List<HpackHeaderField> headers = new List<HpackHeaderField>();
            headers.Add(new HpackHeaderField { Name = ":method", Value = method });
            headers.Add(new HpackHeaderField { Name = ":scheme", Value = "http" });
            headers.Add(new HpackHeaderField { Name = ":authority", Value = _Authority });
            headers.Add(new HpackHeaderField { Name = ":path", Value = path });
            if (additionalHeaders != null) headers.AddRange(additionalHeaders);

            return SendHeaderBlockAsync(streamId, HpackCodec.Encode(headers), endStream);
        }

        /// <summary>
        /// Send a trailing HEADERS frame, which always ends the stream.
        /// </summary>
        /// <param name="streamId">Stream identifier.</param>
        /// <param name="trailers">Trailer fields.</param>
        /// <returns>Task.</returns>
        public Task SendTrailersAsync(int streamId, List<HpackHeaderField> trailers)
        {
            return SendHeaderBlockAsync(streamId, HpackCodec.Encode(trailers), true);
        }

        /// <summary>
        /// Send a DATA frame.
        /// </summary>
        /// <param name="streamId">Stream identifier.</param>
        /// <param name="data">Payload.</param>
        /// <param name="endStream">Set END_STREAM.</param>
        /// <returns>Task.</returns>
        public Task SendDataAsync(int streamId, byte[] data, bool endStream)
        {
            byte[] payload = data ?? Array.Empty<byte>();
            Http2RawFrame frame = new Http2RawFrame(
                new Http2FrameHeader
                {
                    Length = payload.Length,
                    Type = Http2FrameType.Data,
                    Flags = endStream ? (byte)Http2FrameFlags.EndStreamOrAck : (byte)Http2FrameFlags.None,
                    StreamIdentifier = streamId
                },
                payload);

            return WriteFrameAsync(frame);
        }

        /// <summary>
        /// Send RST_STREAM.
        /// </summary>
        /// <param name="streamId">Stream identifier.</param>
        /// <param name="errorCode">Error code.</param>
        /// <returns>Task.</returns>
        public Task SendResetAsync(int streamId, Http2ErrorCode errorCode)
        {
            return WriteFrameAsync(Http2FrameSerializer.CreateRstStreamFrame(new Http2RstStreamFrame
            {
                StreamIdentifier = streamId,
                ErrorCode = errorCode
            }));
        }

        /// <summary>
        /// Send a PING and wait for its acknowledgement, returning every other frame received meanwhile.
        /// </summary>
        /// <param name="timeoutMs">Timeout.</param>
        /// <returns>Frames received before the acknowledgement.</returns>
        public async Task<List<Http2RawFrame>> PingAsync(int timeoutMs)
        {
            byte[] opaque = new byte[] { 9, 8, 7, 6, 5, 4, 3, 2 };
            await WriteFrameAsync(Http2FrameSerializer.CreatePingFrame(new Http2PingFrame { OpaqueData = opaque })).ConfigureAwait(false);

            List<Http2RawFrame> others = new List<Http2RawFrame>();
            while (true)
            {
                Http2RawFrame frame = await ReadFrameAsync(timeoutMs).ConfigureAwait(false);
                bool ack = (frame.Header.Flags & (byte)Http2FrameFlags.EndStreamOrAck) != 0;
                if (frame.Header.Type == Http2FrameType.Ping && ack) return others;
                others.Add(frame);
            }
        }

        /// <summary>
        /// Read the next frame, acknowledging SETTINGS frames transparently.
        /// </summary>
        /// <param name="timeoutMs">Timeout.</param>
        /// <returns>Frame.</returns>
        public async Task<Http2RawFrame> ReadFrameAsync(int timeoutMs)
        {
            if (_Pending.Count > 0) return _Pending.Dequeue();

            using (CancellationTokenSource cts = new CancellationTokenSource(timeoutMs))
            {
                while (true)
                {
                    Http2RawFrame frame;
                    try
                    {
                        frame = await Http2FrameSerializer.ReadFrameAsync(_Stream, cts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw new TimeoutException("No HTTP/2 frame arrived within " + timeoutMs + "ms.");
                    }

                    if (frame.Header.Type == Http2FrameType.Settings)
                    {
                        bool ack = (frame.Header.Flags & (byte)Http2FrameFlags.EndStreamOrAck) != 0;
                        if (!ack) await WriteFrameAsync(Http2FrameSerializer.CreateSettingsAcknowledgementFrame()).ConfigureAwait(false);
                        continue;
                    }

                    return frame;
                }
            }
        }

        /// <summary>
        /// Return a frame to the front of the read queue.
        /// </summary>
        /// <param name="frame">Frame.</param>
        public void Requeue(Http2RawFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            Queue<Http2RawFrame> copy = new Queue<Http2RawFrame>(_Pending);
            _Pending.Clear();
            _Pending.Enqueue(frame);
            while (copy.Count > 0) _Pending.Enqueue(copy.Dequeue());
        }

        /// <summary>
        /// Read frames for a stream until it ends (END_STREAM or RST_STREAM) or the connection is closed with GOAWAY.
        /// Frames for other streams and connection-level frames other than GOAWAY are ignored.
        /// </summary>
        /// <param name="streamId">Stream identifier.</param>
        /// <param name="timeoutMs">Per-frame timeout.</param>
        /// <returns>Stream result.</returns>
        public async Task<Http2RawStreamResult> ReadStreamAsync(int streamId, int timeoutMs)
        {
            Http2RawStreamResult result = new Http2RawStreamResult();
            MemoryStream body = new MemoryStream();
            MemoryStream headerBlock = new MemoryStream();
            bool headersDone = false;

            using (body)
            using (headerBlock)
            {
                while (true)
                {
                    Http2RawFrame frame = await ReadFrameAsync(timeoutMs).ConfigureAwait(false);

                    if (frame.Header.Type == Http2FrameType.GoAway)
                    {
                        result.GoAwayCode = Http2FrameSerializer.ReadGoAwayFrame(frame).ErrorCode;
                        break;
                    }

                    if (frame.Header.StreamIdentifier != streamId) continue;
                    result.Frames.Add(frame);
                    bool endStream = (frame.Header.Flags & (byte)Http2FrameFlags.EndStreamOrAck) != 0;

                    if (frame.Header.Type == Http2FrameType.RstStream)
                    {
                        result.ResetCode = Http2FrameSerializer.ReadRstStreamFrame(frame).ErrorCode;
                        break;
                    }

                    if (frame.Header.Type == Http2FrameType.Headers || frame.Header.Type == Http2FrameType.Continuation)
                    {
                        headerBlock.Write(frame.Payload, 0, frame.Payload.Length);
                        if ((frame.Header.Flags & (byte)Http2FrameFlags.EndHeaders) != 0)
                        {
                            List<HpackHeaderField> fields = HpackCodec.Decode(headerBlock.ToArray());
                            for (int i = 0; i < fields.Count; i++)
                            {
                                if (headersDone) result.Trailers.Add(fields[i].Name, fields[i].Value);
                                else result.Headers.Add(fields[i].Name, fields[i].Value);
                            }

                            headerBlock.SetLength(0);
                            if (!headersDone && endStream) result.EndStreamOnHeaders = true;
                            headersDone = true;
                        }
                    }
                    else if (frame.Header.Type == Http2FrameType.Data)
                    {
                        result.DataFrameCount++;
                        body.Write(frame.Payload, 0, frame.Payload.Length);
                    }

                    if (endStream)
                    {
                        result.EndStream = true;
                        break;
                    }
                }

                result.Body = body.ToArray();
            }

            return result;
        }

        /// <summary>
        /// Dispose.
        /// </summary>
        public void Dispose()
        {
            _Stream.Dispose();
            _Client.Dispose();
        }

        #endregion

        #region Private-Methods

        private Task SendHeaderBlockAsync(int streamId, byte[] block, bool endStream)
        {
            byte flags = (byte)Http2FrameFlags.EndHeaders;
            if (endStream) flags = (byte)(flags | (byte)Http2FrameFlags.EndStreamOrAck);

            Http2RawFrame frame = new Http2RawFrame(
                new Http2FrameHeader
                {
                    Length = block.Length,
                    Type = Http2FrameType.Headers,
                    Flags = flags,
                    StreamIdentifier = streamId
                },
                block);

            return WriteFrameAsync(frame);
        }

        private async Task WriteFrameAsync(Http2RawFrame frame)
        {
            byte[] bytes = Http2FrameSerializer.SerializeFrame(frame);
            await _Stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            await _Stream.FlushAsync().ConfigureAwait(false);
        }

        #endregion
    }
}
