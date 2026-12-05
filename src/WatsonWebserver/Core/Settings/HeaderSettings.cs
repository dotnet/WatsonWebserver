namespace WatsonWebserver.Core.Settings
{
    using System.Collections.Generic;

    /// <summary>
    /// Header settings.
    /// </summary>
    public class HeaderSettings
    {
        /// <summary>
        /// Automatically set content length if not already set.
        /// </summary>
        public bool IncludeContentLength { get; set; } = true;

        /// <summary>
        /// Headers added to every response unless the response already sets them.
        /// Defaults to the permissive CORS headers (Access-Control-Allow-Origin, Access-Control-Allow-Methods,
        /// Access-Control-Allow-Headers, and Access-Control-Expose-Headers).
        /// Set to an empty dictionary to send no default headers.  Setting null restores the defaults.
        /// Connection-specific headers (for example Connection and Transfer-Encoding) are not sent over HTTP/2 or HTTP/3.
        /// </summary>
        public Dictionary<string, string> DefaultHeaders
        {
            get
            {
                return _DefaultHeaders;
            }
            set
            {
                if (value == null) _DefaultHeaders = CreateDefaultHeaders();
                else _DefaultHeaders = value;
            }
        }

        private Dictionary<string, string> _DefaultHeaders = CreateDefaultHeaders();

        /// <summary>
        /// Headers that will be added to every response unless previously set.
        /// </summary>
        public HeaderSettings()
        {
        }

        private static Dictionary<string, string> CreateDefaultHeaders()
        {
            return new Dictionary<string, string>(System.StringComparer.InvariantCultureIgnoreCase)
            {
                { WebserverConstants.HeaderAccessControlAllowOrigin, "*" },
                { WebserverConstants.HeaderAccessControlAllowMethods, "OPTIONS, HEAD, GET, PUT, POST, DELETE, PATCH" },
                { WebserverConstants.HeaderAccessControlAllowHeaders, "*" },
                { WebserverConstants.HeaderAccessControlExposeHeaders, "" }
            };
        }
    }
}
