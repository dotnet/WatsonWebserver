# TLS bug: the server sends only the leaf certificate, never the intermediate chain

> **Resolved in Watson 8.0.1.** `Settings.Ssl.SslCertificateChain` was added and `PfxCertificateFile` now loads the file's intermediates. Both handshake paths use a cached `SslStreamCertificateContext` built through `ServerCertificateProvider`. Covered by the `TlsCertificateChain` suite and by `Test.Aot`. 8.0.0 was already on nuget.org when this landed, so the fix shipped as 8.0.1.

Reported from Switchboard v6.0.0 (automatic TLS with ACME / Let's Encrypt), 2026-12-05, against Watson
8.0.0 (commit `a91907a`, "cut 8.0.0", not yet on nuget.org).

## Summary

During the TLS handshake Watson sends only the server's own (leaf) certificate. It never sends the
intermediate CA certificates that link the leaf to a trusted root. Clients that do not already have the
intermediate, or that do not fetch it themselves through AIA, therefore cannot build a chain and reject the
connection.

This affects every certificate issued by a public CA through an intermediate. That includes Let's Encrypt
(E5–E9, R10–R14), ZeroSSL, Google Trust Services and DigiCert, and every private CA with an intermediate,
whether the certificate comes from `PfxCertificateFile` or is assigned to `SslCertificate` in code. It affects
both the TCP (HTTP/1.1 and HTTP/2) and QUIC (HTTP/3) listeners.

## Where

`src/WatsonWebserver/Webserver.cs`:

- About line 528, `BuildQuicConnectionOptionsAsync` (HTTP/3):
  ```csharp
  authenticationOptions.ServerCertificate = Settings.Ssl.SslCertificate;
  ```
- About line 672, in the TCP accept path, before `sslStream.AuthenticateAsServerAsync` (HTTP/1.1 and HTTP/2):
  ```csharp
  authenticationOptions.ServerCertificate = Settings.Ssl.SslCertificate;
  ```

`SslServerAuthenticationOptions.ServerCertificate` gives `SslStream` and `QuicListener` one certificate.
.NET then tries to build the chain to send from the **operating system's** certificate stores:

- **macOS:** it never sends intermediates found this way. In practice only the leaf goes out, even when the
  intermediate is in the user's keychain or the `CurrentUser\CA` store.
- **Linux:** it sends intermediates only if they are in the `CurrentUser\CA` (or machine) store of the process
  user. A fresh container has none.
- **Windows:** it uses the machine and user intermediate stores. Delivery is more often right, but it depends
  on what happens to be installed.

On every platform the intermediates that came **with** the certificate are ignored. That covers the
intermediates in the PFX file, and the rest of the PEM chain an ACME service returns.

`src/WatsonWebserver/Core/Settings/SslSettings.cs` makes this worse for PFX users.
`X509CertificateLoader.LoadPkcs12FromFile(...)` returns only the certificate that has the private key. The
other certificates in the PFX are discarded, so a correctly built `fullchain.pfx` still serves only the leaf.

## Impact seen in Switchboard

Switchboard gets certificates from an ACME service: Pebble in tests, Let's Encrypt in production. It
assembles the PKCS#12 with the full chain and assigns the leaf to `Settings.Ssl.SslCertificate`. Watson reads
that property on each handshake, which Switchboard relies on to hot-swap renewed certificates. Please keep that
behavior.

Evidence (macOS, Pebble 2.10.3 issuing through "Pebble Intermediate CA"):

```
$ openssl s_client -connect 127.0.0.1:<port> -servername a.test -showcerts </dev/null
...
Certificate chain
 0 s:CN = a.test
   i:CN = Pebble Intermediate CA <random suffix>
---
```

Only one certificate is listed, with no `1 s:CN = Pebble Intermediate CA ...` entry. A .NET client whose
`CustomTrustStore` holds only the Pebble **root** fails with `PartialChain` / `RemoteCertificateChainErrors`.
The same client succeeds when the intermediate is supplied out of band.

Switchboard's workaround, adding the intermediates to `X509Store(StoreName.CertificateAuthority,
StoreLocation.CurrentUser)` before assigning the certificate, has no effect on macOS. It is only expected to
help on Linux.

Failing Switchboard tests (`src/Test.Shared/Suites/V6AcmeSuites.cs`, suite `V6Int_Acme`):

- `IssueAndServe`: "A certificate for both host names is issued by Pebble, served over TLS with its chain,
  and proxies". The assertion "chain verifies" fails.
- `AdoptsAndFollowsHosts`: "A certificate renewed by another instance is adopted, and adding an endpoint
  host reissues for it". The assertion "valid chain" fails.

All 2569 other Switchboard tests pass.

## Expected behavior

The server sends the leaf followed by its intermediates, leaf first, without the root. That is what nginx
sends with `ssl_certificate fullchain.pem` and what Kestrel sends. It should work the same on Windows, Linux
and macOS, without touching the OS certificate stores, and for both TCP and QUIC.

## Suggested fix

.NET has the right API for this: `SslStreamCertificateContext.Create(X509Certificate2 target,
X509Certificate2Collection? additionalCertificates, bool offline = false, SslCertificateTrust? trust = null)`,
assigned to `SslServerAuthenticationOptions.ServerCertificateContext` instead of `ServerCertificate`. Kestrel
does the same. It also caches OCSP state and saves rebuilding the chain on every handshake.

1. In `SslSettings`, add an optional chain:
   ```csharp
   /// <summary>
   /// Intermediate CA certificates sent with SslCertificate during the handshake, leaf excluded.
   /// Null or empty: none are sent beyond what the operating system adds. Read on each new connection,
   /// so it can be replaced together with SslCertificate at runtime.
   /// </summary>
   public X509Certificate2Collection SslCertificateChain { get; set; } = null;
   ```
   Alternatively, or as well, expose `SslStreamCertificateContext CertificateContext { get; set; }` for
   callers who want full control. If set, it would take precedence over `SslCertificate` and the chain.

2. When the PFX is loaded from `PfxCertificateFile`, load the **whole** collection with
   `X509CertificateLoader.LoadPkcs12CollectionFromFile` (NET9+), or `X509Certificate2Collection.Import` on
   older targets. Use the certificate that has the private key as `SslCertificate`, and fill
   `SslCertificateChain` with the other non-self-signed certificates, unless the caller already set the chain.

3. In both handshake paths (TCP about line 672, QUIC about line 528), build the context from the current values:
   ```csharp
   authenticationOptions.ServerCertificateContext = GetCertificateContext();
   ```
   Cache the context, keyed on the identity of `SslCertificate` (reference or thumbprint) and of the
   chain, and rebuild it only when either changes. That keeps hot-swapping working: Switchboard assigns a new
   `SslCertificate`, and the chain if there is one, and the next handshake must use them. A simple version:
   ```csharp
   private readonly object _CertContextLock = new object();
   private X509Certificate2 _CertContextLeaf = null;
   private X509Certificate2Collection _CertContextChain = null;
   private SslStreamCertificateContext _CertContext = null;

   private SslStreamCertificateContext GetCertificateContext()
   {
       X509Certificate2 leaf = Settings.Ssl.SslCertificate;
       X509Certificate2Collection chain = Settings.Ssl.SslCertificateChain;
       lock (_CertContextLock)
       {
           if (_CertContext == null || !ReferenceEquals(leaf, _CertContextLeaf) || !ReferenceEquals(chain, _CertContextChain))
           {
               _CertContext = SslStreamCertificateContext.Create(leaf, chain, offline: true);
               _CertContextLeaf = leaf;
               _CertContextChain = chain;
           }
           return _CertContext;
       }
   }
   ```
   `offline: true` stops the handshake path from fetching missing intermediates over the network through AIA.
   `ServerCertificateContext` exists from .NET 5. Older target frameworks, if any are still built, can keep
   `ServerCertificate`.

4. Keep `ServerCertificate` behavior when no chain is configured and the PFX has no extra certificates, so
   nothing changes for self-signed users.

## Tests to add in Watson

- Build a root, an intermediate and a leaf in memory with `CertificateRequest`. Start the server with
  `SslCertificate = leaf` and `SslCertificateChain = { intermediate }`. Connect with an `SslStream` client
  whose `RemoteCertificateValidationCallback` builds an `X509Chain` with
  `ChainPolicy.TrustMode = CustomRootTrust`, `CustomTrustStore = { root }`, and **no** `ExtraStore`. Assert
  the chain builds. Also assert the server sent two certificates: on .NET 8+, inspect `chain.ChainPolicy.ExtraStore`
  in the callback, or count the certificates with `openssl s_client` in an interop test. Run this over TCP
  (HTTP/1.1 and HTTP/2) and, where QUIC is available, HTTP/3.
- The same with a PFX holding leaf, intermediate and key, loaded through `PfxCertificateFile`.
- Hot swap: serve chain A, replace `SslCertificate` and `SslCertificateChain` with chain B, open a new
  connection, and assert chain B is served. Connections already open keep A.
- No chain configured, self-signed leaf: the handshake behaves as it does today.

## Docs

Document `SslCertificateChain`, and that PFX intermediates are now sent, in `WEBSERVER_SETTINGS.md`, the
README and the CHANGELOG. 8.0.0 is not on nuget.org yet, so this can go into 8.0.0 or into 8.0.1. Whoever
publishes decides.

## What Switchboard will do once this lands

`AcmeCertificateService.Apply` will set `Settings.Ssl.SslCertificateChain` to the intermediates from the ACME
PEM chain together with `SslCertificate`. It will drop the OS-store workaround (`InstallIntermediates`).
Switchboard's own `PfxCertificateFile` users will benefit automatically. The two failing assertions above
should then pass on macOS and Linux.

## Update (same day): real Let's Encrypt staging behaves differently

After writing this report I ran Switchboard live on macOS against **Let's Encrypt staging**. Port 80 and
port 443 were forwarded to the Mac. The test used the same Watson 8.0.0 and the same Switchboard code
(`SslCertificate` = a PKCS#12 holding the leaf, its key, and the chain from the ACME service).

- `openssl s_client -showcerts` listed **four** certificates. The leaf came first, then
  "(STAGING) Baloney Bulgur YE2", then the cross-signed "Yearning Yucca Root YE" and "Bogus Broccoli X2".
  These are the certificates in the PEM chain Let's Encrypt returned.
- `curl --cacert <staging root "Pretend Pear X1" only>` accepted the connection, so the chain validates.
- None of those intermediates are in any keychain or in .NET's X509 stores, and the leaf has no AIA URL to
  fetch them from. The likely source is the PKCS#12 itself: on macOS, .NET imports it into a temporary
  keychain, where chain building can find them. This is not confirmed.

The Pebble test still shows the leaf alone, with no extra certificates sent, against the same code on the
same machine. What makes Pebble's chain different was not established. Possible causes are a property of
Pebble's intermediate (validity period, key type, constraints) or that Pebble returns a two-certificate
chain without a cross-sign.

**What this changes:** the bug is real but narrower than reported above. Today the intermediates sent
depend on what the platform's chain building happens to find. Sometimes that is the whole PEM chain (LE
staging on macOS), and sometimes nothing (Pebble on macOS, and likely any container whose stores are
empty). The proposed fix still applies and is still the right one: send the chain you were given
explicitly with `SslStreamCertificateContext.Create(leaf, chain, offline: true)`. Its severity for public
Let's Encrypt certificates on macOS is lower than this report first said. Please use a Pebble-like chain
(a two-level CA built in memory, which the suggested tests already do) to reproduce it, not a public CA.
