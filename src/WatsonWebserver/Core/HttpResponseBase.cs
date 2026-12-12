namespace WatsonWebserver.Core
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Timestamps;

    /// <summary>
    /// HTTP response.
    /// </summary>
    public abstract class HttpResponseBase : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The HTTP protocol in use for the current response.
        /// </summary>
        [JsonPropertyOrder(-6)]
        public HttpProtocol Protocol { get; set; } = HttpProtocol.Http1;

        /// <summary>
        /// UTC timestamp from when the response object was created.
        /// </summary>
        [JsonPropertyOrder(-5)]
        public Timestamp Timestamp { get; set; } = new Timestamp();

        /// <summary>
        /// The protocol and version.
        /// </summary>
        [JsonPropertyOrder(-4)]
        public string ProtocolVersion { get; set; } = "HTTP/1.1";

        /// <summary>
        /// The HTTP status code to return to the requestor (client).
        /// </summary>
        [JsonPropertyOrder(-3)]
        public int StatusCode { get; set; } = 200;

        /// <summary>
        /// The HTTP status description to return to the requestor (client).
        /// </summary>
        [JsonPropertyOrder(-2)]
        public string StatusDescription
        {
            get
            {
                return GetStatusDescription(StatusCode);
            }
        }

        /// <summary>
        /// User-supplied headers to include in the response.
        /// </summary>
        [JsonPropertyOrder(-1)]
        public NameValueCollection Headers
        {
            get
            {
                return _Headers;
            }
            set
            {
                if (value == null) _Headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
                else _Headers = value;
            }
        }

        /// <summary>
        /// Response trailers to include when the protocol permits them.
        /// </summary>
        public NameValueCollection Trailers
        {
            get
            {
                return _Trailers;
            }
            set
            {
                if (value == null) _Trailers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
                else _Trailers = value;
            }
        }

        /// <summary>
        /// User-supplied content-type to include in the response.
        /// </summary>
        public string ContentType { get; set; } = String.Empty;

        /// <summary>
        /// The length of the supplied response data.
        /// </summary>
        public long ContentLength = 0;

        /// <summary>
        /// Indicates whether or not chunked transfer encoding should be indicated in the response.
        /// This property is specific to HTTP/1.1.  HTTP/2 and HTTP/3 use their own framing mechanisms.
        /// </summary>
        public bool ChunkedTransfer { get; set; } = false;

        /// <summary>
        /// Indicates whether or not server-sent events should be indicated in the response. 
        /// </summary>
        public bool ServerSentEvents { get; set; } = false;

        /// <summary>
        /// Retrieve the response body sent using a Send() or SendAsync() method.
        /// </summary>
        [JsonIgnore]
        public abstract string DataAsString { get; }

        /// <summary>
        /// Retrieve the response body sent using a Send() or SendAsync() method.
        /// </summary>
        [JsonIgnore]
        public abstract byte[] DataAsBytes { get; }

        /// <summary>
        /// Response data stream sent to the requestor.
        /// </summary>
        [JsonIgnore]
        public abstract MemoryStream Data { get; }

        /// <summary>
        /// Indicates whether the response has started.
        /// </summary>
        public bool ResponseStarted { get; private set; } = false;

        /// <summary>
        /// Indicates whether the response has completed.
        /// </summary>
        public bool ResponseCompleted { get; private set; } = false;

        /// <summary>
        /// bool indicating if the response has been sent.
        /// </summary>
        public bool ResponseSent
        {
            get
            {
                return _ResponseSent;
            }
            set
            {
                _ResponseSent = value;
                if (value)
                {
                    if (!ResponseStarted) MarkResponseStarted();
                    if (!ResponseCompleted) MarkResponseCompleted();
                }
            }
        }

        #endregion

        #region Private-Members

        private NameValueCollection _Headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
        private NameValueCollection _Trailers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
        private DateTime _TimingStartUtc = DateTime.MinValue;
        private long _TimingStartTicks = 0;
        private bool _TimingStarted = false;
        private bool _Disposed = false;
        private bool _ResponseSent = false;
        private bool _TransportFailure = false;
        private Exception _FailureException = null;

        #endregion

        #region Constructors-and-Factories

        #endregion

        #region Public-Methods

        /// <summary>
        /// Dispose of resources.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Dispose of resources.
        /// </summary>
        /// <param name="disposing">Disposing.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (!_Disposed)
            {
                _Disposed = true;
            }
        }

        /// <summary>
        /// Reset the response so it can be safely reused by an object pool.
        /// </summary>
        protected internal virtual void ResetForReuse()
        {
            Protocol = HttpProtocol.Http1;
            Timestamp = new Timestamp();
            ProtocolVersion = "HTTP/1.1";
            StatusCode = 200;
            _Headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            _Trailers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            ContentType = String.Empty;
            ContentLength = 0;
            ChunkedTransfer = false;
            ServerSentEvents = false;
            ResponseStarted = false;
            ResponseCompleted = false;
            _ResponseSent = false;
            _TransportFailure = false;
            _FailureException = null;
            _TimingStartUtc = DateTime.MinValue;
            _TimingStartTicks = 0;
            _TimingStarted = false;
            _Disposed = false;
        }

        /// <summary>
        /// Send headers and no data to the requestor and terminate the connection.
        /// </summary>
        /// <param name="token">Cancellation token useful for canceling the request.</param>
        /// <returns>True if successful.</returns>
        public abstract Task<bool> Send(CancellationToken token = default);

        /// <summary>
        /// Send headers with a specified content length and no data to the requestor and terminate the connection.  Useful for HEAD requests where the content length must be set.
        /// </summary>
        /// <param name="token">Cancellation token useful for canceling the request.</param>
        /// <param name="contentLength">Content length.</param>
        /// <returns>True if successful.</returns>
        public abstract Task<bool> Send(long contentLength, CancellationToken token = default);

        /// <summary>
        /// Send headers and data to the requestor and terminate the connection.
        /// </summary>
        /// <param name="data">Data.</param>
        /// <param name="token">Cancellation token useful for canceling the request.</param>
        /// <returns>True if successful.</returns>
        public abstract Task<bool> Send(string data, CancellationToken token = default);

        /// <summary>
        /// Send headers and data to the requestor and terminate the connection.
        /// </summary>
        /// <param name="data">Data.</param>
        /// <param name="token">Cancellation token useful for canceling the request.</param>
        /// <returns>True if successful.</returns>
        public abstract Task<bool> Send(byte[] data, CancellationToken token = default);

        /// <summary>
        /// Send headers and data to the requestor and terminate.
        /// Watson takes ownership of the stream and disposes it however the send ends: on success, when there is no content
        /// to send, when sending or reading fails, and when the client disconnects.  The exception is the request body
        /// stream (<see cref="HttpRequestBase.Data"/>), which remains owned by the connection.
        /// </summary>
        /// <param name="contentLength">Number of bytes to send.</param>
        /// <param name="stream">Stream containing the data.  Disposed by this method.</param>
        /// <param name="token">Cancellation token useful for canceling the request.</param>
        /// <returns>True if successful.</returns>
        public abstract Task<bool> Send(long contentLength, Stream stream, CancellationToken token = default);
        
        /// <summary>
        /// Send headers (if not already sent) and a chunk of data using chunked transfer-encoding.
        /// The connection will be kept in-tact unless isFinal is set to true.
        /// This method is specific to HTTP/1.1 chunked transfer encoding.
        /// </summary>
        /// <param name="chunk">Chunk of data.</param>
        /// <param name="isFinal">bool indicating if this is the final chunk.</param>
        /// <param name="token">Cancellation token useful for canceling the request.</param>
        /// <returns>True if successful.</returns>
        public abstract Task<bool> SendChunk(byte[] chunk, bool isFinal, CancellationToken token = default);

        /// <summary>
        /// Send headers (if not already sent) and a server-sent event.
        /// Watson will handle prepending 'data: ' to your event data.
        /// The connection will be kept in-tact unless isFinal is set to true.
        /// </summary>
        /// <param name="sse">Server sent event.</param>
        /// <param name="isFinal">bool indicating if this is the final chunk.</param>
        /// <param name="token">Cancellation token useful for canceling the request.</param>
        /// <returns>True if successful.</returns>
        public abstract Task<bool> SendEvent(ServerSentEvent sse, bool isFinal, CancellationToken token = default);

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Mark the response as started.
        /// </summary>
        protected void MarkResponseStarted()
        {
            if (!_TimingStarted)
            {
                _TimingStartUtc = DateTime.UtcNow;
                _TimingStartTicks = Stopwatch.GetTimestamp();
                _TimingStarted = true;
                Timestamp.Start = _TimingStartUtc;
            }

            ResponseStarted = true;
        }

        /// <summary>
        /// Mark the response as completed.
        /// </summary>
        protected void MarkResponseCompleted()
        {
            if (!_TimingStarted) MarkResponseStarted();

            ResponseStarted = true;
            ResponseCompleted = true;
            Timestamp.End = _TimingStartUtc.AddMilliseconds(GetElapsedMilliseconds(_TimingStartTicks, Stopwatch.GetTimestamp()));
        }

        /// <summary>
        /// Remove response fields that HTTP does not permit and throw when any were found.
        /// A field is removed when its name is not a valid token or its value contains CR, LF, or NUL,
        /// which would otherwise let it split or terminate the header section.
        /// The offending fields are removed before the exception is thrown, so a fallback error response can still be sent.
        /// </summary>
        /// <param name="includeTrailers">True to validate trailers as well as headers.</param>
        /// <exception cref="InvalidOperationException">One or more fields were invalid and have been removed.</exception>
        protected internal void EnsureValidFields(bool includeTrailers)
        {
            string invalidField = null;

            if (!HttpFieldValidator.IsValidValue(ContentType))
            {
                invalidField = WebserverConstants.HeaderContentType;
                ContentType = String.Empty;
            }

            string invalidHeader = RemoveInvalidFields(_Headers);
            if (invalidHeader != null) invalidField = invalidHeader;

            if (includeTrailers)
            {
                string invalidTrailer = RemoveInvalidFields(_Trailers);
                if (invalidTrailer != null) invalidField = invalidTrailer;
            }

            if (invalidField != null)
            {
                throw new InvalidOperationException(
                    "Response field '" + invalidField + "' was removed because its name is not a valid HTTP token "
                    + "or its value contains CR, LF, or NUL.");
            }
        }

        /// <summary>
        /// Record a transport-level response failure.
        /// </summary>
        /// <param name="exception">Failure exception.</param>
        protected void MarkTransportFailure(Exception exception)
        {
            _TransportFailure = true;
            _FailureException = exception;
        }

        /// <summary>
        /// Indicates whether a transport-level response failure occurred.
        /// </summary>
        internal bool TransportFailure
        {
            get
            {
                return _TransportFailure;
            }
        }

        /// <summary>
        /// The most recent transport-level response failure, if any.
        /// </summary>
        internal Exception FailureException
        {
            get
            {
                return _FailureException;
            }
        }

        #endregion

        #region Private-Methods

        private static string RemoveInvalidFields(NameValueCollection fields)
        {
            if (fields == null || fields.Count < 1) return null;

            System.Collections.Generic.List<string> invalidKeys = null;

            for (int i = 0; i < fields.Count; i++)
            {
                string key = fields.GetKey(i);
                bool valid = HttpFieldValidator.IsValidName(key);

                if (valid)
                {
                    string[] values = fields.GetValues(i);
                    if (values != null)
                    {
                        for (int j = 0; j < values.Length; j++)
                        {
                            if (!HttpFieldValidator.IsValidValue(values[j]))
                            {
                                valid = false;
                                break;
                            }
                        }
                    }
                }

                if (!valid)
                {
                    if (invalidKeys == null) invalidKeys = new System.Collections.Generic.List<string>();
                    invalidKeys.Add(key);
                }
            }

            if (invalidKeys == null) return null;

            for (int i = 0; i < invalidKeys.Count; i++)
            {
                fields.Remove(invalidKeys[i]);
            }

            return invalidKeys[0] ?? String.Empty;
        }

        private static double GetElapsedMilliseconds(long startTicks, long endTicks)
        {
            return (endTicks - startTicks) * 1000d / Stopwatch.Frequency;
        }

        private string GetStatusDescription(int statusCode)
        {
            //
            // Helpful links:
            // https://developer.mozilla.org/en-US/docs/Web/HTTP/Status
            // https://en.wikipedia.org/wiki/List_of_HTTP_status_codes
            // 

            switch (statusCode)
            {
                case 100:
                    return "Continue";
                case 101:
                    return "Switching Protocols";
                case 102:
                    return "Processing";
                case 103:
                    return "Early Hints";

                case 200:
                    return "OK";
                case 201:
                    return "Created";
                case 202:
                    return "Accepted";
                case 203:
                    return "Non-Authoritative Information";
                case 204:
                    return "No Content";
                case 205:
                    return "Reset Content";
                case 206:
                    return "Partial Content";
                case 207:
                    return "Multi-Status";
                case 208:
                    return "Already Reported";
                case 226:
                    return "IM Used";

                case 300:
                    return "Multiple Choices";
                case 301:
                    return "Moved Permanently";
                case 302:
                    return "Moved Temporarily";
                case 303:
                    return "See Other";
                case 304:
                    return "Not Modified";
                case 305:
                    return "Use Proxy";
                case 306:
                    return "Switch Proxy";
                case 307:
                    return "Temporary Redirect";
                case 308:
                    return "Permanent Redirect";

                case 400:
                    return "Bad Request";
                case 401:
                    return "Unauthorized";
                case 402:
                    return "Payment Required";
                case 403:
                    return "Forbidden";
                case 404:
                    return "Not Found";
                case 405:
                    return "Method Not Allowed";
                case 406:
                    return "Not Acceptable";
                case 407:
                    return "Proxy Authentication Required";
                case 408:
                    return "Request Timeout";
                case 409:
                    return "Conflict";
                case 410:
                    return "Gone";
                case 411:
                    return "Length Required";
                case 412:
                    return "Precondition Failed";
                case 413:
                    return "Payload too Large";
                case 414:
                    return "URI Too Long";
                case 415:
                    return "Unsupported Media Type";
                case 416:
                    return "Range Not Satisfiable";
                case 417:
                    return "Expectation Failed";
                case 418:
                    return "I'm a teapot";
                case 421:
                    return "Misdirected Request";
                case 422:
                    return "Unprocessable Content";
                case 423:
                    return "Locked";
                case 424:
                    return "Failed Dependency";
                case 425:
                    return "Too Early";
                case 426:
                    return "Upgrade Required";
                case 428:
                    return "Precondition Required";
                case 429:
                    return "Too Many Requests";
                case 431:
                    return "Request Header Fields Too Large";
                case 451:
                    return "Unavailable For Legal Reasons";

                case 500:
                    return "Internal Server Error";
                case 501:
                    return "Not Implemented";
                case 502:
                    return "Bad Gateway";
                case 503:
                    return "Service Unavailable";
                case 504:
                    return "Gateway Timeout";
                case 505:
                    return "HTTP Version Not Supported";
                case 506:
                    return "Variant Also Negotiates";
                case 507:
                    return "Insufficient Storage";
                case 508:
                    return "Loop Detected";
                case 510:
                    return "Not Extended";
                case 511:
                    return "Network Authentication Required";
            }

            return "Unknown";
        }

        #endregion
    }
}
