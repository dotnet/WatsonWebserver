namespace Test.Aot
{
    using System;
    using System.Net;
    using System.Net.Http;
    using System.Net.Security;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// Serves a leaf issued through an intermediate CA, with the intermediate in
    /// <c>Settings.Ssl.SslCertificateChain</c>, and verifies that a client trusting only the root receives the
    /// intermediate and builds the chain.
    /// </summary>
    public static class AotTlsChainCheck
    {
        #region Public-Methods

        /// <summary>
        /// Run the check over TLS with the given HTTP version.
        /// </summary>
        /// <param name="port">Free loopback port.</param>
        /// <param name="version">HTTP version (1.1 or 2.0).</param>
        /// <returns>Null on success, otherwise a description of the failure.</returns>
        public static async Task<string> RunAsync(int port, Version version)
        {
            if (version == null) throw new ArgumentNullException(nameof(version));

            DateTimeOffset notBefore = DateTimeOffset.UtcNow.AddDays(-1);
            DateTimeOffset notAfter = DateTimeOffset.UtcNow.AddDays(7);

            using (ECDsa rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            using (ECDsa intermediateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            using (ECDsa leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            {
                CertificateRequest rootRequest = new CertificateRequest("CN=Watson AOT Root", rootKey, HashAlgorithmName.SHA256);
                rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
                rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));

                CertificateRequest intermediateRequest = new CertificateRequest("CN=Watson AOT Intermediate", intermediateKey, HashAlgorithmName.SHA256);
                intermediateRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
                intermediateRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));

                CertificateRequest leafRequest = new CertificateRequest("CN=localhost", leafKey, HashAlgorithmName.SHA256);
                SubjectAlternativeNameBuilder san = new SubjectAlternativeNameBuilder();
                san.AddDnsName("localhost");
                san.AddIpAddress(IPAddress.Loopback);
                OidCollection eku = new OidCollection();
                eku.Add(new Oid("1.3.6.1.5.5.7.3.1"));
                leafRequest.CertificateExtensions.Add(san.Build());
                leafRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
                leafRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
                leafRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(eku, false));

                using (X509Certificate2 root = rootRequest.CreateSelfSigned(notBefore, notAfter.AddDays(1)))
                using (X509Certificate2 intermediatePublic = intermediateRequest.Create(root, notBefore, notAfter.AddHours(12), new byte[] { 0x01, 0x02 }))
                using (X509Certificate2 intermediate = intermediatePublic.CopyWithPrivateKey(intermediateKey))
                using (X509Certificate2 leafPublic = leafRequest.Create(intermediate, notBefore, notAfter, new byte[] { 0x03, 0x04 }))
                using (X509Certificate2 leafWithKey = leafPublic.CopyWithPrivateKey(leafKey))
                using (X509Certificate2 leaf = LoadPkcs12(leafWithKey.Export(X509ContentType.Pfx)))
                {
                    WebserverSettings settings = new WebserverSettings("127.0.0.1", port, true);
                    settings.Ssl.SslCertificate = leaf;
                    settings.Ssl.SslCertificateChain = new X509Certificate2Collection(intermediatePublic);
                    settings.Protocols.EnableHttp2 = version == HttpVersion.Version20;

                    using (Webserver server = new Webserver(settings, DefaultRouteAsync))
                    {
                        server.Start();
                        await Task.Delay(250).ConfigureAwait(false);

                        try
                        {
                            string intermediateThumbprint = intermediatePublic.Thumbprint;
                            bool sentIntermediate = false;
                            bool chainBuilds = false;
                            string status = String.Empty;

                            SocketsHttpHandler handler = new SocketsHttpHandler();
                            handler.SslOptions.RemoteCertificateValidationCallback = (object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors errors) =>
                            {
                                X509Certificate2 presented = certificate as X509Certificate2;
                                if (presented == null || chain == null) return true;

                                foreach (X509Certificate2 extra in chain.ChainPolicy.ExtraStore)
                                {
                                    if (String.Equals(extra.Thumbprint, intermediateThumbprint, StringComparison.OrdinalIgnoreCase)) sentIntermediate = true;
                                }

                                using (X509Chain verify = new X509Chain())
                                {
                                    verify.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                                    verify.ChainPolicy.CustomTrustStore.Add(root);
                                    verify.ChainPolicy.ExtraStore.AddRange(chain.ChainPolicy.ExtraStore);
                                    verify.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                                    verify.ChainPolicy.DisableCertificateDownloads = true;
                                    chainBuilds = verify.Build(presented);
                                    foreach (X509ChainStatus s in verify.ChainStatus) status += s.Status.ToString() + " ";
                                }

                                return true;
                            };

                            using (HttpClient client = new HttpClient(handler))
                            {
                                client.DefaultRequestVersion = version;
                                client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
                                client.Timeout = TimeSpan.FromSeconds(10);

                                using (HttpResponseMessage response = await client.GetAsync("https://127.0.0.1:" + port + "/").ConfigureAwait(false))
                                {
                                    if (response.StatusCode != HttpStatusCode.OK || response.Version != version)
                                    {
                                        return "Status " + (int)response.StatusCode + ", HTTP/" + response.Version;
                                    }
                                }
                            }

                            if (!sentIntermediate) return "The server did not send the intermediate.";
                            if (!chainBuilds) return "The chain did not build from the root: " + status;
                            return null;
                        }
                        finally
                        {
                            server.Stop();
                        }
                    }
                }
            }
        }

        #endregion

        #region Private-Methods

        private static async Task DefaultRouteAsync(HttpContextBase ctx)
        {
            ctx.Response.StatusCode = 200;
            await ctx.Response.Send("tls", ctx.Token).ConfigureAwait(false);
        }

        private static X509Certificate2 LoadPkcs12(byte[] data)
        {
#if NET10_0_OR_GREATER
            return X509CertificateLoader.LoadPkcs12(data, null);
#else
            return new X509Certificate2(data, (string)null);
#endif
        }

        #endregion
    }
}
