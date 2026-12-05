namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.IO;
    using System.Net;
    using System.Net.Quic;
    using System.Net.Security;
    using System.Security.Authentication;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver.Core.Http3;

    /// <summary>
    /// Minimal frame-level HTTP/3 client for wire-level tests.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    public sealed class Http3RawTestClient : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// Underlying QUIC connection.
        /// </summary>
        public QuicConnection Connection
        {
            get
            {
                return _Connection;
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

        /// <summary>
        /// SETTINGS received from the server.
        /// </summary>
        public Http3Settings ServerSettings
        {
            get
            {
                return _ServerSettings;
            }
        }

        /// <summary>
        /// Raw payload of the SETTINGS frame received from the server.
        /// </summary>
        public byte[] ServerSettingsPayload
        {
            get
            {
                return _ServerSettingsPayload;
            }
        }

        #endregion

        #region Private-Members

        private readonly QuicConnection _Connection;
        private readonly string _Authority;
        private readonly List<QuicStream> _ClientStreams = new List<QuicStream>();
        private QuicStream _ServerControlStream = null;
        private Http3Settings _ServerSettings = null;
        private byte[] _ServerSettingsPayload = null;

        #endregion

        #region Constructors-and-Factories

        private Http3RawTestClient(QuicConnection connection, int port)
        {
            _Connection = connection;
            _Authority = "localhost:" + port.ToString();
        }

        /// <summary>
        /// Determine whether HTTP/3 tests can run on this host.
        /// </summary>
        /// <returns>True when QUIC is available.</returns>
        public static bool IsAvailable()
        {
            return QuicListener.IsSupported && Http3RuntimeDetector.Detect().IsAvailable;
        }

        /// <summary>
        /// Connect and exchange control streams and SETTINGS.
        /// </summary>
        /// <param name="port">Server port.</param>
        /// <returns>Connected client.</returns>
        public static async Task<Http3RawTestClient> ConnectAsync(int port)
        {
            QuicClientConnectionOptions options = new QuicClientConnectionOptions();
            options.RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, port);
            options.MaxInboundBidirectionalStreams = 16;
            options.MaxInboundUnidirectionalStreams = 4;
            options.DefaultCloseErrorCode = 0x100;
            options.DefaultStreamErrorCode = 0x10C;

            SslClientAuthenticationOptions authenticationOptions = new SslClientAuthenticationOptions();
            authenticationOptions.TargetHost = "localhost";
            authenticationOptions.ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http3 };
            authenticationOptions.EnabledSslProtocols = SslProtocols.Tls13;
            authenticationOptions.RemoteCertificateValidationCallback = delegate { return true; };
            options.ClientAuthenticationOptions = authenticationOptions;

            QuicConnection connection = await QuicConnection.ConnectAsync(options, CancellationToken.None).ConfigureAwait(false);
            Http3RawTestClient client = new Http3RawTestClient(connection, port);
            try
            {
                await client.HandshakeAsync().ConfigureAwait(false);
                return client;
            }
            catch
            {
                await client.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Open a request stream.
        /// </summary>
        /// <returns>Request stream.</returns>
        public Task<QuicStream> OpenRequestStreamAsync()
        {
            return _Connection.OpenOutboundStreamAsync(QuicStreamType.Bidirectional, CancellationToken.None).AsTask();
        }

        /// <summary>
        /// Write a request HEADERS frame.
        /// </summary>
        /// <param name="stream">Request stream.</param>
        /// <param name="method">Method.</param>
        /// <param name="path">Path.</param>
        /// <param name="additionalHeaders">Extra regular headers, or null.</param>
        /// <param name="endStream">Complete writes after the frame.</param>
        /// <returns>Task.</returns>
        public async Task WriteHeadersAsync(QuicStream stream, string method, string path, List<Http3HeaderField> additionalHeaders, bool endStream)
        {
            List<Http3HeaderField> headers = new List<Http3HeaderField>();
            headers.Add(new Http3HeaderField { Name = ":method", Value = method });
            headers.Add(new Http3HeaderField { Name = ":scheme", Value = "https" });
            headers.Add(new Http3HeaderField { Name = ":authority", Value = _Authority });
            headers.Add(new Http3HeaderField { Name = ":path", Value = path });
            if (additionalHeaders != null) headers.AddRange(additionalHeaders);

            byte[] frame = Http3FrameSerializer.SerializeFrame(Http3MessageSerializer.CreateHeadersFrame(Http3HeaderCodec.Encode(headers)));
            await stream.WriteAsync(frame, endStream, CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// Write a DATA frame.
        /// </summary>
        /// <param name="stream">Request stream.</param>
        /// <param name="data">Payload.</param>
        /// <param name="endStream">Complete writes after the frame.</param>
        /// <returns>Task.</returns>
        public static async Task WriteDataAsync(QuicStream stream, byte[] data, bool endStream)
        {
            byte[] frame = Http3FrameSerializer.SerializeFrame(Http3MessageSerializer.CreateDataFrame(data ?? Array.Empty<byte>()));
            await stream.WriteAsync(frame, endStream, CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// Write raw bytes.
        /// </summary>
        /// <param name="stream">Request stream.</param>
        /// <param name="bytes">Bytes.</param>
        /// <param name="endStream">Complete writes after the bytes.</param>
        /// <returns>Task.</returns>
        public static async Task WriteRawAsync(QuicStream stream, byte[] bytes, bool endStream)
        {
            await stream.WriteAsync(bytes, endStream, CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a whole response from a request stream.
        /// </summary>
        /// <param name="stream">Request stream.</param>
        /// <param name="timeoutMs">Timeout.</param>
        /// <returns>Response message.</returns>
        public static async Task<Http3MessageBody> ReadResponseAsync(QuicStream stream, int timeoutMs)
        {
            using (CancellationTokenSource cts = new CancellationTokenSource(timeoutMs))
            {
                return await Http3MessageSerializer.ReadMessageAsync(stream, cts.Token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Count the DATA frames in the remainder of a response stream after its HEADERS frame.
        /// </summary>
        /// <param name="stream">Request stream.</param>
        /// <param name="timeoutMs">Timeout.</param>
        /// <returns>Response headers and DATA frame count.</returns>
        public static async Task<Http3RawResponse> ReadRawResponseAsync(QuicStream stream, int timeoutMs)
        {
            Http3RawResponse response = new Http3RawResponse();
            using (CancellationTokenSource cts = new CancellationTokenSource(timeoutMs))
            using (MemoryStream body = new MemoryStream())
            {
                while (true)
                {
                    Http3Frame frame;
                    try
                    {
                        frame = await Http3FrameSerializer.ReadFrameAsync(stream, cts.Token).ConfigureAwait(false);
                    }
                    catch (EndOfStreamException)
                    {
                        break;
                    }

                    if (frame == null) break;

                    if (frame.Header.Type == (long)Http3FrameType.Headers)
                    {
                        NameValueCollection target = response.HeadersReceived ? response.Trailers : response.Headers;
                        List<Http3HeaderField> fields = Http3HeaderCodec.Decode(frame.Payload);
                        for (int i = 0; i < fields.Count; i++) target.Add(fields[i].Name, fields[i].Value);
                        response.HeadersReceived = true;
                    }
                    else if (frame.Header.Type == (long)Http3FrameType.Data)
                    {
                        response.DataFrameCount++;
                        body.Write(frame.Payload, 0, frame.Payload.Length);
                    }
                }

                response.Body = body.ToArray();
            }

            return response;
        }

        /// <summary>
        /// Decode an encoded header section.
        /// </summary>
        /// <param name="block">Encoded header section.</param>
        /// <returns>Header collection.</returns>
        public static NameValueCollection DecodeHeaders(byte[] block)
        {
            NameValueCollection headers = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
            if (block == null) return headers;
            List<Http3HeaderField> fields = Http3HeaderCodec.Decode(block);
            for (int i = 0; i < fields.Count; i++) headers.Add(fields[i].Name, fields[i].Value);
            return headers;
        }

        /// <summary>
        /// Dispose.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            for (int i = 0; i < _ClientStreams.Count; i++)
            {
                try { await _ClientStreams[i].DisposeAsync().ConfigureAwait(false); }
                catch (Exception) { }
            }

            if (_ServerControlStream != null)
            {
                try { await _ServerControlStream.DisposeAsync().ConfigureAwait(false); }
                catch (Exception) { }
            }

            try { await _Connection.DisposeAsync().ConfigureAwait(false); }
            catch (Exception) { }
        }

        #endregion

        #region Private-Methods

        private async Task HandshakeAsync()
        {
            QuicStream control = await _Connection.OpenOutboundStreamAsync(QuicStreamType.Unidirectional, CancellationToken.None).ConfigureAwait(false);
            _ClientStreams.Add(control);
            await control.WriteAsync(Http3ControlStreamSerializer.Serialize(new Http3Settings()), false, CancellationToken.None).ConfigureAwait(false);

            QuicStream encoder = await _Connection.OpenOutboundStreamAsync(QuicStreamType.Unidirectional, CancellationToken.None).ConfigureAwait(false);
            _ClientStreams.Add(encoder);
            await encoder.WriteAsync(Http3VarInt.Encode((long)Http3StreamType.QpackEncoder), false, CancellationToken.None).ConfigureAwait(false);

            QuicStream decoder = await _Connection.OpenOutboundStreamAsync(QuicStreamType.Unidirectional, CancellationToken.None).ConfigureAwait(false);
            _ClientStreams.Add(decoder);
            await decoder.WriteAsync(Http3VarInt.Encode((long)Http3StreamType.QpackDecoder), false, CancellationToken.None).ConfigureAwait(false);

            using (CancellationTokenSource cts = new CancellationTokenSource(5000))
            {
                while (_ServerControlStream == null)
                {
                    QuicStream peerStream = await _Connection.AcceptInboundStreamAsync(cts.Token).ConfigureAwait(false);
                    long streamType = await Http3VarInt.ReadAsync(peerStream, cts.Token).ConfigureAwait(false);
                    if (streamType == (long)Http3StreamType.Control)
                    {
                        _ServerControlStream = peerStream;
                        Http3Frame settingsFrame = await Http3FrameSerializer.ReadFrameAsync(peerStream, cts.Token).ConfigureAwait(false);
                        if (settingsFrame.Header.Type != (long)Http3FrameType.Settings)
                        {
                            throw new IOException("Server control stream did not begin with SETTINGS.");
                        }

                        _ServerSettingsPayload = settingsFrame.Payload;
                        _ServerSettings = Http3SettingsSerializer.ReadSettingsFrame(settingsFrame);
                    }
                    else
                    {
                        _ClientStreams.Add(peerStream);
                    }
                }
            }
        }

        #endregion
    }
}
