namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Net.Security;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading.Tasks;

    /// <summary>
    /// HTTPS client that records the certificates a server sends during each TLS handshake and checks them
    /// against a single trusted test root, with no operating system trust and no certificate downloads.
    /// One instance reuses its connections; create a new instance to force a new handshake.
    /// </summary>
    public sealed class TlsChainProbeClient : IDisposable
    {
        #region Private-Members

        private readonly object _Lock = new object();
        private readonly X509Certificate2 _TrustedRoot;
        private readonly HttpClient _Client;
        private TlsChainObservation _Last = null;
        private int _HandshakeCount = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create a probe client.
        /// </summary>
        /// <param name="trustedRoot">The only root the verification trusts; null to trust none.</param>
        /// <param name="version">HTTP version to request exactly.</param>
        public TlsChainProbeClient(X509Certificate2 trustedRoot, Version version)
        {
            if (version == null) throw new ArgumentNullException(nameof(version));

            _TrustedRoot = trustedRoot;

            SocketsHttpHandler handler = new SocketsHttpHandler();
            handler.SslOptions.RemoteCertificateValidationCallback = OnValidate;

            _Client = new HttpClient(handler);
            _Client.Timeout = TimeSpan.FromSeconds(15);
            _Client.DefaultRequestVersion = version;
            _Client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Send a GET and return what the most recent handshake on this client observed.
        /// </summary>
        /// <param name="url">Request URL.</param>
        /// <returns>Observation.</returns>
        public async Task<TlsChainObservation> GetAsync(string url)
        {
            if (String.IsNullOrEmpty(url)) throw new ArgumentNullException(nameof(url));

            using (HttpResponseMessage response = await _Client.GetAsync(url).ConfigureAwait(false))
            {
                await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);

                lock (_Lock)
                {
                    TlsChainObservation ret = _Last ?? new TlsChainObservation();
                    ret.HandshakeCount = _HandshakeCount;
                    ret.StatusCode = (int)response.StatusCode;
                    ret.ProtocolVersion = response.Version;
                    return ret;
                }
            }
        }

        /// <summary>
        /// Dispose the client.
        /// </summary>
        public void Dispose()
        {
            _Client.Dispose();
        }

        #endregion

        #region Private-Methods

        private bool OnValidate(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors errors)
        {
            TlsChainObservation observation = new TlsChainObservation();
            X509Certificate2 leaf = certificate as X509Certificate2;

            if (leaf != null)
            {
                observation.LeafThumbprint = leaf.Thumbprint;

                // SslStream places the certificates the peer sent after its leaf in the chain's ExtraStore.
                X509Certificate2Collection sent = new X509Certificate2Collection();
                if (chain != null)
                {
                    foreach (X509Certificate2 extra in chain.ChainPolicy.ExtraStore)
                    {
                        if (String.Equals(extra.Thumbprint, leaf.Thumbprint, StringComparison.OrdinalIgnoreCase)) continue;
                        sent.Add(extra);
                        observation.SentThumbprints.Add(extra.Thumbprint);
                    }
                }

                using (X509Chain verify = new X509Chain())
                {
                    verify.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                    if (_TrustedRoot != null) verify.ChainPolicy.CustomTrustStore.Add(_TrustedRoot);
                    verify.ChainPolicy.ExtraStore.AddRange(sent);
                    verify.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                    verify.ChainPolicy.DisableCertificateDownloads = true;

                    observation.ChainBuilds = verify.Build(leaf);

                    List<string> statuses = new List<string>();
                    foreach (X509ChainStatus status in verify.ChainStatus) statuses.Add(status.Status.ToString());
                    observation.ChainStatus = String.Join(",", statuses);
                }
            }

            lock (_Lock)
            {
                _HandshakeCount++;
                _Last = observation;
            }

            // Accept regardless; the tests assert on the observation.
            return true;
        }

        #endregion
    }
}
