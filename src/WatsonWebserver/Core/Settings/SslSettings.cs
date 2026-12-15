namespace WatsonWebserver.Core.Settings
{
    using System.IO;
#if NET8_0_OR_GREATER
    using System;
    using System.Net.Security;
    using System.Threading;
    using System.Threading.Tasks;
#endif
    using System.Security.Cryptography.X509Certificates;

    /// <summary>
    /// SSL settings.
    /// </summary>
    public class SslSettings
    {
        /// <summary>
        /// Enable or disable SSL.
        /// </summary>
        public bool Enable { get; set; } = false;

        /// <summary>
        /// Certificate for SSL. It must carry its private key.
        /// If not set directly, the certificate can be loaded from the configured PFX file; the certificate in
        /// the file that has a private key is used, and the file's other certificates fill
        /// <see cref="SslCertificateChain"/> (see there).
        /// Read on each new connection, so it can be replaced at runtime; connections already open keep the
        /// certificate they were established with.
        /// Assigning a certificate clears a chain that was loaded from the PFX file, because those
        /// intermediates belong to the previous certificate. A chain assigned to
        /// <see cref="SslCertificateChain"/> is kept.
        /// </summary>
        public X509Certificate2 SslCertificate
        {
            get
            {
                EnsurePfxLoaded();
                return _SslCertificate;
            }
            set
            {
                lock (_Lock)
                {
                    _SslCertificate = value;

                    if (_ChainFromPfx)
                    {
                        _SslCertificateChain = null;
                        _ChainFromPfx = false;
                    }
                }
            }
        }

        /// <summary>
        /// Intermediate CA certificates sent after <see cref="SslCertificate"/> during the TLS handshake, in
        /// order from the certificate that issued the leaf toward the root. The leaf and self-signed (root)
        /// certificates are skipped if present, so a full chain such as the one an ACME service returns can be
        /// assigned as is.
        /// Null or empty: Watson sends only what the operating system adds from its own certificate stores,
        /// which on macOS and in fresh Linux containers is usually nothing beyond the leaf.
        /// When the certificate is loaded from <see cref="PfxCertificateFile"/> and this property has not been
        /// set, it is filled with the file's other non-self-signed certificates.
        /// Read on each new connection, so it can be replaced together with <see cref="SslCertificate"/> at
        /// runtime. The certificates are not copied; replace or change the collection only when the next
        /// handshake should use the new contents.
        /// Not sent on netstandard2.1, where the TLS stack offers no way to supply a chain.
        /// </summary>
        public X509Certificate2Collection SslCertificateChain
        {
            get
            {
                EnsurePfxLoaded();
                return _SslCertificateChain;
            }
            set
            {
                lock (_Lock)
                {
                    _SslCertificateChain = value;
                    _ChainFromPfx = false;
                }
            }
        }

        /// <summary>
        /// PFX certificate filename.
        /// </summary>
        public string PfxCertificateFile { get; set; } = null;

        /// <summary>
        /// PFX certificate password.
        /// </summary>
        public string PfxCertificatePassword { get; set; } = null;

        /// <summary>
        /// Require mutual authentication.
        /// </summary>
        public bool MutuallyAuthenticate { get; set; } = false;

        /// <summary>
        /// Accept invalid certificates including self-signed and those that are unable to be verified.
        /// </summary>
        public bool AcceptInvalidAcertificates { get; set; } = true;

#if NET8_0_OR_GREATER
        /// <summary>
        /// Minimum value of <see cref="CertificateSelectorTimeoutMs"/>.
        /// </summary>
        public const int MinCertificateSelectorTimeoutMs = 100;

        /// <summary>
        /// Maximum value of <see cref="CertificateSelectorTimeoutMs"/>.
        /// </summary>
        public const int MaxCertificateSelectorTimeoutMs = 600000;

        /// <summary>
        /// Optional per-handshake certificate selection, for example by the server name the client sent (SNI).
        /// Default null: every handshake uses <see cref="SslCertificate"/> and <see cref="SslCertificateChain"/>
        /// exactly as before, with no added work or allocation.
        /// When set, each new TLS handshake on the TCP listener (HTTP/1.1 and HTTP/2) and on the QUIC listener
        /// (HTTP/3) calls it once with a <see cref="SslCertificateSelectionContext"/> before the server
        /// certificate is chosen. Return a certificate context to serve it, with the intermediates it carries,
        /// for that handshake only; return null to use <see cref="SslCertificate"/> and
        /// <see cref="SslCertificateChain"/> as if no selector were set. Everything else about the handshake
        /// (protocol versions, ALPN, client certificate settings) is unchanged.
        /// The selector may complete asynchronously, for example to obtain a certificate during the handshake;
        /// the handshake waits for it. The token it receives is canceled when the server stops or when
        /// <see cref="CertificateSelectorTimeoutMs"/> passes.
        /// A selector that throws, or does not finish within <see cref="CertificateSelectorTimeoutMs"/>, fails
        /// that handshake only (the exception is reported through <c>Events.ExceptionEncountered</c>, a timeout
        /// as <see cref="TimeoutException"/>); the listener keeps accepting connections.
        /// The selector runs only when <see cref="Enable"/> is true. <see cref="SslCertificate"/> (or
        /// <see cref="PfxCertificateFile"/>) is still required with a selector, and <c>Start</c> refuses to start
        /// without it: it is the certificate served when the selector returns null, including to clients that send
        /// no server name.
        /// Thread safety: the selector is called concurrently from many handshakes and must be thread-safe.
        /// Build each <see cref="SslStreamCertificateContext"/> once per certificate and reuse it; building one
        /// per handshake is expensive. The property is read once at the start of each handshake, so it can be
        /// assigned or cleared at runtime; handshakes already in progress keep the value they read.
        /// Available on .NET 8 and later only.
        /// </summary>
        public Func<SslCertificateSelectionContext, CancellationToken, ValueTask<SslStreamCertificateContext>> CertificateSelector { get; set; } = null;

        /// <summary>
        /// Time in milliseconds <see cref="CertificateSelector"/> may take for one handshake before the handshake
        /// fails with a <see cref="TimeoutException"/>.
        /// Default 30000. Clamped to the range 100 (<see cref="MinCertificateSelectorTimeoutMs"/>) to 600000
        /// (<see cref="MaxCertificateSelectorTimeoutMs"/>). A selector that should fall back to the default
        /// certificate after a shorter wait should apply its own deadline and return null.
        /// Available on .NET 8 and later only.
        /// </summary>
        public int CertificateSelectorTimeoutMs
        {
            get
            {
                return _CertificateSelectorTimeoutMs;
            }
            set
            {
                if (value < MinCertificateSelectorTimeoutMs) value = MinCertificateSelectorTimeoutMs;
                if (value > MaxCertificateSelectorTimeoutMs) value = MaxCertificateSelectorTimeoutMs;
                _CertificateSelectorTimeoutMs = value;
            }
        }

        private int _CertificateSelectorTimeoutMs = 30000;
#endif

        private readonly object _Lock = new object();
        private X509Certificate2 _SslCertificate = null;
        private X509Certificate2Collection _SslCertificateChain = null;
        private bool _ChainFromPfx = false;

        /// <summary>
        /// SSL settings.
        /// </summary>
        public SslSettings()
        {
        }

        private void EnsurePfxLoaded()
        {
            if (_SslCertificate != null || string.IsNullOrEmpty(PfxCertificateFile)) return;

            lock (_Lock)
            {
                if (_SslCertificate != null || string.IsNullOrEmpty(PfxCertificateFile)) return;

                string password = string.IsNullOrEmpty(PfxCertificatePassword) ? null : PfxCertificatePassword;

#if NET9_0_OR_GREATER
                X509Certificate2Collection all = X509CertificateLoader.LoadPkcs12CollectionFromFile(PfxCertificateFile, password);
#else
                X509Certificate2Collection all = new X509Certificate2Collection();
                all.Import(File.ReadAllBytes(PfxCertificateFile), password, X509KeyStorageFlags.DefaultKeySet);
#endif

                X509Certificate2 leaf = null;
                foreach (X509Certificate2 certificate in all)
                {
                    if (certificate.HasPrivateKey)
                    {
                        leaf = certificate;
                        break;
                    }
                }

                if (leaf == null && all.Count > 0) leaf = all[0];
                if (leaf == null) return;

                X509Certificate2Collection intermediates = CertificateChainUtilities.SelectIntermediates(leaf, all);
                bool useIntermediates = _SslCertificateChain == null && intermediates.Count > 0;

                // Dispose what the file held but will not be used: roots, and the chain if the caller set one.
                foreach (X509Certificate2 certificate in all)
                {
                    if (ReferenceEquals(certificate, leaf)) continue;
                    if (useIntermediates && intermediates.Contains(certificate)) continue;
                    certificate.Dispose();
                }

                if (useIntermediates)
                {
                    _SslCertificateChain = intermediates;
                    _ChainFromPfx = true;
                }

                _SslCertificate = leaf;
            }
        }
    }
}
