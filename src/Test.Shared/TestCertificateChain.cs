namespace Test.Shared
{
    using System;
    using System.Net;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;

    /// <summary>
    /// An in-memory root CA, intermediate CA, and loopback leaf certificate, issued in that order, for
    /// TLS chain tests. Only the leaf carries a private key usable by a server.
    /// </summary>
    public sealed class TestCertificateChain : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Self-signed root CA certificate (public part only).
        /// </summary>
        public X509Certificate2 Root
        {
            get
            {
                return _Root;
            }
        }

        /// <summary>
        /// Intermediate CA certificate issued by <see cref="Root"/> (public part only).
        /// </summary>
        public X509Certificate2 Intermediate
        {
            get
            {
                return _Intermediate;
            }
        }

        /// <summary>
        /// Leaf certificate for localhost and the loopback addresses, issued by <see cref="Intermediate"/>,
        /// with its private key.
        /// </summary>
        public X509Certificate2 Leaf
        {
            get
            {
                return _Leaf;
            }
        }

        #endregion

        #region Private-Members

        private X509Certificate2 _Root = null;
        private X509Certificate2 _Intermediate = null;
        private X509Certificate2 _Leaf = null;

        #endregion

        #region Constructors-and-Factories

        private TestCertificateChain()
        {
        }

        /// <summary>
        /// Create a new root, intermediate, and leaf. Names carry a random suffix so separate chains never
        /// share a subject.
        /// </summary>
        /// <param name="label">Short label included in the CA names.</param>
        /// <returns>Certificate chain.</returns>
        public static TestCertificateChain Create(string label)
        {
            if (String.IsNullOrEmpty(label)) throw new ArgumentNullException(nameof(label));

            string suffix = label + " " + Guid.NewGuid().ToString("N").Substring(0, 8);
            DateTimeOffset notBefore = DateTimeOffset.UtcNow.AddDays(-2);
            DateTimeOffset notAfter = DateTimeOffset.UtcNow.AddDays(30);
            TestCertificateChain ret = new TestCertificateChain();

            using (ECDsa rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            using (ECDsa intermediateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            using (RSA leafKey = RSA.Create(2048))
            {
                CertificateRequest rootRequest = new CertificateRequest("CN=Watson Test Root " + suffix, rootKey, HashAlgorithmName.SHA256);
                rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
                rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
                X509SubjectKeyIdentifierExtension rootSki = new X509SubjectKeyIdentifierExtension(rootRequest.PublicKey, false);
                rootRequest.CertificateExtensions.Add(rootSki);

                using (X509Certificate2 rootWithKey = rootRequest.CreateSelfSigned(notBefore, notAfter.AddDays(1)))
                {
                    ret._Root = LoadPublic(rootWithKey.RawData);

                    CertificateRequest intermediateRequest = new CertificateRequest("CN=Watson Test Intermediate " + suffix, intermediateKey, HashAlgorithmName.SHA256);
                    intermediateRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
                    intermediateRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
                    X509SubjectKeyIdentifierExtension intermediateSki = new X509SubjectKeyIdentifierExtension(intermediateRequest.PublicKey, false);
                    intermediateRequest.CertificateExtensions.Add(intermediateSki);
                    intermediateRequest.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromSubjectKeyIdentifier(rootSki));

                    using (X509Certificate2 intermediate = intermediateRequest.Create(rootWithKey, notBefore, notAfter.AddHours(12), NewSerial()))
                    {
                        ret._Intermediate = LoadPublic(intermediate.RawData);

                        CertificateRequest leafRequest = new CertificateRequest("CN=localhost", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                        SubjectAlternativeNameBuilder san = new SubjectAlternativeNameBuilder();
                        san.AddDnsName("localhost");
                        san.AddIpAddress(IPAddress.Loopback);
                        san.AddIpAddress(IPAddress.IPv6Loopback);
                        OidCollection eku = new OidCollection();
                        eku.Add(new Oid("1.3.6.1.5.5.7.3.1"));

                        leafRequest.CertificateExtensions.Add(san.Build());
                        leafRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
                        leafRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
                        leafRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(eku, false));
                        leafRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(leafRequest.PublicKey, false));
                        leafRequest.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromSubjectKeyIdentifier(intermediateSki));

                        using (X509Certificate2 leaf = leafRequest.Create(intermediate.SubjectName, X509SignatureGenerator.CreateForECDsa(intermediateKey), notBefore, notAfter, NewSerial()))
                        using (X509Certificate2 leafWithKey = leaf.CopyWithPrivateKey(leafKey))
                        {
                            // Round-trip through PKCS#12 so the key is usable by SslStream on every platform.
                            ret._Leaf = LoadPkcs12(leafWithKey.Export(X509ContentType.Pfx), null);
                        }
                    }
                }
            }

            return ret;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Export a PKCS#12 file holding the leaf with its key, the intermediate, and optionally the root.
        /// </summary>
        /// <param name="password">Password, or null for none.</param>
        /// <param name="includeRoot">True to include the root certificate.</param>
        /// <returns>PKCS#12 bytes.</returns>
        public byte[] ExportPfx(string password, bool includeRoot)
        {
            X509Certificate2Collection collection = new X509Certificate2Collection();
            collection.Add(_Leaf);
            collection.Add(_Intermediate);
            if (includeRoot) collection.Add(_Root);
            return collection.Export(X509ContentType.Pfx, password);
        }

        /// <summary>
        /// Dispose the certificates.
        /// </summary>
        public void Dispose()
        {
            if (_Leaf != null) _Leaf.Dispose();
            if (_Intermediate != null) _Intermediate.Dispose();
            if (_Root != null) _Root.Dispose();
            _Leaf = null;
            _Intermediate = null;
            _Root = null;
        }

        #endregion

        #region Private-Methods

        private static byte[] NewSerial()
        {
            byte[] serial = new byte[16];
            RandomNumberGenerator.Fill(serial);
            serial[0] &= 0x7F;
            return serial;
        }

        private static X509Certificate2 LoadPublic(byte[] rawData)
        {
#if NET10_0_OR_GREATER
            return X509CertificateLoader.LoadCertificate(rawData);
#else
            return new X509Certificate2(rawData);
#endif
        }

        private static X509Certificate2 LoadPkcs12(byte[] data, string password)
        {
#if NET10_0_OR_GREATER
            return X509CertificateLoader.LoadPkcs12(data, password, X509KeyStorageFlags.Exportable);
#else
#pragma warning disable SYSLIB0057
            return new X509Certificate2(data, password, X509KeyStorageFlags.Exportable);
#pragma warning restore SYSLIB0057
#endif
        }

        #endregion
    }
}
