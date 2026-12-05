#if NET8_0_OR_GREATER
namespace WatsonWebserver.Http3
{
    using System;
    using System.Collections.Specialized;
    using System.IO;
    using System.Net;
    using System.Text;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.Http3;

    /// <summary>
    /// HTTP/3 request.
    /// </summary>
    public class Http3Request : HttpRequestBase
    {
        /// <summary>
        /// The request body as a stream.
        /// </summary>
        [JsonIgnore]
        public override Stream Data
        {
            get
            {
                return _Data;
            }
            set
            {
                if (value == null) throw new ArgumentNullException(nameof(Data));
                _Data = value;
            }
        }

        /// <summary>
        /// The request body as a byte array. Reads and caches the full body from the stream on first access.
        /// </summary>
        [JsonIgnore]
        public override byte[] DataAsBytes
        {
            get
            {
                if (_DataAsBytes != null) return _DataAsBytes;
                if (_Data == Stream.Null)
                {
                    _DataAsBytes = Array.Empty<byte>();
                    return _DataAsBytes;
                }

                _DataAsBytes = ReadBodyBytes();
                return _DataAsBytes;
            }
        }

        /// <summary>
        /// The request body as a UTF-8 string. Reads and caches the full body from the stream on first access.
        /// </summary>
        [JsonIgnore]
        public override string DataAsString
        {
            get
            {
                byte[] bodyBytes = DataAsBytes;
                if (bodyBytes == null) return null;
                return Encoding.UTF8.GetString(bodyBytes);
            }
        }

        private Stream _Data = null;
        private byte[] _DataAsBytes = null;
        private HttpHeaderField[] _HeaderFields = Array.Empty<HttpHeaderField>();

        /// <summary>
        /// Instantiate.
        /// </summary>
        public Http3Request()
        {
        }

        internal Http3Request(
            WebserverSettings settings,
            SourceDetails source,
            DestinationDetails destination,
            HttpMethod method,
            string methodRaw,
            string scheme,
            string authority,
            string pathAndQuery,
            HttpHeaderField[] headers,
            NameValueCollection trailers,
            Stream bodyStream,
            long bodyLength,
            bool streamingBody = false)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (String.IsNullOrEmpty(methodRaw)) throw new ArgumentNullException(nameof(methodRaw));
            if (String.IsNullOrEmpty(scheme)) throw new ArgumentNullException(nameof(scheme));
            if (String.IsNullOrEmpty(pathAndQuery)) throw new ArgumentNullException(nameof(pathAndQuery));
            if (bodyStream == null) throw new ArgumentNullException(nameof(bodyStream));
            if (!bodyStream.CanRead) throw new IOException("Cannot read from supplied body stream.");
            if (bodyLength < 0) throw new ArgumentOutOfRangeException(nameof(bodyLength));

            Protocol = HttpProtocol.Http3;
            ProtocolVersion = "HTTP/3";
            Source = source;
            Destination = destination;
            Method = method;
            MethodRaw = methodRaw;
            Keepalive = true;
            ChunkedTransfer = false;
            _HeaderFields = headers ?? Array.Empty<HttpHeaderField>();
            SetHeadersFactory(() => HttpHeaderField.ToNameValueCollection(_HeaderFields));
            Trailers = trailers ?? new NameValueCollection(StringComparer.OrdinalIgnoreCase);
            ContentType = HttpHeaderField.GetValue(_HeaderFields, WebserverConstants.HeaderContentType);
            Useragent = HttpHeaderField.GetValue(_HeaderFields, "user-agent");

            string effectiveAuthority = !String.IsNullOrEmpty(authority)
                ? authority
                : (!String.IsNullOrEmpty(Destination.Hostname) ? Destination.Hostname : settings.Hostname);

            Url = new UrlDetails(pathAndQuery, scheme, effectiveAuthority);
            if (pathAndQuery.IndexOf("?", StringComparison.Ordinal) >= 0)
            {
                Query = new QueryDetails(pathAndQuery);
            }

            ContentLength = bodyLength;
            if (bodyStream.CanSeek)
            {
                bodyStream.Position = 0;
            }

            _Data = bodyStream;
            OwnsDataStream = true;

            // A streaming body is still arriving; Http3RequestBodyStream validates it against content-length.
            if (streamingBody) return;

            string contentLengthHeader = HttpHeaderField.GetValue(_HeaderFields, WebserverConstants.HeaderContentLength);
            if (!String.IsNullOrEmpty(contentLengthHeader))
            {
                if (!HttpFieldValidator.TryParseContentLength(contentLengthHeader, out long parsedContentLength))
                {
                    throw new Http3ProtocolException(Http3ErrorCode.MessageError, "HTTP/3 Content-Length must be a non-negative integer.");
                }

                if (parsedContentLength != bodyLength)
                {
                    throw new Http3ProtocolException(Http3ErrorCode.MessageError, "HTTP/3 Content-Length does not match the received request body length.");
                }

                ContentLength = parsedContentLength;
            }
        }

        /// <summary>
        /// Read the next piece of the request body.
        /// HTTP/3 has no chunked transfer coding; each chunk returned here is simply the next block of body bytes.
        /// The chunk that ends the body has <see cref="Chunk.IsFinal"/> set, and may be empty.
        /// When <c>Settings.Protocols.StreamRequestBodies</c> is enabled, chunks are returned as the client sends them.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Chunk.</returns>
        public override Task<Chunk> ReadChunk(CancellationToken token = default)
        {
            return RequestBodyReader.ReadChunkAsync(_Data, token);
        }

        /// <summary>
        /// Asynchronously read the entire request body.
        /// After calling this method, DataAsBytes and DataAsString return cached data with zero blocking.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The request body as a byte array.</returns>
        public override async Task<byte[]> ReadBodyAsync(CancellationToken token = default)
        {
            if (_DataAsBytes != null) return _DataAsBytes;
            if (_Data == null || _Data == Stream.Null || _Data.CanSeek)
            {
                return DataAsBytes;
            }

            _DataAsBytes = await RequestBodyReader.ReadToEndAsync(_Data, token).ConfigureAwait(false);
            return _DataAsBytes;
        }

        /// <summary>
        /// Check if a header exists in the request.
        /// </summary>
        /// <param name="key">Header name.</param>
        /// <returns>True if the header exists.</returns>
        public override bool HeaderExists(string key)
        {
            if (String.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
            return HttpHeaderField.Exists(_HeaderFields, key);
        }

        /// <summary>
        /// Check if a querystring parameter exists in the request URL.
        /// </summary>
        /// <param name="key">Querystring key.</param>
        /// <returns>True if the querystring parameter exists.</returns>
        public override bool QuerystringExists(string key)
        {
            if (String.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
            if (Query == null || Query.Elements == null) return false;
            return Query.Elements.AllKeys != null && Query.Elements.Get(key) != null;
        }

        /// <summary>
        /// Retrieve the value of a request header.
        /// </summary>
        /// <param name="key">Header name.</param>
        /// <returns>The header value, or null if not found.</returns>
        public override string RetrieveHeaderValue(string key)
        {
            if (String.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
            return HttpHeaderField.GetValue(_HeaderFields, key);
        }

        /// <summary>
        /// Retrieve the value of a querystring parameter, URL-decoded.
        /// </summary>
        /// <param name="key">Querystring key.</param>
        /// <returns>The URL-decoded value, or null if not found.</returns>
        public override string RetrieveQueryValue(string key)
        {
            if (String.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
            if (Query == null || Query.Elements == null) return null;

            string value = Query.Elements.Get(key);
            if (!String.IsNullOrEmpty(value))
            {
                value = WebUtility.UrlDecode(value);
            }

            return value;
        }

        private byte[] ReadBodyBytes()
        {
            if (_Data == null) return null;
            if (!_Data.CanRead) throw new InvalidOperationException("Request body stream is not readable.");

            long originalPosition = 0;
            if (_Data.CanSeek)
            {
                originalPosition = _Data.Position;
                _Data.Seek(0, SeekOrigin.Begin);
            }

            try
            {
                using (MemoryStream memoryStream = new MemoryStream())
                {
                    _Data.CopyTo(memoryStream);
                    return memoryStream.ToArray();
                }
            }
            finally
            {
                if (_Data.CanSeek)
                {
                    _Data.Seek(originalPosition, SeekOrigin.Begin);
                }
            }
        }
    }
}
#endif
