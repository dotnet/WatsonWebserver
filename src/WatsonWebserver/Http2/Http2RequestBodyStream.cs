namespace WatsonWebserver.Http2
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver.Core;

    /// <summary>
    /// Forward-only HTTP/2 request body that the connection read loop fills with DATA payloads while the handler reads.
    /// Buffered bytes are bounded by the stream's receive flow-control window, because credit is returned to the
    /// client only as the handler consumes data.
    /// </summary>
    internal sealed class Http2RequestBodyStream : Stream, IStreamingRequestBody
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
                throw new NotSupportedException("The length of a streaming HTTP/2 request body is not known in advance.");
            }
        }

        /// <summary>
        /// Not supported.
        /// </summary>
        public override long Position
        {
            get
            {
                throw new NotSupportedException("A streaming HTTP/2 request body cannot seek.");
            }
            set
            {
                throw new NotSupportedException("A streaming HTTP/2 request body cannot seek.");
            }
        }

        /// <summary>
        /// True once the client has finished sending the body (END_STREAM) or the body has failed.
        /// </summary>
        internal bool ReceiveCompleted
        {
            get
            {
                lock (_Lock) return _Completed || _Fault != null;
            }
        }

        /// <summary>
        /// True once the client has finished sending the body and every byte has been read.
        /// </summary>
        public bool IsDrained
        {
            get
            {
                lock (_Lock) return _Completed && _Segments.Count == 0;
            }
        }

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private readonly Queue<byte[]> _Segments = new Queue<byte[]>();
        private readonly Action<int> _OnConsumed;
        private int _SegmentOffset = 0;
        private bool _Completed = false;
        private bool _Disposed = false;
        private Exception _Fault = null;
        private TaskCompletionSource<bool> _Signal = CreateSignal();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="onConsumed">Invoked with the number of bytes the reader consumed, to return flow-control credit.</param>
        internal Http2RequestBodyStream(Action<int> onConsumed)
        {
            _OnConsumed = onConsumed;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read body bytes, waiting until data arrives, the body ends, or it fails.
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
        /// Read body bytes asynchronously, waiting until data arrives, the body ends, or it fails.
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
        /// Read body bytes asynchronously, waiting until data arrives, the body ends, or it fails.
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
            throw new NotSupportedException("A streaming HTTP/2 request body cannot seek.");
        }

        /// <summary>
        /// Not supported.
        /// </summary>
        /// <param name="value">Length.</param>
        public override void SetLength(long value)
        {
            throw new NotSupportedException("A streaming HTTP/2 request body cannot be resized.");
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

        #region Internal-Methods

        /// <summary>
        /// Append a received DATA payload.  The bytes are copied.
        /// </summary>
        /// <param name="buffer">Source buffer.</param>
        /// <param name="offset">Source offset.</param>
        /// <param name="count">Byte count.</param>
        internal void Append(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (count < 1) return;

            byte[] copy = new byte[count];
            Buffer.BlockCopy(buffer, offset, copy, 0, count);

            lock (_Lock)
            {
                if (_Completed || _Fault != null || _Disposed) return;
                _Segments.Enqueue(copy);
            }

            Signal();
        }

        /// <summary>
        /// Mark the body complete (END_STREAM received).  Buffered bytes remain readable.
        /// </summary>
        internal void Complete()
        {
            lock (_Lock)
            {
                if (_Fault != null) return;
                _Completed = true;
            }

            Signal();
        }

        /// <summary>
        /// Fail the body.  Pending and later reads throw an <see cref="IOException"/>.
        /// Has no effect once the body has completed.
        /// </summary>
        /// <param name="exception">Failure cause.</param>
        internal void Fail(Exception exception)
        {
            if (exception == null) throw new ArgumentNullException(nameof(exception));

            lock (_Lock)
            {
                if (_Completed || _Fault != null) return;
                _Fault = exception;
                _Segments.Clear();
                _SegmentOffset = 0;
            }

            Signal();
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Dispose.
        /// </summary>
        /// <param name="disposing">Disposing.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                lock (_Lock)
                {
                    _Disposed = true;
                    _Segments.Clear();
                    _SegmentOffset = 0;
                }

                Signal();
            }

            base.Dispose(disposing);
        }

        #endregion

        #region Private-Methods

        private async Task<int> ReadCoreAsync(Memory<byte> destination, CancellationToken token)
        {
            if (destination.Length < 1) return 0;

            while (true)
            {
                token.ThrowIfCancellationRequested();
                Task waitTask;
                int bytesRead = 0;

                lock (_Lock)
                {
                    if (_Disposed) throw new ObjectDisposedException(nameof(Http2RequestBodyStream));

                    while (_Segments.Count > 0 && bytesRead < destination.Length)
                    {
                        byte[] segment = _Segments.Peek();
                        int available = segment.Length - _SegmentOffset;
                        int toCopy = Math.Min(available, destination.Length - bytesRead);
                        new ReadOnlySpan<byte>(segment, _SegmentOffset, toCopy).CopyTo(destination.Span.Slice(bytesRead));
                        bytesRead += toCopy;
                        _SegmentOffset += toCopy;

                        if (_SegmentOffset >= segment.Length)
                        {
                            _Segments.Dequeue();
                            _SegmentOffset = 0;
                        }
                    }

                    if (bytesRead < 1)
                    {
                        if (_Fault != null) throw new IOException("The HTTP/2 request body could not be read: " + _Fault.Message, _Fault);
                        if (_Completed) return 0;
                    }

                    waitTask = _Signal.Task;
                }

                if (bytesRead > 0)
                {
                    _OnConsumed?.Invoke(bytesRead);
                    return bytesRead;
                }

#if NET8_0_OR_GREATER
                await waitTask.WaitAsync(token).ConfigureAwait(false);
#else
                Task cancelTask = Task.Delay(Timeout.Infinite, token);
                Task completedTask = await Task.WhenAny(waitTask, cancelTask).ConfigureAwait(false);
                if (completedTask == cancelTask) token.ThrowIfCancellationRequested();
#endif
            }
        }

        private void Signal()
        {
            TaskCompletionSource<bool> previous;

            lock (_Lock)
            {
                previous = _Signal;
                _Signal = CreateSignal();
            }

            previous.TrySetResult(true);
        }

        private static TaskCompletionSource<bool> CreateSignal()
        {
            return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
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
