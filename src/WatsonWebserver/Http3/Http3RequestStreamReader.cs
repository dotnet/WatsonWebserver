#if NET8_0_OR_GREATER
namespace WatsonWebserver.Http3
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver.Core.Http3;

    /// <summary>
    /// Incremental reader for the frames of an HTTP/3 request stream (RFC 9114 section 4.1).
    /// DATA payloads are read on demand rather than buffered whole, header sections are bounded,
    /// and a stream that ends inside a frame is rejected rather than treated as complete.
    /// </summary>
    internal sealed class Http3RequestStreamReader
    {
        #region Internal-Members

        /// <summary>
        /// Body bytes read so far.
        /// </summary>
        internal long BodyBytesRead
        {
            get
            {
                return _BodyBytesRead;
            }
        }

        /// <summary>
        /// Encoded trailer section, or null when the request has no trailers.
        /// </summary>
        internal byte[] TrailerBlock
        {
            get
            {
                return _TrailerBlock;
            }
        }

        /// <summary>
        /// True once the request stream has ended at a frame boundary.
        /// </summary>
        internal bool IsComplete
        {
            get
            {
                return _Complete;
            }
        }

        #endregion

        #region Private-Members

        private const int SkipBufferSize = 4096;

        private readonly Stream _Stream;
        private readonly int _MaxHeaderBlockSize;
        private readonly byte[] _VarIntBuffer = new byte[8];
        private long _DataRemaining = 0;
        private long _BodyBytesRead = 0;
        private long _FrameType = 0;
        private long _FrameLength = 0;
        private byte[] _TrailerBlock = null;
        private bool _Complete = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="stream">Request stream.</param>
        /// <param name="maxHeaderBlockSize">Largest encoded header or trailer section accepted.</param>
        internal Http3RequestStreamReader(Stream stream, int maxHeaderBlockSize)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            if (maxHeaderBlockSize < 1) throw new ArgumentOutOfRangeException(nameof(maxHeaderBlockSize));

            _Stream = stream;
            _MaxHeaderBlockSize = maxHeaderBlockSize;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read frames up to and including the initial HEADERS frame and return its encoded header section.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Encoded header section.</returns>
        internal async Task<byte[]> ReadHeaderBlockAsync(CancellationToken token)
        {
            while (true)
            {
                if (!await ReadFrameHeaderAsync(token).ConfigureAwait(false))
                {
                    throw new Http3ProtocolException(Http3ErrorCode.RequestIncomplete, "HTTP/3 request stream ended before its HEADERS frame.");
                }

                if (_FrameType == (long)Http3FrameType.Headers)
                {
                    return await ReadHeaderPayloadAsync(token).ConfigureAwait(false);
                }

                if (_FrameType == (long)Http3FrameType.Data)
                {
                    throw new Http3ProtocolException(Http3ErrorCode.FrameUnexpected, "HTTP/3 DATA frame arrived before the request HEADERS frame.");
                }

                ThrowIfProhibited(_FrameType);
                await SkipPayloadAsync(_FrameLength, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read request body bytes from DATA frames.  A trailing HEADERS frame is captured in <see cref="TrailerBlock"/>.
        /// </summary>
        /// <param name="destination">Destination buffer.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Bytes read, or 0 at the end of the request stream.</returns>
        internal async Task<int> ReadBodyAsync(Memory<byte> destination, CancellationToken token)
        {
            if (destination.Length < 1) return 0;

            while (true)
            {
                if (_Complete) return 0;

                if (_DataRemaining > 0)
                {
                    int toRead = (int)Math.Min(destination.Length, _DataRemaining);
                    int bytesRead = await _Stream.ReadAsync(destination.Slice(0, toRead), token).ConfigureAwait(false);
                    if (bytesRead < 1)
                    {
                        throw new Http3ProtocolException(Http3ErrorCode.FrameError, "HTTP/3 request stream ended inside a DATA frame.");
                    }

                    _DataRemaining -= bytesRead;
                    _BodyBytesRead += bytesRead;
                    return bytesRead;
                }

                if (!await ReadFrameHeaderAsync(token).ConfigureAwait(false))
                {
                    _Complete = true;
                    return 0;
                }

                if (_FrameType == (long)Http3FrameType.Data)
                {
                    if (_TrailerBlock != null)
                    {
                        throw new Http3ProtocolException(Http3ErrorCode.FrameUnexpected, "HTTP/3 DATA frame arrived after the trailing HEADERS frame.");
                    }

                    _DataRemaining = _FrameLength;
                    continue;
                }

                if (_FrameType == (long)Http3FrameType.Headers)
                {
                    if (_TrailerBlock != null)
                    {
                        throw new Http3ProtocolException(Http3ErrorCode.FrameUnexpected, "HTTP/3 request contained more than one trailing HEADERS frame.");
                    }

                    _TrailerBlock = await ReadHeaderPayloadAsync(token).ConfigureAwait(false);
                    continue;
                }

                ThrowIfProhibited(_FrameType);
                await SkipPayloadAsync(_FrameLength, token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        private async Task<bool> ReadFrameHeaderAsync(CancellationToken token)
        {
            long frameType = await ReadVarIntAsync(true, token).ConfigureAwait(false);
            if (frameType < 0) return false;

            long frameLength = await ReadVarIntAsync(false, token).ConfigureAwait(false);
            _FrameType = frameType;
            _FrameLength = frameLength;
            return true;
        }

        private async Task<long> ReadVarIntAsync(bool allowEnd, CancellationToken token)
        {
            int firstRead = await _Stream.ReadAsync(_VarIntBuffer.AsMemory(0, 1), token).ConfigureAwait(false);
            if (firstRead < 1)
            {
                if (allowEnd) return -1;
                throw new Http3ProtocolException(Http3ErrorCode.FrameError, "HTTP/3 request stream ended inside a frame header.");
            }

            int prefix = (_VarIntBuffer[0] & 0xC0) >> 6;
            int encodedLength = prefix == 0 ? 1 : prefix == 1 ? 2 : prefix == 2 ? 4 : 8;
            if (encodedLength > 1)
            {
                await ReadExactAsync(_VarIntBuffer, 1, encodedLength - 1, "frame header", token).ConfigureAwait(false);
            }

            return Http3VarInt.Decode(_VarIntBuffer, 0, out int _);
        }

        private async Task<byte[]> ReadHeaderPayloadAsync(CancellationToken token)
        {
            if (_FrameLength > _MaxHeaderBlockSize)
            {
                throw new Http3ProtocolException(Http3ErrorCode.ExcessiveLoad, "HTTP/3 header section of " + _FrameLength + " bytes exceeds the limit of " + _MaxHeaderBlockSize + " bytes.");
            }

            byte[] payload = new byte[_FrameLength];
            if (payload.Length > 0)
            {
                await ReadExactAsync(payload, 0, payload.Length, "HEADERS frame", token).ConfigureAwait(false);
            }

            return payload;
        }

        private async Task SkipPayloadAsync(long length, CancellationToken token)
        {
            if (length < 1) return;

            byte[] buffer = new byte[(int)Math.Min(SkipBufferSize, length)];
            long remaining = length;

            while (remaining > 0)
            {
                int toRead = (int)Math.Min(buffer.Length, remaining);
                int bytesRead = await _Stream.ReadAsync(buffer.AsMemory(0, toRead), token).ConfigureAwait(false);
                if (bytesRead < 1)
                {
                    throw new Http3ProtocolException(Http3ErrorCode.FrameError, "HTTP/3 request stream ended inside a frame.");
                }

                remaining -= bytesRead;
            }
        }

        private async Task ReadExactAsync(byte[] buffer, int offset, int count, string location, CancellationToken token)
        {
            int totalRead = 0;

            while (totalRead < count)
            {
                int bytesRead = await _Stream.ReadAsync(buffer.AsMemory(offset + totalRead, count - totalRead), token).ConfigureAwait(false);
                if (bytesRead < 1)
                {
                    throw new Http3ProtocolException(Http3ErrorCode.FrameError, "HTTP/3 request stream ended inside a " + location + ".");
                }

                totalRead += bytesRead;
            }
        }

        private static void ThrowIfProhibited(long frameType)
        {
            // RFC 9114 sections 7.2.3 to 7.2.7 and 7.2.8: control-stream frames, a client PUSH_PROMISE, and the
            // reserved HTTP/2 frame types are connection errors of type H3_FRAME_UNEXPECTED on a request stream.
            switch (frameType)
            {
                case 0x2:
                case 0x3:
                case 0x4:
                case 0x5:
                case 0x6:
                case 0x7:
                case 0x8:
                case 0x9:
                case 0xD:
                    throw new Http3ProtocolException(Http3ErrorCode.FrameUnexpected, "HTTP/3 frame type 0x" + frameType.ToString("X") + " is not permitted on a request stream.");
            }
        }

        #endregion
    }
}
#endif
