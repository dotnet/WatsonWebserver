namespace Test.Shared
{
    using System;
    using System.Collections.Specialized;

    /// <summary>
    /// A raw HTTP/1.1 response read to connection close.
    /// </summary>
    public class Http1RawResponse
    {
        /// <summary>
        /// Raw response text.
        /// </summary>
        public string Raw { get; set; } = String.Empty;

        /// <summary>
        /// Status code.
        /// </summary>
        public int StatusCode { get; set; } = 0;

        /// <summary>
        /// Response headers.
        /// </summary>
        public NameValueCollection Headers { get; set; } = new NameValueCollection(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Everything after the header section, undecoded.
        /// </summary>
        public string Body { get; set; } = String.Empty;

        /// <summary>
        /// Parse a raw response.
        /// </summary>
        /// <param name="raw">Raw response text.</param>
        /// <returns>Parsed response.</returns>
        public static Http1RawResponse Parse(string raw)
        {
            if (raw == null) throw new ArgumentNullException(nameof(raw));

            Http1RawResponse response = new Http1RawResponse();
            response.Raw = raw;

            int headerEnd = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (headerEnd < 0) throw new FormatException("Response header section was not terminated. Raw: " + raw);

            string[] lines = raw.Substring(0, headerEnd).Split(new string[] { "\r\n" }, StringSplitOptions.None);
            string[] statusParts = lines[0].Split(' ');
            if (statusParts.Length < 2 || !Int32.TryParse(statusParts[1], out int statusCode)) throw new FormatException("Invalid status line: " + lines[0]);
            response.StatusCode = statusCode;

            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon < 1) continue;
                response.Headers.Add(lines[i].Substring(0, colon).Trim(), lines[i].Substring(colon + 1).Trim());
            }

            response.Body = raw.Substring(headerEnd + 4);
            return response;
        }
    }
}
