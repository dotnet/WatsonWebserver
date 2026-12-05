namespace WatsonWebserver.Core
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Body read helpers shared by HTTP/2 and HTTP/3 requests.
    /// </summary>
    internal static class RequestBodyReader
    {
        /// <summary>
        /// Maximum bytes returned in one chunk.
        /// </summary>
        internal const int ChunkSize = 65536;

        /// <summary>
        /// Read the next block of body bytes as a chunk.  The chunk that ends the body is marked final.
        /// </summary>
        /// <param name="data">Body stream.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Chunk.</returns>
        internal static async Task<Chunk> ReadChunkAsync(Stream data, CancellationToken token)
        {
            if (data == null || data == Stream.Null) return CreateFinalChunk();

            byte[] buffer = new byte[ChunkSize];
            int bytesRead = await data.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
            if (bytesRead < 1) return CreateFinalChunk();

            byte[] bytes = buffer;
            if (bytesRead < buffer.Length)
            {
                bytes = new byte[bytesRead];
                Buffer.BlockCopy(buffer, 0, bytes, 0, bytesRead);
            }

            Chunk chunk = new Chunk();
            chunk.Data = bytes;
            chunk.Length = bytesRead;
            chunk.IsFinal = IsAtEnd(data);
            return chunk;
        }

        /// <summary>
        /// Read the remainder of a body stream.
        /// </summary>
        /// <param name="data">Body stream.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Body bytes.</returns>
        internal static async Task<byte[]> ReadToEndAsync(Stream data, CancellationToken token)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));

            using (MemoryStream memoryStream = new MemoryStream())
            {
                byte[] buffer = new byte[ChunkSize];

                while (true)
                {
                    int bytesRead = await data.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
                    if (bytesRead < 1) break;
                    memoryStream.Write(buffer, 0, bytesRead);
                }

                return memoryStream.ToArray();
            }
        }

        private static bool IsAtEnd(Stream data)
        {
            IStreamingRequestBody streamingBody = data as IStreamingRequestBody;
            if (streamingBody != null) return streamingBody.IsDrained;
            if (data.CanSeek) return data.Position >= data.Length;
            return false;
        }

        private static Chunk CreateFinalChunk()
        {
            Chunk chunk = new Chunk();
            chunk.Data = Array.Empty<byte>();
            chunk.Length = 0;
            chunk.IsFinal = true;
            return chunk;
        }
    }
}
