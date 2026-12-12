namespace WatsonWebserver.Core
{
    using System;
    using System.IO;

    /// <summary>
    /// Ownership of the stream an application passes to Response.Send(long, Stream), shared by HTTP/1.1, HTTP/2, and HTTP/3.
    /// </summary>
    internal static class ResponseSourceStream
    {
        /// <summary>
        /// Dispose the stream once the send has ended, whether or not it succeeded.  The request body stream is left
        /// open: it belongs to the connection, which may be reused for another request.
        /// </summary>
        /// <param name="stream">Stream supplied by the application, or null.</param>
        /// <param name="request">Request being answered.</param>
        internal static void Release(Stream stream, HttpRequestBase request)
        {
            if (stream == null) return;
            if (request != null && ReferenceEquals(stream, request.Data)) return;

            try
            {
                stream.Dispose();
            }
            catch (Exception)
            {
                // The response has already been sent or has already failed; neither outcome should change here.
            }
        }
    }
}
