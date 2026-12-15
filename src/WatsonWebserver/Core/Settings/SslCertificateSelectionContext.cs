#if NET8_0_OR_GREATER
namespace WatsonWebserver.Core.Settings
{
    using System;
    using System.Net;
    using System.Net.Security;

    /// <summary>
    /// What a TLS handshake offers to <see cref="SslSettings.CertificateSelector"/>: the client hello (the SNI
    /// server name and the protocols the client offers), the addresses of the connection, and whether it is a
    /// QUIC (HTTP/3) handshake.
    /// One instance is created for each handshake that invokes the selector and is not reused.
    /// Available on .NET 8 and later only.
    /// </summary>
    public sealed class SslCertificateSelectionContext
    {
        #region Public-Members

        /// <summary>
        /// The server name the client sent in its TLS server name indication (SNI) extension, as received.
        /// Never null: empty when the client sent none, which is what clients do when they connect to an IP
        /// address literal. Compare it case-insensitively; it is not normalized.
        /// </summary>
        public string ServerName
        {
            get
            {
                return _ServerName;
            }
        }

        /// <summary>
        /// The client hello the TLS stack parsed for this handshake.
        /// </summary>
        public SslClientHelloInfo ClientHello
        {
            get
            {
                return _ClientHello;
            }
        }

        /// <summary>
        /// The local address and port the client connected to, or null when the transport does not report it.
        /// Useful to choose a certificate for an IP address when the client sent no server name.
        /// </summary>
        public IPEndPoint LocalEndPoint
        {
            get
            {
                return _LocalEndPoint;
            }
        }

        /// <summary>
        /// The client's address and port, or null when the transport does not report it.
        /// </summary>
        public IPEndPoint RemoteEndPoint
        {
            get
            {
                return _RemoteEndPoint;
            }
        }

        /// <summary>
        /// True for a QUIC (HTTP/3) handshake; false for a TLS handshake over TCP (HTTP/1.1 and HTTP/2).
        /// </summary>
        public bool IsQuic
        {
            get
            {
                return _IsQuic;
            }
        }

        #endregion

        #region Private-Members

        private readonly string _ServerName;
        private readonly SslClientHelloInfo _ClientHello;
        private readonly IPEndPoint _LocalEndPoint;
        private readonly IPEndPoint _RemoteEndPoint;
        private readonly bool _IsQuic;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create a selection context.
        /// </summary>
        /// <param name="clientHello">The client hello of the handshake.</param>
        /// <param name="localEndPoint">Local endpoint, or null.</param>
        /// <param name="remoteEndPoint">Remote endpoint, or null.</param>
        /// <param name="isQuic">True for a QUIC handshake.</param>
        public SslCertificateSelectionContext(SslClientHelloInfo clientHello, IPEndPoint localEndPoint, IPEndPoint remoteEndPoint, bool isQuic)
        {
            _ClientHello = clientHello;
            _ServerName = clientHello.ServerName ?? String.Empty;
            _LocalEndPoint = localEndPoint;
            _RemoteEndPoint = remoteEndPoint;
            _IsQuic = isQuic;
        }

        #endregion
    }
}
#endif
