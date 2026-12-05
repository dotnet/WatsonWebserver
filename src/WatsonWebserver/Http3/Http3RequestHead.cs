#if NET8_0_OR_GREATER
namespace WatsonWebserver.Http3
{
    using System;
    using WatsonWebserver.Core;

    /// <summary>
    /// Validated pseudo-headers and regular headers of an HTTP/3 request.
    /// </summary>
    internal sealed class Http3RequestHead
    {
        /// <summary>
        /// Raw request method.
        /// </summary>
        public string MethodRaw { get; set; } = null;

        /// <summary>
        /// Request path and optional query.
        /// </summary>
        public string Path { get; set; } = null;

        /// <summary>
        /// Request scheme.
        /// </summary>
        public string Scheme { get; set; } = null;

        /// <summary>
        /// Request authority, if supplied.
        /// </summary>
        public string Authority { get; set; } = null;

        /// <summary>
        /// Regular request headers.
        /// </summary>
        public HttpHeaderField[] Headers { get; set; } = Array.Empty<HttpHeaderField>();

        /// <summary>
        /// Declared content-length, if supplied.
        /// </summary>
        public long? ExpectedContentLength { get; set; } = null;
    }
}
#endif
