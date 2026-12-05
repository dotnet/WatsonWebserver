#if NET8_0_OR_GREATER
namespace WatsonWebserver.Http3
{
    using System;
    using System.Collections.Specialized;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.Http3;

    /// <summary>
    /// Forward-only HTTP/3 request body read directly from the request stream as the handler consumes it.
    /// Unread data stays in the QUIC receive buffer, so QUIC flow control slows the client when the handler reads slowly.
    /// </summary>
    internal sealed class Http3RequestBodyStream : Stream, IStreamingRequestBody
    {
        #region Public-Members

        /// <summary>
        /// Stream can be read.
        /// </summary>
        public override bool CanRead
        {
            get
            {
                return !_Disposed;
            }
        }

        /// <summary>
        /// Stream cannot seek.
        /// </summary>
        public override bool CanSeek
        {
            get
            {
                return false;
            }
        }

        /// <summary>
        /// Stream cannot be written.
        /// </summary>
        public override bool CanWrite
        {
            get
            {
                return false;
            }
        }

        /// <summary>
        /// Not supported.
        /// </summary>
        public override long Length
        {
            get
            {
                throw new NotSupportedException("The length of a streaming HTTP/3 request body is not known in advance.");
            }
        }

        /// <summary>
        /// Not supported.
        /// </summary>
        public override long Position
        {
            get
            {
                throw new NotSupportedException("A streaming HTTP/3 request body cannot seek.");
            }
            set
            {
                throw new NotSupportedException("A streaming HTTP/3 request body cannot seek.");
            }
        }

        /// <summary>
        /// True once the request stream has ended and every body byte has been read.
        /// </summary>
        public bool IsDrained
        {
            get
            {
                return _Ended;
            }
        }

        /// <summary>
        /// True once the body has been read to its end or has failed.
        /// </summary>
        internal bool ReceiveCompleted
        {
            get
            {
                return _Ended || _Fault != null;
            }
        }

        #endregion

        #region Private-Members

        private readonly Http3RequestStreamReader _Reader;
        private readonly long? _ExpectedContentLength;
        private readonly long _MaxBodySize;
        private readonly NameValueCollection _Trailers;
        private readonly Func<byte[], NameValueCollection> _ParseTrailers;
        private readonly Func<Http3ProtocolException, Task> _OnProtocolError;
        private Exception _Fault = null;
        private bool _Ended = false;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="reader">Request stream reader positioned after the initial HEADERS frame.</param>
        /// <param name="expectedContentLength">Declared content-length, if any.</param>
        /// <param name="maxBodySize">Largest body accepted; zero or less for no limit.</param>
        /// <param name="trailers">Collection that receives the request trailers once the body ends.</param>
        /// <param name="parseTrailers">Decodes and validates an encoded trailer section.</param>
        /// <param name="onProtocolError">Invoked when the request stream violates the protocol, before the read fails.</param>
        internal Http3RequestBodyStream(
            Http3RequestStreamReader reader,
            long? expectedContentLength,
            long maxBodySize,
            NameValueCollection trailers,
            Func<byte[], NameValueCollection> parseTrailers,
            Func<Http3ProtocolException, Task> onProtocolError)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            if (trailers == null) throw new ArgumentNullException(nameof(trailers));
            if (parseTrailers == null) throw new ArgumentNullException(nameof(parseTrailers));
            if (onProtocolError == null) throw new ArgumentNullException(nameof(onProtocolError));

            _Reader = reader;
            _ExpectedContentLength = expectedContentLength;
            _MaxBodySize = maxBodySize;
            _Trailers = trailers;
            _ParseTrailers = parseTrailers;
            _OnProtocolError = onProtocolError;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read body bytes, waiting until data arrives or the body ends.
        /// </summary>
        /// <param name="buffer">Destination buffer.</param>
        /// <param name="offset">Destination offset.</param>
        /// <param name="count">Maximum bytes to read.</param>
        /// <returns>Bytes read, or 0 at the end of the body.</returns>
        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBuffer(buffer, offset, count);
            return ReadCoreAsync(new Memory<byte>(buffer, offset, count), CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Read body bytes asynchronously, waiting until data arrives or the body ends.
        /// </summary>
        /// <param name="buffer">Destination buffer.</param>
        /// <param name="offset">Destination offset.</param>
        /// <param name="count">Maximum bytes to read.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Bytes read, or 0 at the end of the body.</returns>
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBuffer(buffer, offset, count);
            return ReadCoreAsync(new Memory<byte>(buffer, offset, count), cancellationToken);
        }

        /// <summary>
        /// Read body bytes asynchronously, waiting until data arrives or the body ends.
        /// </summary>
        /// <param name="buffer">Destination buffer.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Bytes read, or 0 at the end of the body.</returns>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return new ValueTask<int>(ReadCoreAsync(buffer, cancellationToken));
        }

        /// <summary>
        /// No-op.
        /// </summary>
        public override void Flush()
        {
        }

        /// <summary>
        /// Not supported.
        /// </summary>
        /// <param name="offset">Offset.</param>
        /// <param name="origin">Origin.</param>
        /// <returns>Never returns.</returns>
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException("A streaming HTTP/3 request body cannot seek.");
        }

        /// <summary>
        /// Not supported.
        /// </summary>
        /// <param name="value">Length.</param>
        public override void SetLength(long value)
        {
            throw new NotSupportedException("A streaming HTTP/3 request body cannot be resized.");
        }

        /// <summary>
        /// Not supported.
        /// </summary>
        /// <param name="buffer">Buffer.</param>
        /// <param name="offset">Offset.</param>
        /// <param name="count">Count.</param>
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException("A request body cannot be written.");
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Dispose.  The request stream itself is owned by the connection session.
        /// </summary>
        /// <param name="disposing">Disposing.</param>
        protected override void Dispose(bool disposing)
        {
            _Disposed = true;
            base.Dispose(disposing);
        }

        #endregion

        #region Private-Methods

        private async Task<int> ReadCoreAsync(Memory<byte> destination, CancellationToken token)
        {
            if (_Disposed) throw new ObjectDisposedException(nameof(Http3RequestBodyStream));
            if (_Fault != null) throw new IOException("The HTTP/3 request body could not be read: " + _Fault.Message, _Fault);
            if (_Ended || destination.Length < 1) return 0;

            try
            {
                int bytesRead = await _Reader.ReadBodyAsync(destination, token).ConfigureAwait(false);

                if (bytesRead > 0)
                {
                    if (_ExpectedContentLength.HasValue && _Reader.BodyBytesRead > _ExpectedContentLength.Value)
                    {
                        // RFC 9114 section 4.1.2: a body longer than content-length is malformed.
                        throw new Http3ProtocolException(Http3ErrorCode.MessageError, "The HTTP/3 request body exceeds the declared content-length.");
                    }

                    if (_MaxBodySize > 0 && _Reader.BodyBytesRead > _MaxBodySize)
                    {
                        throw new Http3ProtocolException(Http3ErrorCode.RequestCancelled, "Request body size " + _Reader.BodyBytesRead + " exceeds maximum allowed size " + _MaxBodySize + ".");
                    }

                    return bytesRead;
                }

                if (_ExpectedContentLength.HasValue && _Reader.BodyBytesRead != _ExpectedContentLength.Value)
                {
                    // RFC 9114 section 4.1.2: a body shorter than content-length is malformed.
                    throw new Http3ProtocolException(Http3ErrorCode.MessageError, "The HTTP/3 request body is shorter than the declared content-length.");
                }

                if (_Reader.TrailerBlock != null)
                {
                    NameValueCollection parsed = _ParseTrailers(_Reader.TrailerBlock);
                    for (int i = 0; i < parsed.Count; i++)
                    {
                        string key = parsed.GetKey(i);
                        string[] values = parsed.GetValues(i);
                        if (key == null || values == null) continue;
                        for (int j = 0; j < values.Length; j++) _Trailers.Add(key, values[j]);
                    }
                }

                _Ended = true;
                return 0;
            }
            catch (Http3ProtocolException e)
            {
                _Fault = e;
                await _OnProtocolError(e).ConfigureAwait(false);
                throw new IOException("The HTTP/3 request body could not be read: " + e.Message, e);
            }
        }

        private static void ValidateBuffer(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            if (offset + count > buffer.Length) throw new ArgumentOutOfRangeException(nameof(count));
        }

        #endregion
    }
}
#endif
