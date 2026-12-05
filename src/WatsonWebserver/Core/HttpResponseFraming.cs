namespace WatsonWebserver.Core
{
    using System;

    /// <summary>
    /// Response framing rules shared by HTTP/1.1, HTTP/2, and HTTP/3.
    /// See RFC 9110 sections 6.4.1 and 8.6, RFC 9112 section 6, RFC 9113 section 8.1.1, and RFC 9114 section 4.1.2.
    /// </summary>
    internal static class HttpResponseFraming
    {
        /// <summary>
        /// Determine whether a status code forbids response content (1xx, 204, and 304).
        /// </summary>
        /// <param name="statusCode">Response status code.</param>
        /// <returns>True when the response never carries content.</returns>
        internal static bool StatusForbidsContent(int statusCode)
        {
            return statusCode < 200 || statusCode == 204 || statusCode == 304;
        }

        /// <summary>
        /// Determine whether a response to the given request method and status carries content.
        /// Responses to HEAD and responses with status 1xx, 204, or 304 never carry content.
        /// </summary>
        /// <param name="method">Request method.</param>
        /// <param name="statusCode">Response status code.</param>
        /// <returns>True when response content may be sent.</returns>
        internal static bool AllowsContent(HttpMethod method, int statusCode)
        {
            if (method == HttpMethod.HEAD) return false;
            return !StatusForbidsContent(statusCode);
        }

        /// <summary>
        /// Determine whether Watson sends its own Content-Length field.
        /// Chunked and server-sent-event responses have no known length.  1xx and 204 responses must not carry
        /// Content-Length.  A 304 response may carry it only when it equals the length of the corresponding 200
        /// response, so Watson sends it only when the application supplied a positive length.
        /// </summary>
        /// <param name="statusCode">Response status code.</param>
        /// <param name="chunked">True for chunked (streamed) responses.</param>
        /// <param name="serverSentEvents">True for server-sent-event responses.</param>
        /// <param name="contentLength">Content length known to Watson.</param>
        /// <returns>True when Content-Length should be sent.</returns>
        internal static bool ShouldSendContentLength(int statusCode, bool chunked, bool serverSentEvents, long contentLength)
        {
            if (chunked || serverSentEvents) return false;
            if (contentLength < 0) return false;
            if (statusCode < 200 || statusCode == 204) return false;
            if (statusCode == 304) return contentLength > 0;
            return true;
        }

        /// <summary>
        /// Determine whether a Content-Length field supplied by the application may be forwarded.
        /// It is dropped for chunked and server-sent-event responses, whose length Watson cannot verify,
        /// and for 1xx and 204 responses, which must not carry it.
        /// </summary>
        /// <param name="statusCode">Response status code.</param>
        /// <param name="chunked">True for chunked (streamed) responses.</param>
        /// <param name="serverSentEvents">True for server-sent-event responses.</param>
        /// <returns>True when an application-supplied Content-Length may be sent.</returns>
        internal static bool AllowsApplicationContentLength(int statusCode, bool chunked, bool serverSentEvents)
        {
            if (chunked || serverSentEvents) return false;
            if (statusCode < 200 || statusCode == 204) return false;
            return true;
        }

        /// <summary>
        /// Determine whether an HTTP/1.1 response may carry Transfer-Encoding.
        /// 1xx and 204 responses must not, and Watson also omits it from 304 responses.
        /// </summary>
        /// <param name="statusCode">Response status code.</param>
        /// <returns>True when Transfer-Encoding may be sent.</returns>
        internal static bool AllowsTransferEncoding(int statusCode)
        {
            return !StatusForbidsContent(statusCode);
        }

        /// <summary>
        /// Determine whether a header name is the Content-Length field.
        /// </summary>
        /// <param name="name">Header name.</param>
        /// <returns>True for Content-Length, case-insensitive.</returns>
        internal static bool IsContentLength(string name)
        {
            return String.Equals(name, WebserverConstants.HeaderContentLength, StringComparison.OrdinalIgnoreCase);
        }
    }
}
