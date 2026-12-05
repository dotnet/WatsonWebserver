namespace WatsonWebserver.Core
{
    using System;

    /// <summary>
    /// Validation of HTTP field names and values sent in responses (RFC 9110 section 5).
    /// </summary>
    internal static class HttpFieldValidator
    {
        /// <summary>
        /// Determine whether a field name is a valid token.
        /// </summary>
        /// <param name="name">Field name.</param>
        /// <returns>True when the name is a non-empty token.</returns>
        internal static bool IsValidName(string name)
        {
            if (String.IsNullOrEmpty(name)) return false;

            for (int i = 0; i < name.Length; i++)
            {
                if (!IsTokenCharacter(name[i])) return false;
            }

            return true;
        }

        /// <summary>
        /// Determine whether a field value can be sent.
        /// CR, LF, and NUL are never permitted because they would let a value terminate or split the header section.
        /// Null and empty values are permitted.
        /// </summary>
        /// <param name="value">Field value.</param>
        /// <returns>True when the value can be sent.</returns>
        internal static bool IsValidValue(string value)
        {
            if (String.IsNullOrEmpty(value)) return true;

            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\r' || c == '\n' || c == '\0') return false;
            }

            return true;
        }

        /// <summary>
        /// Remove leading and trailing spaces and horizontal tabs, which HTTP/2 and HTTP/3 field values must not carry.
        /// </summary>
        /// <param name="value">Field value.</param>
        /// <returns>Trimmed value.</returns>
        internal static string TrimOptionalWhitespace(string value)
        {
            if (String.IsNullOrEmpty(value)) return value;
            char first = value[0];
            char last = value[value.Length - 1];
            if (first != ' ' && first != '\t' && last != ' ' && last != '\t') return value;
            return value.Trim(' ', '\t');
        }

        /// <summary>
        /// Parse a Content-Length value strictly: one or more ASCII digits, nothing else (RFC 9110 section 8.6).
        /// </summary>
        /// <param name="value">Field value.</param>
        /// <param name="contentLength">Parsed length.</param>
        /// <returns>True when the value is a valid length.</returns>
        internal static bool TryParseContentLength(string value, out long contentLength)
        {
            contentLength = 0;
            if (String.IsNullOrEmpty(value)) return false;

            long result = 0;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c < '0' || c > '9') return false;
                if (result > (Int64.MaxValue - (c - '0')) / 10) return false;
                result = (result * 10) + (c - '0');
            }

            contentLength = result;
            return true;
        }

        private static bool IsTokenCharacter(char c)
        {
            if (c >= 'a' && c <= 'z') return true;
            if (c >= 'A' && c <= 'Z') return true;
            if (c >= '0' && c <= '9') return true;

            switch (c)
            {
                case '!':
                case '#':
                case '$':
                case '%':
                case '&':
                case '\'':
                case '*':
                case '+':
                case '-':
                case '.':
                case '^':
                case '_':
                case '`':
                case '|':
                case '~':
                    return true;
                default:
                    return false;
            }
        }
    }
}
