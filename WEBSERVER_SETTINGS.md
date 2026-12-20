# WebserverSettings

`WebserverSettings` is the primary configuration object for Watson 7. It controls host binding, protocol enablement, I/O behavior, TLS, default headers, access control, debug logging, Alt-Svc, and API-route timeouts.

Source of truth:

- `src/WatsonWebserver/Core/WebserverSettings.cs`
- `src/WatsonWebserver/Core/Settings/ProtocolSettings.cs`
- `src/WatsonWebserver/Core/Settings/AltSvcSettings.cs`
- `src/WatsonWebserver/Core/Settings/TimeoutSettings.cs`
- `src/WatsonWebserver/Core/Settings/*`

## Basic Usage

```csharp
using WatsonWebserver;
using WatsonWebserver.Core;

WebserverSettings settings = new WebserverSettings("127.0.0.1", 9000, false);

settings.Protocols.EnableHttp1 = true;
settings.Protocols.EnableHttp2 = false;
settings.Protocols.EnableHttp3 = false;

Webserver server = new Webserver(settings, DefaultRoute);
```

## Top-Level Properties

### `Hostname`

The hostname or bind target Watson should listen on.

Default:

- `"localhost"`

Validation:

- throws if set to `null` or empty

Notes:

- `"*"` and `"+"` force `UseMachineHostname = true`
- the constructor normalizes `"::"` to `"[::]"`

### `Port`

The TCP port to listen on.

Default:

- `8000`

Validation:

- throws if less than `0`

Practical note:

- use normal TCP port ranges; `0` is not rejected by the property, but typical consumer code should use an explicit port

### `Prefix`

Computed property returning:

- `http://[hostname]:[port]/`
- or `https://[hostname]:[port]/` when `Ssl.Enable` is `true`

This is derived from `Hostname`, `Port`, and `Ssl.Enable`.

### `Protocols`

Nested `ProtocolSettings` controlling HTTP/1.1, HTTP/2, and HTTP/3 behavior.

Default:

- non-null `ProtocolSettings` instance

Validation:

- throws if set to `null`

### `AltSvc`

Nested `AltSvcSettings` controlling HTTP/3 advertisement.

Default:

- non-null `AltSvcSettings` instance

Validation:

- throws if set to `null`

### `IO`

Nested `IOSettings` controlling stream buffer sizing, body/header limits, keep-alive, and HTTP/1.1-specific pooling/caching.

Default:

- non-null `IOSettings` instance

Validation:

- throws if set to `null`

### `Ssl`

Nested `SslSettings` controlling TLS enablement, the server certificate and its intermediate chain, and certificate loading.

Default:

- non-null `SslSettings` instance

Validation:

- throws if set to `null`

### `Headers`

Nested `HeaderSettings` controlling default response headers.

Default:

- non-null `HeaderSettings` instance

Validation:

- throws if set to `null`

### `AccessControl`

`AccessControlManager` controlling default permit/deny behavior and allow/deny matchers.

Default:

- `DefaultPermit`

Validation:

- throws if set to `null`

### `Debug`

Nested `DebugSettings` controlling debug logging categories.

Default:

- non-null `DebugSettings` instance

Validation:

- throws if set to `null`

### `Timeout`

Nested `TimeoutSettings` controlling API-route request timeouts.

Default:

- non-null `TimeoutSettings` instance

Validation:

- throws if set to `null`

### `Telemetry`

Nested `TelemetrySettings` controlling metric and trace emission, forwarded-header client-address resolution, and the optional in-process Prometheus scrape endpoint. See [TelemetrySettings](#telemetrysettings).

Default:

- non-null `TelemetrySettings` instance

Validation:

- throws if set to `null`

### `UseMachineHostname`

Retained for compatibility. Before 8.0.0 it chose the value of the default `Host` response header; that header is no longer sent, so this setting does not change responses.

Default:

- `false`

Special behavior:

- if `Hostname` is `"*"` or `"+"`, this behaves as `true` regardless of the assigned value

## Constructor

### `new WebserverSettings()`

Creates a settings object with the built-in defaults.

### `new WebserverSettings(string hostname, int port, bool ssl = false)`

Common convenience constructor.

Behavior:

- null or empty `hostname` becomes `"localhost"`
- `port < 0` throws
- `"::"` becomes `"[::]"`
- `Ssl.Enable` is set from `ssl`

## ProtocolSettings

File:

- `src/WatsonWebserver/Core/Settings/ProtocolSettings.cs`

### `EnableHttp1`

Default:

- `true`

### `EnableHttp2`

Default:

- `false`

### `EnableHttp3`

Default:

- `false`

### `EnableHttp2Cleartext`

Enables h2c prior-knowledge mode.

Default:

- `false`

Important:

- this is explicit opt-in
- Watson validates unsupported combinations at startup

### `StreamRequestBodies`

Streams HTTP/2 and HTTP/3 request bodies to the handler instead of buffering them. Added in 8.0.0.

Default:

- `false` (the whole body is buffered before the handler runs)

When `true`:

- the handler runs as soon as the request headers arrive
- `Request.Data` is a forward-only stream fed as DATA arrives; `ReadChunk()`, `ReadBodyAsync()`, `DataAsBytes`, and `DataAsString` read from it
- `Request.ContentLength` is the declared `content-length`, or `0` when none was declared
- request trailers are available after the body has been read to the end
- HTTP/2 stream-level flow-control credit is returned only as the handler reads, and HTTP/3 relies on QUIC flow control, so unread data slows the client instead of growing server memory
- a body that does not match its `content-length` resets the stream (`PROTOCOL_ERROR` / `H3_MESSAGE_ERROR`); a body over `IO.MaxRequestBodySize` resets it with `CANCEL` / `H3_REQUEST_CANCELLED`; either way the pending read fails
- if the response completes before the body has been read, Watson sends `RST_STREAM(NO_ERROR)` (HTTP/2) or `STOP_SENDING(H3_NO_ERROR)` (HTTP/3)

HTTP/1.1 is not affected.

### `MaxConcurrentStreams`

Maximum concurrent streams per connection.

Default:

- `100`

Validation:

- throws if less than `1`

Backed by:

- `Protocols.Http2.MaxConcurrentStreams`

### `Http2`

Nested `Http2Settings`.

Validation:

- throws if set to `null`

### `Http3`

Nested `Http3Settings`.

Validation:

- throws if set to `null`

### `IdleTimeoutMs`

Idle connection timeout in milliseconds.

Default:

- `120000`

Validation:

- throws if less than `1000`

## Http2Settings

File:

- `src/WatsonWebserver/Core/Http2/Http2Settings.cs`

### `HeaderTableSize`

HPACK dynamic table size.

Default:

- `Http2Constants.DefaultHeaderTableSize`

### `EnablePush`

Default:

- `false`

### `MaxConcurrentStreams`

Default:

- `100`

### `InitialWindowSize`

Default:

- `Http2Constants.DefaultInitialWindowSize`

Validation:

- throws if less than `0`
- throws if greater than `Http2Constants.MaxInitialWindowSize`

### `MaxFrameSize`

Default:

- `Http2Constants.DefaultMaxFrameSize`

Validation:

- throws if outside the HTTP/2 min/max frame size bounds

### `MaxHeaderListSize`

Default:

- `Http2Constants.DefaultMaxHeaderListSize`

## Http3Settings

File:

- `src/WatsonWebserver/Core/Http3/Http3Settings.cs`

### `MaxFieldSectionSize`

Largest request header section accepted, advertised as `SETTINGS_MAX_FIELD_SECTION_SIZE`.

Default:

- `0`: no advertised limit. The setting is not sent (RFC 9114 section 7.2.4.1) and Watson bounds header sections by `IO.MaxIncomingHeadersSize` instead

Validation:

- throws if less than `0`

### `QpackMaxTableCapacity`

Default:

- `0`

Validation:

- throws if less than `0`

### `QpackBlockedStreams`

Default:

- `0`

Validation:

- throws if less than `0`

### `EnableDatagram`

Whether RFC 9220 datagrams are advertised.

Default:

- `false`

## AltSvcSettings

File:

- `src/WatsonWebserver/Core/Settings/AltSvcSettings.cs`

### `Enabled`

Default:

- `false`

Important:

- only meaningful when HTTP/3 is enabled and usable

### `Authority`

Optional advertised authority override.

Default:

- `null`

### `Port`

Advertised Alt-Svc port.

Default:

- `0`

Meaning:

- `0` means use the primary server port

Validation:

- throws if less than `0`
- throws if greater than `65535`

### `Http3Alpn`

Default:

- `"h3"`

### `MaxAgeSeconds`

Default:

- `86400`

Validation:

- throws if less than `0`

## IOSettings

File:

- `src/WatsonWebserver/Core/Settings/IOSettings.cs`

### `Http1`

Nested `Http1IOSettings`.

Validation:

- throws if set to `null`

### `StreamBufferSize`

Default:

- `65536`

Validation:

- throws if less than `1`

### `MaxRequests`

Maximum concurrent requests.

Default:

- `1024`

Validation:

- throws if less than `1`

### `ReadTimeoutMs`

Inbound socket read timeout in milliseconds.

Default:

- `10000`

Validation:

- throws if less than `1`

### `MaxIncomingHeadersSize`

Maximum incoming header size in bytes.

Default:

- `65536`

Validation:

- throws if less than `1`

### `EnableKeepAlive`

Default:

- `false`

When on, the connection stays open for the next request once the request body was read completely, by any accessor. If a handler leaves part of the
body unread, or starts its response before reading the body, the response says `Connection: close` and the connection is closed.

### `MaxRequestBodySize`

Maximum request body size in bytes.

Default:

- `0`

Meaning:

- `0` or less disables this check

Note:

- enforced against declared request body sizes before reading

### `MaxHeaderCount`

Maximum number of request headers.

Default:

- `64`

Meaning:

- `0` or less disables this check

## Http1IOSettings

File:

- `src/WatsonWebserver/Core/Settings/Http1IOSettings.cs`

These settings exist to control HTTP/1.1-specific retention and cache behavior without cluttering `Settings.IO`.

### `PoolMaxRetainedPerType`

Maximum retained pooled objects per HTTP/1.1 pooled type.

Default:

- `256`

Clamp:

- minimum `0`
- maximum `4096`

Meaning:

- `0` disables HTTP/1.1 pooled retention

### `ResponseHeaderTemplateCacheSize`

Maximum cached HTTP/1.1 response-header template entries.

Default:

- `256`

Clamp:

- minimum `0`
- maximum `2048`

Meaning:

- `0` disables the cache

### `StatusLineCacheSize`

Maximum cached HTTP/1.1 status-line entries.

Default:

- `64`

Clamp:

- minimum `0`
- maximum `256`

Meaning:

- `0` disables the cache

## SslSettings

File:

- `src/WatsonWebserver/Core/Settings/SslSettings.cs`

### `Enable`

Default:

- `false`

### `SslCertificate`

Directly assigned `X509Certificate2`, with its private key.

Behavior:

- if not explicitly set, Watson attempts to load from `PfxCertificateFile`
- loading occurs lazily when the property is accessed
- when loaded from a PFX file, the certificate in the file that has a private key is used, and the file's other non-self-signed certificates fill `SslCertificateChain` unless it is already set
- read on each new connection, so it can be replaced at runtime; connections already open keep their certificate
- assigning it clears a `SslCertificateChain` that was loaded from the PFX file (those intermediates belong to the old certificate); a chain the caller assigned is kept

### `SslCertificateChain`

Intermediate CA certificates (`X509Certificate2Collection`) sent after `SslCertificate` during the TLS handshake, ordered from the certificate that issued the leaf toward the root.

Default:

- `null`

Behavior:

- sent on HTTP/1.1, HTTP/2, and HTTP/3, leaf first and root omitted, as nginx and Kestrel do
- the leaf and any self-signed (root) certificates in the collection are skipped, so a full chain such as an ACME `fullchain.pem` can be assigned as is
- null or empty: only the leaf is passed to the TLS stack, which adds intermediates only if it finds them in the operating system's certificate stores (usually none on macOS or in a fresh Linux container)
- filled from `PfxCertificateFile` when unset (see `SslCertificate`)
- read on each new connection; replace it together with `SslCertificate` to hot-swap a renewed certificate. Changing the contents of the assigned collection also takes effect on the next connection
- built into an `SslStreamCertificateContext` without network access, so no AIA or OCSP fetch happens during a handshake; the context is cached until the certificate or chain changes
- not sent on netstandard2.1, whose TLS stack cannot take a chain

Added in 8.0.1.

### `CertificateSelector`

Optional per-handshake certificate selection: `Func<SslCertificateSelectionContext, CancellationToken, ValueTask<SslStreamCertificateContext>>`. .NET 8 and later only.

Default:

- `null`: every handshake uses `SslCertificate` and `SslCertificateChain`, exactly as before, with no added work or allocation

Behavior:

- called once for each new TLS handshake on the TCP listener (HTTP/1.1 and HTTP/2) and the QUIC listener (HTTP/3), before the server certificate is chosen
- `SslCertificateSelectionContext` carries `ServerName` (the SNI name as received, empty when the client sent none, which clients do when connecting to an IP literal), `ClientHello`, `LocalEndPoint`, `RemoteEndPoint`, and `IsQuic`
- return a certificate context to serve it, with the intermediates it carries, for that handshake; return `null` to use `SslCertificate` and `SslCertificateChain`
- runs only when `Enable` is `true`. `SslCertificate` (or `PfxCertificateFile`) is still required: `Start` throws `WebserverConfigurationException` without it, because it is the certificate served when the selector returns `null`, including to clients that send no server name
- everything else about the handshake is unchanged: protocol versions, ALPN (`h2`, `http/1.1`, `h3`), and `MutuallyAuthenticate`
- may complete asynchronously (for example to obtain a certificate during the handshake); the handshake waits. On TCP Watson uses the `SslStream.AuthenticateAsServerAsync(ServerOptionsSelectionCallback, ...)` overload; on QUIC it runs inside `QuicListenerOptions.ConnectionOptionsCallback`
- the token it receives is canceled when the server stops or `CertificateSelectorTimeoutMs` passes
- a selector that throws, or does not finish in time, fails that handshake only; the exception (a `TimeoutException` for a timeout) is raised through `Events.ExceptionEncountered` and the listener keeps accepting connections
- thread safety: called concurrently from many handshakes, so it must be thread-safe. Build each `SslStreamCertificateContext` once per certificate and reuse it
- read once at the start of each handshake, so it can be assigned or cleared at runtime; connections already open keep their certificate

```csharp
SslStreamCertificateContext shop = SslStreamCertificateContext.Create(shopLeaf, shopIntermediates, offline: true);

settings.Ssl.SslCertificate = defaultLeaf;          // served when the selector returns null
settings.Ssl.CertificateSelector = (context, token) =>
{
    if (String.Equals(context.ServerName, "shop.example.com", StringComparison.OrdinalIgnoreCase))
        return new ValueTask<SslStreamCertificateContext>(shop);

    return new ValueTask<SslStreamCertificateContext>((SslStreamCertificateContext)null);
};
```

Added in 8.1.0.

### `CertificateSelectorTimeoutMs`

Time in milliseconds `CertificateSelector` may take for one handshake before that handshake fails with a `TimeoutException`. .NET 8 and later only.

Default:

- `30000`

Validation:

- clamped to `100` (`SslSettings.MinCertificateSelectorTimeoutMs`) through `600000` (`SslSettings.MaxCertificateSelectorTimeoutMs`)

Behavior:

- a selector that ignores its token is abandoned at the timeout, so the handshake never waits longer
- to serve the default certificate after a shorter wait instead of failing, apply your own deadline in the selector and return `null`

Added in 8.1.0.

### `PfxCertificateFile`

Default:

- `null`

### `PfxCertificatePassword`

Default:

- `null`

### `MutuallyAuthenticate`

Default:

- `false`

### `AcceptInvalidAcertificates`

Default:

- `true`

Note:

- the property name is currently spelled `AcceptInvalidAcertificates` in code

## HeaderSettings

File:

- `src/WatsonWebserver/Core/Settings/HeaderSettings.cs`

### `IncludeContentLength`

Default:

- `true`

### `DefaultHeaders`

Headers added to responses unless already set.

Default keys:

- `Access-Control-Allow-Origin: *`
- `Access-Control-Allow-Methods: OPTIONS, HEAD, GET, PUT, POST, DELETE, PATCH`
- `Access-Control-Allow-Headers: *`
- `Access-Control-Expose-Headers:`

Before 8.0.0 the defaults also included `Accept`, `Accept-Language`, `Accept-Charset`, `Cache-Control: no-cache`, `Connection: close`, and `Host`. The first three and `Host` are request fields with no meaning on a response, and `Cache-Control: no-cache` disabled caching of every response. To restore one, add it, for example `settings.Headers.DefaultHeaders["Cache-Control"] = "no-cache";`. `Connection` is always set by Watson's HTTP/1.1 keep-alive logic and is never sent on HTTP/2 or HTTP/3.

Setter behavior:

- assigning `null` restores the built-in defaults

Validation:

- startup throws `WebserverConfigurationException` if a name is not a valid HTTP token or a value contains CR, LF, or NUL

Protocol notes:

- HTTP/2 and HTTP/3 omit connection-specific fields (`Connection`, `Keep-Alive`, `Proxy-Connection`, `Transfer-Encoding`, `Upgrade`, `TE`) and trim leading and trailing whitespace from values

## DebugSettings

File:

- `src/WatsonWebserver/Core/Settings/DebugSettings.cs`

All debug flags default to `false`.

### `AccessControl`

Logs access-control behavior.

### `Routing`

Logs routing behavior.

### `Requests`

Logs request handling.

### `Responses`

Logs response handling.

Important:

- set `server.Events.Logger` if you want to receive debug output

## AccessControlManager

Files:

- `src/WatsonWebserver/Core/AccessControlManager.cs`
- `src/WatsonWebserver/Core/AccessControlMode.cs`

### `Mode`

Default:

- `AccessControlMode.DefaultPermit`

Modes:

- `DefaultPermit`: allow unless explicitly denied
- `DefaultDeny`: deny unless explicitly permitted

### `PermitList`

`IpMatcher.Matcher` used when `Mode` is `DefaultDeny`.

Setter behavior:

- assigning `null` replaces it with an empty matcher
- assigning a different matcher disposes the previous one, unless it is also the `DenyList`

### `DenyList`

`IpMatcher.Matcher` used when `Mode` is `DefaultPermit`.

Setter behavior:

- assigning `null` replaces it with an empty matcher
- assigning a different matcher disposes the previous one, unless it is also the `PermitList`

### Matcher ownership and disposal

Each `IpMatcher.Matcher` keeps a bounded match cache (4096 entries by default) that must be released with
`Dispose`. Watson owns the matchers assigned to it:

- `AccessControlManager`, `TelemetrySettings`, and `WebserverSettings` implement `IDisposable`
- replacing a matcher, an `AccessControl` manager, or a `Telemetry` settings object disposes the replaced instance
- disposing an owner disposes the matchers it holds, and `Webserver.Dispose` disposes its `Settings`
- a disposed matcher still matches correctly; it only stops caching
- avoid assigning one `Matcher` instance to more than one owner

Removing an entry with `Remove` clears the matcher's cache, so an address matched through the removed
network stops matching on the next request.

A denied request receives `403` with the default 403 page from `server.DefaultPages`.

### `Permit(string ip)`

Evaluates an IP address against the configured mode and matchers.

Validation:

- throws if `ip` is `null` or empty

## TimeoutSettings

File:

- `src/WatsonWebserver/Core/Settings/TimeoutSettings.cs`

### `DefaultTimeout`

Default:

- `TimeSpan.Zero`

Meaning:

- `TimeSpan.Zero` disables API-route request timeouts
- positive values enable timeout cancellation and 408 behavior on API routes

Validation:

- throws if less than `TimeSpan.Zero`

## Common Examples

### Basic HTTP/1.1 server

```csharp
WebserverSettings settings = new WebserverSettings("127.0.0.1", 8080);
settings.Protocols.EnableHttp1 = true;
settings.Protocols.EnableHttp2 = false;
settings.Protocols.EnableHttp3 = false;
```

### HTTP/2 over TLS

```csharp
WebserverSettings settings = new WebserverSettings("localhost", 8443, true);
settings.Ssl.PfxCertificateFile = "server.pfx";
settings.Ssl.PfxCertificatePassword = "password";
settings.Protocols.EnableHttp1 = true;
settings.Protocols.EnableHttp2 = true;
```

### HTTP/3 with Alt-Svc

```csharp
WebserverSettings settings = new WebserverSettings("localhost", 8443, true);
settings.Ssl.PfxCertificateFile = "server.pfx";
settings.Ssl.PfxCertificatePassword = "password";

settings.Protocols.EnableHttp1 = true;
settings.Protocols.EnableHttp2 = true;
settings.Protocols.EnableHttp3 = true;

settings.AltSvc.Enabled = true;
settings.AltSvc.Http3Alpn = "h3";
settings.AltSvc.MaxAgeSeconds = 86400;
```

### API-route timeout

```csharp
WebserverSettings settings = new WebserverSettings("127.0.0.1", 8080);
settings.Timeout.DefaultTimeout = TimeSpan.FromSeconds(30);
```

### HTTP/1.1 pool and cache tuning

```csharp
WebserverSettings settings = new WebserverSettings("127.0.0.1", 8080);
settings.IO.Http1.PoolMaxRetainedPerType = 256;
settings.IO.Http1.ResponseHeaderTemplateCacheSize = 256;
settings.IO.Http1.StatusLineCacheSize = 64;
```

### Default-deny access control

```csharp
WebserverSettings settings = new WebserverSettings("0.0.0.0", 8080);
settings.AccessControl.Mode = AccessControlMode.DefaultDeny;
settings.AccessControl.PermitList.Add("192.168.1.0", "255.255.255.0");
```

## TelemetrySettings

Controls the metrics and traces Watson emits and how the span resolves the client address. Watson
emits through a `Meter` and `ActivitySource` (both named `Watson` by default); a host subscribes by
name. Emission is a near-zero-cost no-op when nothing is listening.

### `Enable`

Master switch. When `false`, Watson skips all metric and trace emission before any tag work.

Default:

- `true`

### `MeterName`

Meter name a metrics host subscribes to. Treat as a stable contract.

Default:

- `Watson`

Validation:

- throws if set to `null` or empty

### `ActivitySourceName`

Activity source name a trace host subscribes to. Treat as a stable contract.

Default:

- `Watson`

Validation:

- throws if set to `null` or empty

### `EnableMetrics`

Enables the metric instruments.

Default:

- `true`

### `EnableTraces`

Enables the per-request `Server` span.

Default:

- `true`

### `PropagateContext`

Adopt an inbound W3C trace context (`traceparent`/`tracestate`) as the span's parent.

Default:

- `true`

### `CaptureRequestBodySize` / `CaptureResponseBodySize`

Record the request and response body-size metrics and span attributes.

Default:

- `true`

### `CaptureContentType`

Stamp the normalized request and response media type on the span.

Default:

- `true`

### `CaptureWebSocketMetrics`

Record WebSocket session and handshake metrics.

Default:

- `true`

### `RecordExceptionEvents`

Attach an `exception` span event on failure.

Default:

- `true`

### `TrustForwardedHeaders`

Resolve the span's `client.address` from a forwarded header instead of the raw socket peer. Leave off
on internet-facing listeners; enable only behind a known proxy declared in `TrustedProxies`. Affects
span attributes only, never a security decision.

Default:

- `false`

### `ForwardedForHeader`

Header carrying the client-chain IP list.

Default:

- `X-Forwarded-For`

Validation:

- throws if set to `null` or empty

### `ForwardedProtoHeader`

Header carrying the client-visible scheme, used to override `url.scheme` when the request is trusted.

Default:

- `X-Forwarded-Proto`

Validation:

- throws if set to `null` or empty

### `TrustedProxies`

`IpMatcher.Matcher` allow-list of proxies permitted to set forwarded headers. When empty, only the
nearest hop is trusted.

Default:

- empty `Matcher`

Setter behavior:

- assigning `null` replaces it with an empty matcher
- assigning a different matcher disposes the previous one (see [Matcher ownership and disposal](#matcher-ownership-and-disposal))

### `ForwardLimit`

Maximum trusted proxy hops to walk when resolving the client address.

Default:

- `1` (clamped to a minimum of `0`)

### `Prometheus`

Nested `TelemetryPrometheusSettings` for the optional in-process scrape endpoint. The endpoint is
served on the existing Watson listener, so it opens no additional port and cannot create a listener
port conflict.

- `Prometheus.Enable` — enable the endpoint. Default `false`.
- `Prometheus.Path` — path at which the endpoint is served. Default `/metrics`; always begins with `/`.

```csharp
WebserverSettings settings = new WebserverSettings("127.0.0.1", 8080);
settings.Telemetry.Prometheus.Enable = true;      // served at /metrics on the main listener
settings.Telemetry.TrustForwardedHeaders = true;  // resolve client.address behind a proxy
settings.Telemetry.TrustedProxies.Add("10.0.0.0", "255.0.0.0");
```

## Notes

- `WebserverSettings` is validated at startup; not every invalid protocol combination is rejected at property-assignment time
- HTTP/3 requires TLS and runtime QUIC support
- HTTP/2 cleartext requires explicit prior-knowledge enablement
- wildcard hosts (`*` and `+`) force `UseMachineHostname`
- `Watson` consumers configure `WebserverSettings` through the `Watson` package; the `WatsonWebserver.Core` namespace contains the shared settings types and abstractions
