namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Text;
    using WatsonWebserver.Core.Http2;

    /// <summary>
    /// Frames received on one HTTP/2 stream by <see cref="Http2RawTestClient"/>.
    /// </summary>
    public class Http2RawStreamResult
    {
        /// <summary>
        /// Response header fields, including pseudo-headers.
        /// </summary>
        public NameValueCollection Headers { get; set; } = new NameValueCollection(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Response trailer fields.
        /// </summary>
        public NameValueCollection Trailers { get; set; } = new NameValueCollection(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Concatenated DATA payloads.
        /// </summary>
        public byte[] Body { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Number of DATA frames received.
        /// </summary>
        public int DataFrameCount { get; set; } = 0;

        /// <summary>
        /// True when the stream ended with END_STREAM.
        /// </summary>
        public bool EndStream { get; set; } = false;

        /// <summary>
        /// True when the initial HEADERS frame carried END_STREAM.
        /// </summary>
        public bool EndStreamOnHeaders { get; set; } = false;

        /// <summary>
        /// Error code of a RST_STREAM received for the stream, or null.
        /// </summary>
        public Http2ErrorCode? ResetCode { get; set; } = null;

        /// <summary>
        /// Error code of a GOAWAY received while reading, or null.
        /// </summary>
        public Http2ErrorCode? GoAwayCode { get; set; } = null;

        /// <summary>
        /// Body decoded as UTF-8.
        /// </summary>
        public string BodyString
        {
            get
            {
                return Encoding.UTF8.GetString(Body ?? Array.Empty<byte>());
            }
        }

        /// <summary>
        /// Every frame received for the stream, in order.
        /// </summary>
        public List<Http2RawFrame> Frames { get; set; } = new List<Http2RawFrame>();
    }
}
