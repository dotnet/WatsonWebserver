namespace WatsonWebserver.Core.Settings
{
    using System;
    using System.Security.Cryptography.X509Certificates;

    /// <summary>
    /// Helpers for selecting the certificates a TLS server sends after its leaf.
    /// </summary>
    internal static class CertificateChainUtilities
    {
        /// <summary>
        /// Determine whether a certificate is self-issued (subject equals issuer), as a root CA or a
        /// self-signed leaf is. Such certificates are never sent as part of a server's chain.
        /// </summary>
        /// <param name="certificate">Certificate.</param>
        /// <returns>True if self-issued.</returns>
        internal static bool IsSelfIssued(X509Certificate2 certificate)
        {
            if (certificate == null) throw new ArgumentNullException(nameof(certificate));

            byte[] subject = certificate.SubjectName.RawData;
            byte[] issuer = certificate.IssuerName.RawData;
            if (subject.Length != issuer.Length) return false;

            for (int i = 0; i < subject.Length; i++)
            {
                if (subject[i] != issuer[i]) return false;
            }

            return true;
        }

        /// <summary>
        /// Determine whether two certificates are the same certificate.
        /// </summary>
        /// <param name="a">First certificate.</param>
        /// <param name="b">Second certificate.</param>
        /// <returns>True if both are non-null and have the same thumbprint.</returns>
        internal static bool IsSameCertificate(X509Certificate2 a, X509Certificate2 b)
        {
            if (a == null || b == null) return false;
            if (ReferenceEquals(a, b)) return true;
            return String.Equals(a.Thumbprint, b.Thumbprint, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Select the certificates to send after a leaf: every certificate in the candidates that is not
        /// null, not the leaf, not self-issued, and not already selected, in the original order.
        /// </summary>
        /// <param name="leaf">Leaf certificate.</param>
        /// <param name="candidates">Candidate certificates; may be null.</param>
        /// <returns>Selected certificates; empty when none qualify.</returns>
        internal static X509Certificate2Collection SelectIntermediates(X509Certificate2 leaf, X509Certificate2Collection candidates)
        {
            X509Certificate2Collection ret = new X509Certificate2Collection();
            if (candidates == null) return ret;

            foreach (X509Certificate2 candidate in candidates)
            {
                if (candidate == null) continue;
                if (IsSameCertificate(candidate, leaf)) continue;
                if (IsSelfIssued(candidate)) continue;

                bool duplicate = false;
                foreach (X509Certificate2 selected in ret)
                {
                    if (IsSameCertificate(selected, candidate))
                    {
                        duplicate = true;
                        break;
                    }
                }

                if (!duplicate) ret.Add(candidate);
            }

            return ret;
        }
    }
}
