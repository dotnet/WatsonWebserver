namespace WatsonWebserver.Core.Http1
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Reads HTTP/1.1 chunked transfer-encoding payloads.
    /// </summary>
    public static class Http1ChunkReader
    {
        private const int MaxPreallocatedChunkBytes = 1048576;
        private const int MaxSizeLineBytes = 8192;
        private const int MaxTrailerBytes = 65536;

        /// <summary>
        /// Read the next chunk from a stream.  With the final chunk the trailer fields are read too, and discarded, so that
        /// the stream is at the first byte after the message.
        /// </summary>
        /// <param name="stream">Input stream.</param>
        /// <param name="streamBufferSize">Read buffer size.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Chunk metadata and payload.</returns>
        public static async Task<Chunk> ReadAsync(Stream stream, int streamBufferSize, CancellationToken token = default)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            if (!stream.CanRead) throw new IOException("Cannot read from supplied stream.");
            if (streamBufferSize < 1) throw new ArgumentOutOfRangeException(nameof(streamBufferSize));

            Chunk chunk = new Chunk();
            byte[] buffer = new byte[1];
            ParseSizeLine(await ReadLineAsync(stream, buffer, MaxSizeLineBytes, token).ConfigureAwait(false), chunk);

            if (chunk.Length > 0)
            {
                chunk.IsFinal = false;
                chunk.Data = await ReadChunkDataAsync(stream, chunk.Length, streamBufferSize, token).ConfigureAwait(false);

                // Only the CRLF after the data fits into two bytes.
                await ReadLineAsync(stream, buffer, 2, token).ConfigureAwait(false);
            }
            else
            {
                chunk.IsFinal = true;
                chunk.Data = Array.Empty<byte>();
                await ReadTrailersAsync(stream, buffer, token).ConfigureAwait(false);
            }

            return chunk;
        }

        private static void ParseSizeLine(string line, Chunk chunk)
        {
            int separator = line.IndexOf(';');
            string size = (separator < 0 ? line : line.Substring(0, separator)).TrimEnd(' ', '\t');

            // AllowHexSpecifier accepts digits only: no sign, no prefix, and no white space.
            // Eight digits can give a negative number, which is a length above Int32.MaxValue.
            if (!Int32.TryParse(size, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int length) || length < 0)
            {
                throw new MalformedHttpRequestException("Chunk length value is invalid.");
            }

            chunk.Length = length;
            if (separator >= 0) chunk.Metadata = line.Substring(separator + 1).Trim();
        }

        private static async Task ReadTrailersAsync(Stream stream, byte[] buffer, CancellationToken token)
        {
            int remaining = MaxTrailerBytes;

            while (true)
            {
                string line = await ReadLineAsync(stream, buffer, remaining, token).ConfigureAwait(false);
                if (line.Length < 1) return;

                // Without this check, the start of another request could pass as a trailer field.
                int separator = line.IndexOf(':');
                if (separator < 1) throw new MalformedHttpRequestException("Trailer field does not contain a valid name/value separator.");
                for (int i = 0; i < separator; i++)
                {
                    if (!IsTokenCharacter(line[i])) throw new MalformedHttpRequestException("Trailer field name is invalid.");
                }

                remaining -= line.Length + 2;
            }
        }

        private static bool IsTokenCharacter(char c)
        {
            return (c >= 'a' && c <= 'z')
                || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9')
                || "!#$%&'*+-.^_`|~".IndexOf(c) >= 0;
        }

        /// <summary>
        /// Read a line that ends in CRLF.  A CR or an LF alone is refused: where one server sees the end of a line and the next one
        /// does not, they disagree on where the message ends.
        /// </summary>
        private static async Task<string> ReadLineAsync(Stream stream, byte[] buffer, int maxBytes, CancellationToken token)
        {
            using (MemoryStream line = new MemoryStream())
            {
                bool carriageReturn = false;

                for (int i = 0; i < maxBytes; i++)
                {
                    int bytesRead = await stream.ReadAsync(buffer, 0, 1, token).ConfigureAwait(false);
                    if (bytesRead < 1) throw new MalformedHttpRequestException("Unexpected end of stream in a chunked request body.");

                    if (carriageReturn != (buffer[0] == 10)) throw new MalformedHttpRequestException("A line in a chunked request body does not end in CRLF.");
                    if (carriageReturn) return Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length);

                    if (buffer[0] == 13) carriageReturn = true;
                    else line.WriteByte(buffer[0]);
                }
            }

            throw new MalformedHttpRequestException("A line in a chunked request body is longer than allowed.");
        }

        private static async Task<byte[]> ReadChunkDataAsync(Stream stream, int chunkLength, int streamBufferSize, CancellationToken token)
        {
            // Read into one array. It grows as data arrives, so that a large declared length reserves no memory by itself.
            byte[] data = new byte[Math.Min(chunkLength, MaxPreallocatedChunkBytes)];
            int filled = 0;

            while (filled < chunkLength)
            {
                if (filled == data.Length)
                {
                    Array.Resize(ref data, (int)Math.Min(chunkLength, data.Length * 2L));
                }

                int bytesToRead = Math.Min(streamBufferSize, data.Length - filled);
                int bytesRead = await stream.ReadAsync(data, filled, bytesToRead, token).ConfigureAwait(false);
                if (bytesRead < 1) throw new MalformedHttpRequestException("Unexpected end of stream while reading chunk data.");
                filled += bytesRead;
            }

            return data;
        }
    }
}
