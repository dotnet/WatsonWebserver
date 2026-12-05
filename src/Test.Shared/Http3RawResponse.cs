namespace Test.Shared
{
    using System;
    using System.Collections.Specialized;
    using System.Text;

    /// <summary>
    /// Frames received on one HTTP/3 request stream by <see cref="Http3RawTestClient"/>.
    /// </summary>
    public class Http3RawResponse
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
        /// True once the response HEADERS frame was received.
        /// </summary>
        public bool HeadersReceived { get; set; } = false;

        /// <summary>
        /// Number of DATA frames received.
        /// </summary>
        public int DataFrameCount { get; set; } = 0;

        /// <summary>
        /// Concatenated DATA payloads.
        /// </summary>
        public byte[] Body { get; set; } = Array.Empty<byte>();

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
    }
}
