namespace WatsonWebserver
{
    using System.Net.Security;
    using System.Security.Cryptography.X509Certificates;
    using WatsonWebserver.Core.Settings;

    /// <summary>
    /// Supplies the server certificate, and the intermediates configured with it, to TLS handshakes on the
    /// TCP and QUIC listeners. The certificate context is built once per certificate and chain and reused
    /// until either is replaced or the chain's contents change.
    /// </summary>
    internal sealed class ServerCertificateProvider
    {
#if NET8_0_OR_GREATER
        private readonly object _Lock = new object();
        private X509Certificate2 _Leaf = null;
        private X509Certificate2[] _ChainSnapshot = null;
        private SslStreamCertificateContext _Context = null;
#endif

        /// <summary>
        /// Set the server certificate on handshake options from the current SSL settings. With a chain
        /// configured, the options carry a certificate context holding the leaf and its intermediates, so
        /// they are sent without relying on the operating system's certificate stores. Without one, the
        /// options carry the certificate alone, as before.
        /// </summary>
        /// <param name="options">Server authentication options to update.</param>
        /// <param name="ssl">SSL settings to read.</param>
        internal void Apply(SslServerAuthenticationOptions options, SslSettings ssl)
        {
            X509Certificate2 leaf = ssl.SslCertificate;

#if NET8_0_OR_GREATER
            X509Certificate2Collection chain = ssl.SslCertificateChain;
            if (leaf != null && chain != null && chain.Count > 0)
            {
                SslStreamCertificateContext context = GetContext(leaf, chain);
                if (context != null)
                {
                    options.ServerCertificateContext = context;
                    return;
                }
            }
#endif

            options.ServerCertificate = leaf;
        }

#if NET8_0_OR_GREATER
        private SslStreamCertificateContext GetContext(X509Certificate2 leaf, X509Certificate2Collection chain)
        {
            X509Certificate2[] snapshot = new X509Certificate2[chain.Count];
            chain.CopyTo(snapshot, 0);

            lock (_Lock)
            {
                if (ReferenceEquals(leaf, _Leaf) && SameCertificates(snapshot, _ChainSnapshot))
                {
                    return _Context;
                }

                X509Certificate2Collection intermediates = CertificateChainUtilities.SelectIntermediates(leaf, new X509Certificate2Collection(snapshot));

                // offline: true keeps the handshake path from fetching missing intermediates (AIA) or OCSP
                // responses over the network; the configured intermediates are all that is sent.
                _Context = intermediates.Count > 0
                    ? SslStreamCertificateContext.Create(leaf, intermediates, true)
                    : null;
                _Leaf = leaf;
                _ChainSnapshot = snapshot;
                return _Context;
            }
        }

        private static bool SameCertificates(X509Certificate2[] a, X509Certificate2[] b)
        {
            if (a == null || b == null) return false;
            if (a.Length != b.Length) return false;

            for (int i = 0; i < a.Length; i++)
            {
                if (!ReferenceEquals(a[i], b[i])) return false;
            }

            return true;
        }
#endif
    }
}
