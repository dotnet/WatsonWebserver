namespace Test.Shared
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What a TLS client saw in one handshake: the leaf, the additional certificates the server sent, and
    /// whether a chain to a test root builds from those certificates alone.
    /// </summary>
    public sealed class TlsChainObservation
    {
        #region Public-Members

        /// <summary>
        /// Thumbprint of the leaf certificate the server presented.
        /// </summary>
        public string LeafThumbprint { get; set; } = null;

        /// <summary>
        /// Thumbprints of the certificates the server sent after the leaf.
        /// </summary>
        public List<string> SentThumbprints
        {
            get
            {
                return _SentThumbprints;
            }
            set
            {
                if (value == null) throw new ArgumentNullException(nameof(SentThumbprints));
                _SentThumbprints = value;
            }
        }

        /// <summary>
        /// True when a chain from the leaf to the trusted test root builds using only the certificates the
        /// server sent.
        /// </summary>
        public bool ChainBuilds { get; set; } = false;

        /// <summary>
        /// Chain status flags reported by the verification, comma separated.
        /// </summary>
        public string ChainStatus { get; set; } = String.Empty;

        /// <summary>
        /// Number of TLS handshakes the client performed so far.
        /// </summary>
        public int HandshakeCount { get; set; } = 0;

        /// <summary>
        /// HTTP status code of the response.
        /// </summary>
        public int StatusCode { get; set; } = 0;

        /// <summary>
        /// HTTP version of the response.
        /// </summary>
        public Version ProtocolVersion { get; set; } = null;

        #endregion

        #region Private-Members

        private List<string> _SentThumbprints = new List<string>();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Describe the observation for assertion messages.
        /// </summary>
        /// <returns>Description.</returns>
        public override string ToString()
        {
            return "leaf=" + LeafThumbprint
                + " sent=[" + String.Join(",", _SentThumbprints) + "]"
                + " builds=" + ChainBuilds.ToString()
                + " status=" + ChainStatus
                + " handshakes=" + HandshakeCount.ToString()
                + " http=" + StatusCode.ToString() + "/" + (ProtocolVersion != null ? ProtocolVersion.ToString() : "?");
        }

        #endregion
    }
}
