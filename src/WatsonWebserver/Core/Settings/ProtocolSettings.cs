namespace WatsonWebserver.Core.Settings
{
    using System;
    using WatsonWebserver.Core.Http2;
    using WatsonWebserver.Core.Http3;

    /// <summary>
    /// Protocol enablement and limits.
    /// </summary>
    public class ProtocolSettings
    {
        /// <summary>
        /// Enable HTTP/1.1 support.
        /// </summary>
        public bool EnableHttp1 { get; set; } = true;

        /// <summary>
        /// Enable HTTP/2 support.
        /// </summary>
        public bool EnableHttp2 { get; set; } = false;

        /// <summary>
        /// Enable HTTP/3 support.
        /// </summary>
        public bool EnableHttp3 { get; set; } = false;

        /// <summary>
        /// Enable cleartext HTTP/2 prior-knowledge mode.
        /// </summary>
        public bool EnableHttp2Cleartext { get; set; } = false;

        /// <summary>
        /// Dispatch HTTP/2 and HTTP/3 requests to their handlers as soon as the request header section arrives,
        /// instead of after the client has sent the entire request body.  Default is false.
        /// When enabled, <c>Request.Data</c> is a forward-only stream that yields body bytes as they arrive, and
        /// <c>Request.ReadChunk</c> returns them in pieces, so a handler can respond while the client is still sending
        /// (for example gRPC client and bidirectional streaming) and can process uploads without buffering them.
        /// HTTP/2 stream flow-control credit is returned to the client only as the handler reads the body, and HTTP/3
        /// relies on QUIC flow control in the same way, so a slow handler slows the client instead of using memory.
        /// <c>Request.ContentLength</c> is the declared content-length, or 0 when none was sent.  Request trailers are
        /// available in <c>Request.Trailers</c> after the body has been read to its end.  If a handler completes its
        /// response before reading the whole body, Watson asks the client to stop sending (RST_STREAM with NO_ERROR
        /// for HTTP/2, STOP_SENDING with H3_NO_ERROR for HTTP/3).  HTTP/1.1 requests are not affected.
        /// </summary>
        public bool StreamRequestBodies { get; set; } = false;

        /// <summary>
        /// Maximum concurrent streams per connection.
        /// </summary>
        public int MaxConcurrentStreams
        {
            get
            {
                return (int)_Http2.MaxConcurrentStreams;
            }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(MaxConcurrentStreams));
                _Http2.MaxConcurrentStreams = (uint)value;
            }
        }

        /// <summary>
        /// HTTP/2 protocol settings advertised to peers.
        /// </summary>
        public Http2Settings Http2
        {
            get
            {
                return _Http2;
            }
            set
            {
                if (value == null) throw new ArgumentNullException(nameof(Http2));
                _Http2 = value;
            }
        }

        /// <summary>
        /// HTTP/3 protocol settings advertised to peers.
        /// </summary>
        public Http3Settings Http3
        {
            get
            {
                return _Http3;
            }
            set
            {
                if (value == null) throw new ArgumentNullException(nameof(Http3));
                _Http3 = value;
            }
        }

        /// <summary>
        /// Idle connection timeout in milliseconds.
        /// </summary>
        public int IdleTimeoutMs
        {
            get
            {
                return _IdleTimeoutMs;
            }
            set
            {
                if (value < 1000) throw new ArgumentOutOfRangeException(nameof(IdleTimeoutMs));
                _IdleTimeoutMs = value;
            }
        }

        private int _IdleTimeoutMs = 120000;
        private Http2Settings _Http2 = new Http2Settings();
        private Http3Settings _Http3 = new Http3Settings();
    }
}
