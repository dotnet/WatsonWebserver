namespace Test.Shared
{
    using System;
    using System.IO;
    using System.Threading.Tasks;

    /// <summary>
    /// Readable stream of zeros that reports when it is disposed, and can fail partway through.
    /// </summary>
    internal sealed class DisposalTrackingStream : Stream
    {
        private readonly long _Length;
        private readonly long _FailAt;
        private readonly bool _CanSeek;
        private readonly TaskCompletionSource<bool> _Disposed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private long _Position = 0;

        /// <summary>Instantiate.</summary>
        /// <param name="length">Number of bytes to supply.</param>
        /// <param name="canSeek">True to report a seekable stream.</param>
        /// <param name="failAt">Position at which reads throw, or -1 to never fail.</param>
        internal DisposalTrackingStream(long length, bool canSeek = true, long failAt = -1)
        {
            _Length = length;
            _CanSeek = canSeek;
            _FailAt = failAt;
        }

        /// <summary>Completes when the stream is disposed.</summary>
        internal Task Disposed => _Disposed.Task;

        /// <inheritdoc />
        public override bool CanRead => true;

        /// <inheritdoc />
        public override bool CanSeek => _CanSeek;

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override long Length => _CanSeek ? _Length : throw new NotSupportedException();

        /// <inheritdoc />
        public override long Position
        {
            get => _CanSeek ? _Position : throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /// <summary>Number of bytes read so far.</summary>
        internal long BytesRead => _Position;

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_FailAt >= 0 && _Position >= _FailAt) throw new IOException("Injected source failure.");
            int read = (int)Math.Min(count, _Length - _Position);
            Array.Clear(buffer, offset, read);
            _Position += read;
            return read;
        }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <inheritdoc />
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            _Disposed.TrySetResult(true);
            base.Dispose(disposing);
        }
    }
}
