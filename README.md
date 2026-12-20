![Watson](https://raw.githubusercontent.com/dotnet/WatsonWebserver/main/assets/watson.ico)

# Watson Webserver

Watson is a simple, fast, async C# web server for building REST APIs and HTTP services with a unified programming model across HTTP/1.1, HTTP/2, and HTTP/3.

| Package | NuGet Version | Downloads |
|---|---|---|
| Watson | [![NuGet Version](https://img.shields.io/nuget/v/Watson.svg?style=flat)](https://www.nuget.org/packages/Watson/) | [![NuGet](https://img.shields.io/nuget/dt/Watson.svg)](https://www.nuget.org/packages/Watson) |
| Watson.Clients | [![NuGet Version](https://img.shields.io/nuget/v/Watson.Clients.svg?style=flat)](https://www.nuget.org/packages/Watson.Clients/) | [![NuGet](https://img.shields.io/nuget/dt/Watson.Clients.svg)](https://www.nuget.org/packages/Watson.Clients) |

## .NET Foundation

This project is part of the [.NET Foundation](http://www.dotnetfoundation.org/projects).

## What's New In v8.1.2

- **Security fix: HTTP/1.1 request smuggling.** Trailer fields of a chunked body are read with it, and a `Transfer-Encoding` that does not end in `chunked` is refused with 400. Chunked bodies and the headers that say where a body ends are read strictly. Upgrade when Watson runs behind a proxy
- **`Stop()` closes open connections.** Keep-alive connections were still answered after `Stop()` or `Dispose()`. Requests that are being handled are finished first

## What's New In v8.1.1

- **Connections are reused after uploads.** Reading a request body through `ctx.Request.Data` no longer closes the HTTP/1.1 connection when the whole body was read. Pipelined requests no longer stall, and chunked request bodies are copied once instead of several times

## What's New In v8.1.0

- **Choose the certificate per handshake.** `Settings.Ssl.CertificateSelector` is called for each TLS handshake with the server name the client sent (SNI) and may complete asynchronously, so one listener can serve a certificate per host name and even obtain one during the handshake. Returning null keeps `SslCertificate` and `SslCertificateChain`; a selector that throws or exceeds `CertificateSelectorTimeoutMs` fails only that handshake. Works on HTTP/1.1, HTTP/2, and HTTP/3; see [Certificates per host name (SNI)](#certificates-per-host-name-sni)

## What's New In v8.0.4

- **Canceled requests no longer drop HTTP/2 connections.** When a client reset one stream, the server could close the whole connection, failing every other request on it

## What's New In v8.0.3

- **Starting and restarting are reliable.** `Start()` could occasionally leave HTTP/3 unresponsive until the server was restarted, and calling `Stop()` then `Start()` could leave the server marked as not listening

## What's New In v8.0.2

- **Response streams are always disposed.** `Response.Send(long, Stream)` now disposes the stream on every protocol, however the send ends. Previously it leaked for empty responses, failed sends, and client disconnects on HTTP/1.1, and in every case on HTTP/2 and HTTP/3

## What's New In v8.0.1

- **TLS servers send their intermediate certificates.** Watson previously sent only the leaf certificate, so clients that do not already hold the intermediate (curl, OpenSSL, Java, Go, .NET with a custom trust store) rejected certificates from Let's Encrypt and every other CA that issues through an intermediate. Set `Settings.Ssl.SslCertificateChain`, or use a full-chain PFX with `PfxCertificateFile`, and the intermediates are sent on HTTP/1.1, HTTP/2, and HTTP/3; see [TLS certificates and chains](#tls-certificates-and-chains)

## What's New In v8.0.0

Watson 8.0.0 is a protocol-compliance release. It is a major version because the default response headers changed; see [Upgrading to 8.0.0](CHANGELOG.md#upgrading-to-800).

- **HTTP/2 chunked responses are fixed.** A response written with `SendChunk()` no longer declares the first chunk's size as `content-length`. Strict clients (curl/nghttp2, Go, Envoy, gRPC, browsers) rejected those responses with `PROTOCOL_ERROR` because the DATA frames carried more bytes than declared. Streamed responses now omit `content-length`, as RFC 9113 section 8.1.1 requires
- **Request body streaming for HTTP/2 and HTTP/3** (opt-in). Set `Settings.Protocols.StreamRequestBodies = true` and the handler runs as soon as the request headers arrive, reading the body with `ReadChunk()` or `ctx.Request.Data` while the client is still sending. Flow-control credit is returned as the handler reads, so a slow handler slows the client instead of buffering the body in memory. This enables gRPC-style duplex streaming; see [Streaming request bodies](#streaming-request-bodies-http2-and-http3)
- **Smaller default response headers.** `Settings.Headers.DefaultHeaders` now holds only the four CORS headers. Watson no longer sends the request-only `Accept`, `Accept-Language`, `Accept-Charset`, and `Host` headers or `Cache-Control: no-cache` on every response. Add any you rely on back to `DefaultHeaders`
- **Bodiless responses are framed correctly on every protocol.** 1xx, 204, and 304 responses, and responses to HEAD, never carry content. 204 responses no longer send `Content-Length`, and HTTP/1.1 never sends `Content-Length` together with `Transfer-Encoding`
- **Response header values are validated.** A header value containing CR, LF, or NUL is never sent: Watson removes it and fails the send, which prevents response splitting. Invalid `DefaultHeaders` fail settings validation at startup
- **HTTP/3 compliance.** Malformed requests reset only their own stream (H3_MESSAGE_ERROR) instead of closing the connection. QPACK never-indexed literals, which clients use for `authorization` and `cookie`, are accepted. QPACK decoding failures close the connection with QPACK_DECOMPRESSION_FAILED. Truncated frames and control frames on request streams are rejected. Request bodies are read incrementally instead of whole. `SETTINGS_MAX_FIELD_SECTION_SIZE` is no longer advertised as 0. `ReadChunk()` now works on HTTP/2 and HTTP/3
- **Resource and flow-control hardening.** A declared HTTP/2 `content-length` no longer pre-allocates up to 2 GB. Streamed HTTP/2 and HTTP/3 responses are no longer retained in memory. HTTP/2 window updates no longer stall with very small or very large configured windows. HTTP/2 and HTTP/3 request `content-length` values must be plain digits

Watson's feature set: a FastAPI-like API route experience (typed parameters, automatic JSON serialization, middleware, structured authentication, timeouts, and health checks); HTTP/1.1, HTTP/2, and HTTP/3 on Watson-owned transports with no `http.sys` dependency; native HTTP/1.1 WebSockets; Alt-Svc; OpenAPI 3.0, 3.1, and 3.2 with Swagger UI; [OpenTelemetry-shaped metrics and traces](#observability-and-telemetry); and native AOT support ([AOT.md](AOT.md)).

Refer to [CHANGELOG.md](CHANGELOG.md) for the full release history.

## Performance

Kestrel was treated as the gold standard throughout the 7.0 performance program, and that remains the benchmark Watson is chasing. The goal is not to pretend Watson has already reached Kestrel performance parity, because it hasn't. The goal is to keep closing the gap in throughput, response time, and requests per second while preserving Watson's programming model and correctness.

The important 7.0 story is that Watson has improved dramatically:

- Watson 6 is the real starting point for the 7.0 performance story. In a current short local validation run from this repository, Watson 6 delivered `437 req/s` on HTTP/1.1 `hello` and `330 req/s` on HTTP/1.1 `json`, while Watson 7 delivered `31,577 req/s` and `36,021 req/s` on the same scenarios.
- After the architectural jump from Watson 6 to Watson 7, the optimization plan then started from a Watson 7 sustained HTTP/1.1 baseline of roughly `~25k req/s` on `hello` and `~17k req/s` on `json`, against a Kestrel reference point of roughly `~146k/~139k`.
- Across the 7.0 optimizations, Watson 7 repeatedly moved into the `~80k-95k req/s` range on common HTTP/1.1 paths during longer benchmark runs, with corresponding latency improvements on the retained changes.
- Those short-run numbers are environment-sensitive, but they still illustrate the magnitude of the architectural jump from the legacy Watson 6 host to Watson 7.

Just as important as the raw benchmark gains: Watson 7 no longer depends on `http.sys`. Watson 6 relied on the operating system HTTP stack. Watson 7 now runs on Watson-owned transport paths built around `TcpListener` for HTTP/1.1 and HTTP/2, plus `QuicListener` for HTTP/3 where available. That shift is foundational. It gives the library direct control over the hot path, which is why the retained 7.0 optimizations were possible at all and why there is still a realistic path to continue narrowing the gap to Kestrel over time.

In summary:

- Kestrel is still ahead overall and remains the standard against which we compare
- Watson 7 is dramatically ahead of Watson 6
- Watson 7 established the transport and protocol architecture needed to keep improving from here

## Install

Server package:

```powershell
dotnet add package Watson
```

WebSocket client package:

```powershell
dotnet add package Watson.Clients
```

Use `Watson` for server/runtime/extensibility scenarios. Use `Watson.Clients` when you need the Watson 7 outbound WebSocket client surface. The `WatsonWebserver.Core` namespace remains part of the `Watson` package for shared server abstractions and extension points.

### Supported Frameworks

| Target | HTTP/1.1 | HTTP/2 | HTTP/3 |
|---|---|---|---|
| .NET Standard 2.1 | Yes | Yes | No (QUIC unavailable) |
| .NET 8 | Yes | Yes | Yes (where QUIC runtime is available) |
| .NET 10 | Yes | Yes | Yes (where QUIC runtime is available) |

On `netstandard2.1`, HTTP/3 is gracefully disabled at startup. All other features — routing, API routes, middleware, WebSockets, OpenAPI, health checks, and HTTP/2 — work without restriction.

Native AOT and trimming are supported on .NET 8 and .NET 10 (both `Watson` and `Watson.Clients` are marked `IsAotCompatible`). Applications that don't use AOT need no changes; see [Native AOT and Trimming](#native-aot-and-trimming).

## Quick Start

```csharp
using System;
using System.Threading.Tasks;
using WatsonWebserver;
using WatsonWebserver.Core;

public class Program
{
    public static void Main(string[] args)
    {
        WebserverSettings settings = new WebserverSettings("127.0.0.1", 9000);
        Webserver server = new Webserver(settings, DefaultRoute);

        server.Start();

        Console.WriteLine("Watson listening on http://127.0.0.1:9000");
        Console.ReadLine();

        server.Stop();
        server.Dispose();
    }

    private static async Task DefaultRoute(HttpContextBase ctx)
    {
        await ctx.Response.Send("Hello from Watson 7");
    }
}
```

Then browse to `http://127.0.0.1:9000/`.

## API Routes (FastAPI-Like Experience)

Watson 7 integrates [SwiftStack](https://github.com/jchristn/swiftstack) functionality directly into the server, providing a FastAPI-like developer experience for building REST APIs. Route handlers receive an `ApiRequest` with typed parameter access and return objects that are automatically serialized to JSON.

### Basic API Routes

```csharp
using WatsonWebserver;
using WatsonWebserver.Core;

WebserverSettings settings = new WebserverSettings("127.0.0.1", 8080);
Webserver server = new Webserver(settings, DefaultRoute);

// GET route -- return value is auto-serialized to JSON
server.Get("/", async (req) => new { Message = "Hello, World!" });

// GET with typed URL parameters
server.Get("/users/{id}", async (req) =>
{
    Guid id = req.Parameters.GetGuid("id");
    int detail = req.Query.GetInt("detail", 0);
    return new { Id = id, Detail = detail };
});

// POST with automatic JSON body deserialization
server.Post<CreateUserRequest>("/users", async (req) =>
{
    CreateUserRequest body = req.GetData<CreateUserRequest>();
    req.Http.Response.StatusCode = 201;
    return new { Id = Guid.NewGuid(), body.Name, body.Email };
});

// POST without auto-deserialization (manual body access)
server.Post("/upload", async (req) =>
{
    byte[] rawBytes = req.Http.Request.Data;
    string rawText = req.Http.Request.DataAsString;
    return new { Size = rawBytes?.Length ?? 0 };
});

// PUT and DELETE work the same way
server.Put<UpdateUserRequest>("/users/{id}", async (req) =>
{
    UpdateUserRequest body = req.GetData<UpdateUserRequest>();
    Guid id = req.Parameters.GetGuid("id");
    return new { Updated = true, Id = id, body.Name };
});

server.Delete("/users/{id}", async (req) =>
{
    Guid id = req.Parameters.GetGuid("id");
    return new { Deleted = true, Id = id };
});

server.Start();

static async Task DefaultRoute(HttpContextBase ctx)
{
    ctx.Response.StatusCode = 404;
    await ctx.Response.Send("Not found");
}
```

### Return Value Handling

API route handlers return `Task<object>`. Watson automatically processes the return value:

| Return Value | HTTP Behavior |
|---|---|
| `null` | Empty 200 response |
| `string` | `text/plain` response |
| Object or anonymous type | `application/json` serialized response |
| `(object, int)` tuple | JSON body with custom HTTP status code |

```csharp
// Custom status code via tuple
server.Post<User>("/users", async (req) =>
{
    User body = req.GetData<User>();
    return (new { Id = Guid.NewGuid(), body.Name }, 201);
});
```

### Error Handling

Throw `WebserverException` from any API route handler to return a structured JSON error response:

```csharp
server.Get("/items/{id}", async (req) =>
{
    Guid id = req.Parameters.GetGuid("id");
    Item item = FindItem(id);
    if (item == null)
        throw new WebserverException(ApiResultEnum.NotFound, "Item not found");
    return item;
});
```

Response:
```json
{"Error":"NotFound","StatusCode":404,"Description":"The requested resource was not found.","Message":"Item not found"}
```

### Typed Parameter Access

`ApiRequest` provides `RequestParameters` wrappers for URL parameters, query strings, and headers with type-safe accessors:

```csharp
server.Get("/search", async (req) =>
{
    string query    = req.Query["q"];
    int page        = req.Query.GetInt("page", 1);
    int size        = req.Query.GetInt("size", 10);
    bool active     = req.Query.GetBool("active", true);
    Guid tenantId   = req.Headers.GetGuid("X-Tenant-Id");

    return new { query, page, size, active, tenantId };
});
```

Available methods: `GetInt`, `GetLong`, `GetDouble`, `GetDecimal`, `GetBool`, `GetGuid`, `GetDateTime`, `GetTimeSpan`, `GetEnum<T>`, `GetArray`, `TryGetValue<T>`, `Contains`, `GetKeys`.

### Middleware

Register middleware to run around every API route handler. Middleware executes in registration order. Call `next()` to continue the pipeline, or skip it to short-circuit.

```csharp
// Logging middleware
server.Middleware.Add(async (ctx, next, token) =>
{
    DateTime start = DateTime.UtcNow;
    await next();
    double ms = (DateTime.UtcNow - start).TotalMilliseconds;
    Console.WriteLine($"{ctx.Request.Method} {ctx.Request.Url.RawWithoutQuery} -> {ctx.Response.StatusCode} ({ms:F1}ms)");
});

// Short-circuit middleware
server.Middleware.Add(async (ctx, next, token) =>
{
    if (ctx.Request.RetrieveHeaderValue("X-Block") == "true")
    {
        ctx.Response.StatusCode = 403;
        await ctx.Response.Send("Blocked");
        return; // Don't call next()
    }
    await next();
});
```

### Structured Authentication

Use `AuthenticateApiRequest` for structured authentication that returns an `AuthResult`. On failure, Watson automatically returns a 401 JSON response. On success, `AuthResult.Metadata` is propagated to `req.Metadata` in route handlers.

```csharp
server.Routes.AuthenticateApiRequest = async (ctx) =>
{
    string token = ctx.Request.RetrieveHeaderValue("Authorization");
    if (token == "Bearer my-secret-token")
    {
        return new AuthResult
        {
            AuthenticationResult = AuthenticationResultEnum.Success,
            AuthorizationResult = AuthorizationResultEnum.Permitted,
            Metadata = new { UserId = 42, Role = "Admin" }
        };
    }

    return new AuthResult
    {
        AuthenticationResult = AuthenticationResultEnum.NotFound,
        AuthorizationResult = AuthorizationResultEnum.DeniedImplicit
    };
};

// Public route (pre-authentication, the default)
server.Get("/public", async (req) => new { Public = true });

// Protected route (post-authentication)
server.Get("/admin", async (req) =>
{
    return new { Secure = true, User = req.Metadata };
}, auth: true);
```

### Request Timeouts

Enable request timeouts so that slow handlers receive a 408 response:

```csharp
server.Settings.Timeout.DefaultTimeout = TimeSpan.FromSeconds(30);

server.Get("/slow", async (req) =>
{
    // Pass req.CancellationToken to async operations for cooperative cancellation
    await Task.Delay(60000, req.CancellationToken);
    return new { Result = "Done" };
});
// Client receives: 408 {"Error":"RequestTimeout","Message":"The request timed out."}
```

### Health Checks

Add a health check endpoint with an optional custom check delegate:

```csharp
using WatsonWebserver.Core.Health;

server.UseHealthCheck(health =>
{
    health.Path = "/health";
    health.CustomCheck = async (token) =>
    {
        bool dbOk = await CheckDatabase(token);
        return new HealthCheckResult
        {
            Status = dbOk ? HealthStatusEnum.Healthy : HealthStatusEnum.Unhealthy,
            Description = dbOk ? "All systems operational" : "Database unavailable"
        };
    };
});
```

Returns HTTP 200 for `Healthy`/`Degraded`, HTTP 503 for `Unhealthy`.

### Low-Level Routes

The traditional `Func<HttpContextBase, Task>` route signature is still fully supported and can be mixed freely with API routes:

```csharp
// API route
server.Get("/api/users", async (req) => new { Users = new[] { "Alice", "Bob" } });

// Low-level route on the same server
server.Routes.PreAuthentication.Static.Add(HttpMethod.GET, "/legacy", async (ctx) =>
{
    ctx.Response.StatusCode = 200;
    await ctx.Response.Send("Low-level route");
});
```

## Protocol Support

### WebSockets

Watson 7 includes native server-side WebSocket support, and this repository also ships the companion `Watson.Clients` package for outbound WebSocket client usage.

Current scope:

- HTTP/1.1 WebSockets are supported
- HTTP/2 and HTTP/3 WebSockets are not yet implemented
- Routing is Watson-native and works with the existing pre-auth and post-auth routing groups
- Whole-message receive semantics are exposed through `WebSocketSession`
- Same-path HTTP and WebSocket registration is supported
- Aggregate `server.Statistics` counters include websocket payload bytes and active websocket connections

Example:

```csharp
using System.Net.WebSockets;
using WatsonWebserver;
using WatsonWebserver.Core;
using WatsonWebserver.Core.WebSockets;

WebserverSettings settings = new WebserverSettings("127.0.0.1", 9000);
settings.WebSockets.Enable = true;

Webserver server = new Webserver(settings, DefaultRoute);

server.Get("/chat", async req => new { Mode = "http" });

server.WebSocket("/chat", async (ctx, session) =>
{
    await foreach (WebSocketMessage message in session.ReadMessagesAsync(ctx.Token))
    {
        if (message.MessageType == WebSocketMessageType.Text)
        {
            await session.SendTextAsync("echo:" + message.Text, ctx.Token);
        }
    }
});

server.Start();

static async Task DefaultRoute(HttpContextBase ctx)
{
    ctx.Response.StatusCode = 404;
    await ctx.Response.Send("Not found");
}
```

### Session API

`WebSocketSession` exposes:

- `Id`
- `IsConnected`
- `Subprotocol`
- `RemoteIp`
- `RemotePort`
- `Request`
- `Metadata`
- `Statistics`
- `ReceiveAsync()`
- `ReadMessagesAsync()`
- `SendTextAsync()`
- `SendBinaryAsync()`
- `CloseAsync()`

### Settings

WebSocket settings live under `WebserverSettings.WebSockets`.

Important settings:

- `Enable`
- `MaxMessageSize`
- `ReceiveBufferSize`
- `CloseHandshakeTimeoutMs`
- `AllowClientSuppliedGuid`
- `ClientGuidHeaderName`
- `SupportedVersions`
- `EnableHttp1`
- `EnableHttp2`
- `EnableHttp3`

Important defaults:

- `Enable = false`
- `MaxMessageSize = 16777216`
- `ReceiveBufferSize = 65536`
- `CloseHandshakeTimeoutMs = 5000`
- `AllowClientSuppliedGuid = false`
- `ClientGuidHeaderName = "x-guid"`
- `SupportedVersions = ["13"]`
- `EnableHttp1 = true`
- `EnableHttp2 = false`
- `EnableHttp3 = false`

### TLS expectations

- Use `ws://` when SSL is disabled
- Use `wss://` when SSL is enabled
- The current implementation still uses the HTTP/1.1 upgrade path even when running over TLS

### WebSocket client package

`Watson.Clients` exposes `WatsonWebSocketClient`, an async-first client with whole-message receive semantics, headers/cookies/subprotocol configuration, client GUID header support, optional invalid-certificate acceptance, and an advanced raw `ClientWebSocket` escape hatch through `RawSocket`.

See [src/Watson.Clients/README.md](src/Watson.Clients/README.md) for the focused client guide and [MIGRATING_FROM_WATSONWEBSOCKET.md](MIGRATING_FROM_WATSONWEBSOCKET.md) for WatsonWebsocket migration guidance.

Example:

```csharp
using System;
using System.Net.WebSockets;
using Watson.Clients;

WebSocketClientSettings settings = new WebSocketClientSettings();
settings.Headers["x-demo"] = "watson";

using WatsonWebSocketClient client = new WatsonWebSocketClient(
    new Uri("ws://127.0.0.1:8181/ws/echo"),
    settings);

await client.ConnectAsync();
await client.SendTextAsync("hello");
WebSocketMessage reply = await client.ReceiveAsync();
Console.WriteLine(reply.Text);
await client.CloseAsync(WebSocketCloseStatus.NormalClosure, "done");
```

### Current limitations

- WebSocket support is HTTP/1.1-only in the current implementation
- `WebSocketSettings.EnableHttp2` and `EnableHttp3` are present for future protocol expansion and do not enable HTTP/2 or HTTP/3 websocket runtime support today
- Server-side `WebSocketSession` does not expose the raw underlying `System.Net.WebSockets.WebSocket` publicly; the companion client package exposes raw `ClientWebSocket` access through `WatsonWebSocketClient.RawSocket`
- Receive semantics are message-oriented and session-owned
- Optional subprotocol negotiation support is not yet exposed as a public configuration surface

See [WEBSOCKETS_API.md](WEBSOCKETS_API.md) for the focused WebSocket API guide and [MIGRATING_FROM_WATSONWEBSOCKET.md](MIGRATING_FROM_WATSONWEBSOCKET.md) for WatsonWebsocket migration guidance.

### Default behavior

By default:

- HTTP/1.1 is enabled
- HTTP/2 is disabled
- HTTP/3 is disabled

### Protocol matrix

| Protocol | Package | Notes |
|---|---|---|
| HTTP/1.1 | `Watson` | Enabled by default |
| HTTP/2 over TLS | `Watson` | Supported |
| HTTP/2 cleartext prior knowledge (`h2c`) | `Watson` | Supported only when explicitly enabled |
| HTTP/3 over TLS/QUIC | `Watson` | Supported when QUIC is available |

### Important rules

Watson validates protocol settings before startup:

- At least one protocol must be enabled
- HTTP/2 without TLS requires `EnableHttp2Cleartext = true`
- HTTP/2 cleartext support is prior-knowledge mode, not opportunistic upgrade mode
- HTTP/3 requires TLS
- `AltSvc.Enabled` requires HTTP/3 to be enabled
- If HTTP/3 is enabled but QUIC is unavailable at runtime, Watson disables HTTP/3 and Alt-Svc for that server start

### Enable HTTP/2 over TLS

```csharp
using System.Threading.Tasks;
using WatsonWebserver;
using WatsonWebserver.Core;

WebserverSettings settings = new WebserverSettings("localhost", 8443, true);
settings.Ssl.PfxCertificateFile = "server.pfx";
settings.Ssl.PfxCertificatePassword = "password";
settings.Protocols.EnableHttp1 = true;
settings.Protocols.EnableHttp2 = true;

Webserver server = new Webserver(settings, DefaultRoute);
server.Start();

static async Task DefaultRoute(HttpContextBase ctx)
{
    await ctx.Response.Send("HTTP/1.1 and HTTP/2 enabled");
}
```

### TLS certificates and chains

A certificate issued by a public CA (Let's Encrypt, ZeroSSL, DigiCert, and others) or a private CA with an intermediate must be sent together with its intermediate certificates, or clients that do not already hold them cannot validate it. Watson sends the leaf followed by `Settings.Ssl.SslCertificateChain`, root omitted, on HTTP/1.1, HTTP/2, and HTTP/3.

From a full-chain PFX, the certificate with the private key is used and the file's other certificates become the chain:

```csharp
WebserverSettings settings = new WebserverSettings("example.com", 443, true);
settings.Ssl.PfxCertificateFile = "fullchain.pfx";
settings.Ssl.PfxCertificatePassword = "password";
```

From PEM files, such as the `fullchain.pem` and `privkey.pem` an ACME client writes (`X509Certificate2.CreateFromPemFile` uses the first certificate in the file as the leaf):

```csharp
using System.Security.Cryptography.X509Certificates;

X509Certificate2 leaf = X509Certificate2.CreateFromPemFile("fullchain.pem", "privkey.pem");
X509Certificate2Collection chain = new X509Certificate2Collection();
chain.ImportFromPemFile("fullchain.pem");

settings.Ssl.SslCertificate = leaf;
settings.Ssl.SslCertificateChain = chain;   // the leaf and any root in the file are skipped
```

Both properties are read on each new connection, so a renewed certificate can be swapped in while the server runs: assign the new `SslCertificate` and `SslCertificateChain`, and new connections use them. If the TLS stack rejects a key loaded from PEM (Windows SChannel does not accept ephemeral keys), export the leaf to PKCS#12 and reload it: `X509CertificateLoader.LoadPkcs12(leaf.Export(X509ContentType.Pfx), null)`. `SslCertificateChain` is not sent on the netstandard2.1 build.

### Certificates per host name (SNI)

On .NET 8 and later, `Settings.Ssl.CertificateSelector` picks the certificate for each TLS handshake. It receives an `SslCertificateSelectionContext` (`ServerName` from SNI, `ClientHello`, `LocalEndPoint`, `RemoteEndPoint`, `IsQuic`) and returns an `SslStreamCertificateContext`, or null to serve `SslCertificate` and `SslCertificateChain` as usual. ALPN, protocol versions, and client certificate settings are unchanged.

```csharp
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

Dictionary<string, SslStreamCertificateContext> byName = new Dictionary<string, SslStreamCertificateContext>(StringComparer.OrdinalIgnoreCase);
byName["api.example.com"] = SslStreamCertificateContext.Create(apiLeaf, apiIntermediates, offline: true);
byName["www.example.com"] = SslStreamCertificateContext.Create(wwwLeaf, wwwIntermediates, offline: true);

settings.Ssl.CertificateSelector = (context, token) =>
{
    byName.TryGetValue(context.ServerName, out SslStreamCertificateContext selected);
    return new ValueTask<SslStreamCertificateContext>(selected);   // null serves SslCertificate
};
```

The selector may await (for example to issue a certificate on first use); the handshake waits for it up to `Settings.Ssl.CertificateSelectorTimeoutMs` (default 30000). A selector that throws or times out fails that handshake only and is reported through `Events.ExceptionEncountered`. `SslCertificate` (or `PfxCertificateFile`) is still required with a selector: it is the fallback for a null answer and for clients that send no server name. It runs concurrently for many handshakes, so it must be thread-safe; build each certificate context once and reuse it. With no selector (the default), handshakes behave exactly as before. See [WEBSERVER_SETTINGS.md](WEBSERVER_SETTINGS.md#certificateselector).

### Enable HTTP/2 cleartext prior knowledge

```csharp
using System.Threading.Tasks;
using WatsonWebserver;
using WatsonWebserver.Core;

WebserverSettings settings = new WebserverSettings("127.0.0.1", 8080);
settings.Protocols.EnableHttp1 = true;
settings.Protocols.EnableHttp2 = true;
settings.Protocols.EnableHttp2Cleartext = true;

Webserver server = new Webserver(settings, DefaultRoute);
server.Start();

static async Task DefaultRoute(HttpContextBase ctx)
{
    await ctx.Response.Send("HTTP/1.1 and h2c prior knowledge enabled");
}
```

### Enable HTTP/3 and Alt-Svc

```csharp
using System.Threading.Tasks;
using WatsonWebserver;
using WatsonWebserver.Core;

WebserverSettings settings = new WebserverSettings("localhost", 8443, true);
settings.Ssl.PfxCertificateFile = "server.pfx";
settings.Ssl.PfxCertificatePassword = "password";

settings.Protocols.EnableHttp1 = true;
settings.Protocols.EnableHttp2 = true;
settings.Protocols.EnableHttp3 = true;

settings.AltSvc.Enabled = true;
settings.AltSvc.Http3Alpn = "h3";
settings.AltSvc.MaxAgeSeconds = 86400;

Webserver server = new Webserver(settings, DefaultRoute);
server.Start();

static async Task DefaultRoute(HttpContextBase ctx)
{
    await ctx.Response.Send("HTTP/1.1, HTTP/2, and HTTP/3 enabled");
}
```

If QUIC is unavailable on the current machine, Watson will disable HTTP/3 and Alt-Svc for that startup rather than advertise a protocol it cannot serve.

## Core Configuration Surface

The primary configuration object is `WebserverSettings`.

Important areas for consumers:

- `Protocols`
  - `EnableHttp1`
  - `EnableHttp2`
  - `EnableHttp3`
  - `EnableHttp2Cleartext`
  - `StreamRequestBodies`
  - `IdleTimeoutMs`
  - `MaxConcurrentStreams`
  - `Http2`
  - `Http3`
- `AltSvc`
  - `Enabled`
  - `Authority`
  - `Port`
  - `Http3Alpn`
  - `MaxAgeSeconds`
- `IO`
  - `StreamBufferSize`
  - `MaxRequests`
  - `ReadTimeoutMs`
  - `MaxIncomingHeadersSize`
  - `EnableKeepAlive`
  - `MaxRequestBodySize`
  - `MaxHeaderCount`
- `Ssl`
  - `Enable`
  - `SslCertificate`
  - `SslCertificateChain` (intermediates sent after the leaf; filled from `PfxCertificateFile` when unset)
  - `CertificateSelector` (per-handshake certificate selection by SNI; .NET 8+; default null)
  - `CertificateSelectorTimeoutMs` (default 30000)
  - `PfxCertificateFile`
  - `PfxCertificatePassword`
  - `MutuallyAuthenticate`
  - `AcceptInvalidAcertificates`
- `Headers`
  - `DefaultHeaders` (default: the four `Access-Control-*` CORS headers only)
  - `IncludeContentLength`
- `AccessControl`
- `Debug`
- `UseMachineHostname`

### HTTP/3 tuning example

```csharp
WebserverSettings settings = new WebserverSettings("localhost", 8443, true);
settings.Ssl.PfxCertificateFile = "server.pfx";
settings.Ssl.PfxCertificatePassword = "password";

settings.Protocols.EnableHttp3 = true;
settings.Protocols.Http3.MaxFieldSectionSize = 32768;
settings.Protocols.Http3.QpackMaxTableCapacity = 4096;
settings.Protocols.Http3.QpackBlockedStreams = 16;
settings.Protocols.Http3.EnableDatagram = false;
```

## Request Consumption

The most important consumption rule is this:

- For protocol-agnostic body handling, use `DataAsBytes`, `DataAsString`, or `ReadBodyAsync()`
- Use `ReadChunk()` to process a body piece by piece: HTTP/1.1 chunked transfer-encoding, or HTTP/2 and HTTP/3 bodies (especially with `StreamRequestBodies` enabled)

### Recommended protocol-agnostic body read

Use `DataAsBytes` when synchronous first-read semantics are acceptable:

```csharp
private static async Task EchoBody(HttpContextBase ctx)
{
    byte[] body = ctx.Request.DataAsBytes;

    ctx.Response.StatusCode = 200;
    ctx.Response.ContentType = "application/octet-stream";
    await ctx.Response.Send(body, ctx.Token);
}
```

Use `ReadBodyAsync()` when you want an explicit async body read with cancellation support.

### Read as string

```csharp
private static async Task EchoText(HttpContextBase ctx)
{
    string text = ctx.Request.DataAsString;

    ctx.Response.ContentType = "text/plain";
    await ctx.Response.Send("You sent: " + text, ctx.Token);
}
```

`DataAsBytes` and `DataAsString` fully read the body on first access. `ReadBodyAsync()` does the same thing explicitly and asynchronously. After any of those first reads, the body is cached.

### HTTP/1.1 chunked request bodies

```csharp
private static async Task UploadData(HttpContextBase ctx)
{
    if (ctx.Request.Protocol != HttpProtocol.Http1 || !ctx.Request.ChunkedTransfer)
    {
        ctx.Response.StatusCode = 400;
        await ctx.Response.Send("Expected HTTP/1.1 chunked request body", ctx.Token);
        return;
    }

    bool finalChunk = false;

    while (!finalChunk)
    {
        Chunk chunk = await ctx.Request.ReadChunk(ctx.Token);
        finalChunk = chunk.IsFinal;

        if (chunk.Data != null && chunk.Data.Length > 0)
        {
            // Process the chunk payload here
        }
    }

    await ctx.Response.Send("Chunked upload complete", ctx.Token);
}
```

On HTTP/2 and HTTP/3, which have no chunked transfer coding, `ReadChunk()` returns the next block of body bytes; the chunk that ends the body has `IsFinal` set and may be empty.

### Streaming request bodies (HTTP/2 and HTTP/3)

By default, HTTP/2 and HTTP/3 buffer the whole request body before the handler runs. Set `Settings.Protocols.StreamRequestBodies = true` to run the handler as soon as the request headers arrive and read the body while the client sends it. This is what long-lived and bidirectional streams such as gRPC need.

```csharp
settings.Protocols.EnableHttp2 = true;
settings.Protocols.StreamRequestBodies = true;

server.Routes.PostAuthentication.Static.Add(HttpMethod.POST, "/echo", async (ctx) =>
{
    ctx.Response.StatusCode = 200;
    ctx.Response.ContentType = "application/octet-stream";
    ctx.Response.ChunkedTransfer = true;

    while (true)
    {
        Chunk chunk = await ctx.Request.ReadChunk(ctx.Token);
        if (chunk.Data != null && chunk.Data.Length > 0)
            await ctx.Response.SendChunk(chunk.Data, false, ctx.Token);

        if (chunk.IsFinal) break;
    }

    await ctx.Response.SendChunk(Array.Empty<byte>(), true, ctx.Token);
});
```

With streaming enabled:

- `ctx.Request.Data` is a forward-only stream; `ReadChunk()`, `ReadBodyAsync()`, `DataAsBytes`, and `DataAsString` all read from it
- `ContentLength` is the declared `content-length`, or 0 when the client did not declare one
- Request trailers are available in `ctx.Request.Trailers` after the body has been read to the end
- Unread data counts against the HTTP/2 stream window (or QUIC flow control for HTTP/3), so a slow reader slows the client rather than growing server memory
- A body that does not match its `content-length`, exceeds `IO.MaxRequestBodySize`, or is reset by the client makes the pending read throw `IOException` (or cancels the request)
- If the handler completes its response before reading the whole body, Watson tells the client to stop sending (`RST_STREAM(NO_ERROR)` on HTTP/2, `STOP_SENDING(H3_NO_ERROR)` on HTTP/3), as RFC 9113 section 8.1 and RFC 9114 section 4.1 allow

HTTP/1.1 is unaffected by this setting.

## Response Patterns

### Simple text or bytes

```csharp
private static async Task GetHello(HttpContextBase ctx)
{
    ctx.Response.StatusCode = 200;
    ctx.Response.ContentType = "text/plain";
    await ctx.Response.Send("Hello", ctx.Token);
}
```

### Stream a known-length payload

```csharp
using System.IO;

private static async Task DownloadFile(HttpContextBase ctx)
{
    using (FileStream fileStream = new FileStream("large.bin", FileMode.Open, FileAccess.Read))
    {
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = "application/octet-stream";
        await ctx.Response.Send(fileStream.Length, fileStream, ctx.Token);
    }
}
```

### Chunked or streaming response semantics

`SendChunk()` works across supported protocols, but the wire behavior depends on the protocol:

- HTTP/1.1: literal `Transfer-Encoding: chunked`
- HTTP/2 and HTTP/3: streamed response semantics on framed transports

```csharp
private static async Task StreamData(HttpContextBase ctx)
{
    ctx.Response.StatusCode = 200;
    ctx.Response.ContentType = "text/plain";
    ctx.Response.ChunkedTransfer = true;

    await ctx.Response.SendChunk(System.Text.Encoding.UTF8.GetBytes("part 1\n"), false, ctx.Token);
    await ctx.Response.SendChunk(System.Text.Encoding.UTF8.GetBytes("part 2\n"), false, ctx.Token);
    await ctx.Response.SendChunk(Array.Empty<byte>(), true, ctx.Token);
}
```

The final call (`isFinal: true`) may carry data or be empty; either way the response ends with a single terminating chunk.

### Server-sent events

```csharp
private static async Task SendEvents(HttpContextBase ctx)
{
    ctx.Response.StatusCode = 200;
    ctx.Response.ServerSentEvents = true;

    for (Int32 i = 1; i <= 5; i++)
    {
        ServerSentEvent serverEvent = new ServerSentEvent
        {
            Id = i.ToString(),
            Event = "counter",
            Data = "Event " + i.ToString()
        };

        bool isFinal = i == 5;
        await ctx.Response.SendEvent(serverEvent, isFinal, ctx.Token);
    }
}
```

## Routing

Watson routes requests in this order:

- `Preflight`
- `PreRouting`
- `PreAuthentication`
  - `Static`
  - `Content`
  - `Parameter`
  - `Dynamic`
- `AuthenticateRequest`
- `PostAuthentication`
  - `Static`
  - `Content`
  - `Parameter`
  - `Dynamic`
- `Default`
- `PostRouting`

### Route example

```csharp
using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using WatsonWebserver;
using WatsonWebserver.Core;

WebserverSettings settings = new WebserverSettings("127.0.0.1", 9000);
Webserver server = new Webserver(settings, DefaultRoute);

server.Routes.PreAuthentication.Static.Add(HttpMethod.GET, "/hello", GetHelloRoute);
server.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, "/users/{id}", GetUserRoute);
server.Routes.PreAuthentication.Dynamic.Add(HttpMethod.GET, new Regex("^/items/\\d+$"), GetItemRoute);
server.Routes.PreAuthentication.Content.Add("./wwwroot", true);

server.Start();

static async Task GetHelloRoute(HttpContextBase ctx)
{
    await ctx.Response.Send("Hello from a static route");
}

static async Task GetUserRoute(HttpContextBase ctx)
{
    String id = ctx.Request.Url.Parameters["id"];
    await ctx.Response.Send("User " + id);
}

static async Task GetItemRoute(HttpContextBase ctx)
{
    await ctx.Response.Send("Dynamic route match");
}

static async Task DefaultRoute(HttpContextBase ctx)
{
    ctx.Response.StatusCode = 404;
    await ctx.Response.Send("Not found");
}
```

### Parameter and catch-all routes

Parameter routes (and API routes registered with `server.Get`, `server.Post`, and the other helpers) use `{name}` to capture one path segment and `{*name}` as the final segment to capture everything that remains.

```csharp
server.Get("/files/{*path}", async (req) => "File: " + req.Parameters["path"]);
server.Get("/files/special/{id}", async (req) => "Special: " + req.Parameters["id"]);
```

| Request | Route | Value |
|---|---|---|
| `/files/a/b/c.txt` | `/files/{*path}` | `path` = `a/b/c.txt` |
| `/files` | `/files/{*path}` | `path` = empty string |
| `/files/a//b/` | `/files/{*path}` | `path` = `a//b/` (repeated and trailing slashes kept) |
| `/files/a%2Fb?x=1` | `/files/{*path}` | `path` = `a%2Fb` (not decoded, query excluded) |
| `/files/special/42` | `/files/special/{id}` | `id` = `42` |

Rules:

- Parameter routes without a catch-all are always evaluated before catch-all routes, so the specific route above wins even though it was registered second. Within each group, routes are evaluated in registration order.
- Literal segments are case-sensitive, and parameter names are case-insensitive.
- A catch-all must be the entire last segment. `/{*rest}/edit`, `/{*a}/{*b}`, and `/files/v{*x}` throw `ArgumentException` when the route is added. `{*}` (no name) is a literal.
- Parameterized WebSocket routes support catch-alls too. WebSocket paths are normalized (lowercased, trailing slash added) before matching, so `/ws/{*path}` receives `rooms/general/` for `/ws/Rooms/General`.
- OpenAPI documents `/files/{*path}` as `/files/{path}`.

Matching is provided by [UrlMatcher](https://github.com/jchristn/UrlMatcher).

### Exception handler per route

```csharp
server.Routes.PreAuthentication.Static.Add(HttpMethod.GET, "/boom", BoomRoute, BoomExceptionRoute);

static async Task BoomRoute(HttpContextBase ctx)
{
    throw new Exception("Whoops");
}

static async Task BoomExceptionRoute(HttpContextBase ctx, Exception e)
{
    ctx.Response.StatusCode = 500;
    await ctx.Response.Send(e.Message);
}
```

## Authentication And Metadata

Authentication is typically implemented in `Routes.AuthenticateRequest`. If authentication succeeds, place user or session data in `ctx.Metadata` and continue. If it fails, send a response there and return.

```csharp
server.Routes.AuthenticateRequest = AuthenticateRequest;

static async Task AuthenticateRequest(HttpContextBase ctx)
{
    if (ctx.Request.RetrieveHeaderValue("X-Api-Key") != "secret")
    {
        ctx.Response.StatusCode = 401;
        await ctx.Response.Send("Unauthorized");
        return;
    }

    ctx.Metadata = "authenticated-user";
}
```

Avoid sending a second response from `PostRouting` if a response has already been completed.

## Access Control

By default, Watson permits all inbound connections.

```csharp
server.Settings.AccessControl.Mode = AccessControlMode.DefaultPermit;
server.Settings.AccessControl.DenyList.Add("127.0.0.1", "255.255.255.255");
```

To default-deny and only allow certain addresses:

```csharp
server.Settings.AccessControl.Mode = AccessControlMode.DefaultDeny;
server.Settings.AccessControl.PermitList.Add("192.168.1.0", "255.255.255.0");
```

Denied requests receive `403`. Settings own the matchers assigned to them: replacing `DenyList`, `PermitList`, or `Telemetry.TrustedProxies` disposes the previous matcher, and disposing the server disposes its settings. See [WEBSERVER_SETTINGS.md](WEBSERVER_SETTINGS.md#matcher-ownership-and-disposal).

## HostBuilder

`HostBuilder` offers a fluent setup API over `Webserver`.

```csharp
using System.Threading.Tasks;
using WatsonWebserver;
using WatsonWebserver.Core;
using WatsonWebserver.Extensions.HostBuilderExtension;

Webserver server = new HostBuilder("127.0.0.1", 8000, false, DefaultRoute)
    .MapStaticRoute(HttpMethod.GET, "/links", GetLinksRoute)
    .MapStaticRoute(HttpMethod.POST, "/login", LoginRoute)
    .MapDefaultRoute(DefaultRoute)
    .Build();

server.Start();

static async Task GetLinksRoute(HttpContextBase ctx)
{
    await ctx.Response.Send("Here are your links");
}

static async Task LoginRoute(HttpContextBase ctx)
{
    await ctx.Response.Send("Checking credentials");
}

static async Task DefaultRoute(HttpContextBase ctx)
{
    await ctx.Response.Send("Hello from the default route");
}
```

## OpenAPI / Swagger

OpenAPI support is built in. No extra package is required beyond `Watson`. Watson emits OpenAPI 3.0, 3.1, or
3.2, selected through `OpenApiSettings.Version`; 3.0 is the default so existing documents are unchanged. See
[OPENAPI.md](OPENAPI.md) for the version matrix, the 3.0-to-3.1 encoding changes, the authentication toggle,
and validation behavior.

### Enable OpenAPI

```csharp
using WatsonWebserver;
using WatsonWebserver.Core;
using WatsonWebserver.Core.OpenApi;

WebserverSettings settings = new WebserverSettings("localhost", 8080);
Webserver server = new Webserver(settings, DefaultRoute);

server.UseOpenApi(openApi =>
{
    openApi.Info.Title = "My API";
    openApi.Info.Version = "1.0.0";
    openApi.Info.Description = "Example API";
});

server.Start();

static async Task DefaultRoute(HttpContextBase ctx)
{
    await ctx.Response.Send("Hello");
}
```

Endpoints:

- OpenAPI JSON: `/openapi.json`
- Swagger UI: `/swagger`

### Select the OpenAPI version

```csharp
server.UseOpenApi(openApi =>
{
    openApi.Info.Title = "My API";
    openApi.Version = OpenApiVersionEnum.V3_1;   // V3_0 (default), V3_1, or V3_2
});
```

3.1 aligns the Schema Object with JSON Schema 2020-12 (nullable becomes a `"null"` type, binary uses
`contentMediaType`, examples use an array). 3.2 adds `$self`, the `query` method, streaming `itemSchema`,
hierarchical tags, and the OAuth2 device flow. [OPENAPI.md](OPENAPI.md) covers the differences in full.

### Serve the docs behind authentication

By default `/openapi.json` and `/swagger` are public. Set `RequireAuthentication` to register them behind your
configured authentication instead:

```csharp
server.UseOpenApi(openApi =>
{
    openApi.Info.Title = "My API";
    openApi.RequireAuthentication = true;
});
```

### Document routes

```csharp
server.Routes.PreAuthentication.Static.Add(
    HttpMethod.GET,
    "/api/users",
    GetUsersHandler,
    openApiMetadata: OpenApiRouteMetadata.Create("Get users", "Users")
        .WithDescription("Returns all users")
        .WithParameter(OpenApiParameterMetadata.Query("active", "Active-only filter", false, OpenApiSchemaMetadata.Boolean()))
        .WithResponse(200, OpenApiResponseMetadata.Json(
            "Users",
            OpenApiSchemaMetadata.CreateArray(OpenApiSchemaMetadata.CreateRef("User")))));
```

### Reusable component schemas

Register reusable schemas under `OpenApiSettings.Schemas`. They are emitted at
`components.schemas` and can be referenced from any route schema via
`OpenApiSchemaMetadata.CreateRef("Name")`.

```csharp
server.UseOpenApi(openApi =>
{
    openApi.Schemas["Cat"] = new OpenApiSchemaMetadata
    {
        Type = "object",
        Properties = new Dictionary<string, OpenApiSchemaMetadata>
        {
            ["kind"] = new OpenApiSchemaMetadata { Type = "string", Enum = new List<object> { "cat" } },
            ["whiskers"] = OpenApiSchemaMetadata.String()
        },
        Required = new List<string> { "kind", "whiskers" }
    };

    openApi.Schemas["Dog"] = new OpenApiSchemaMetadata
    {
        Type = "object",
        Properties = new Dictionary<string, OpenApiSchemaMetadata>
        {
            ["kind"] = new OpenApiSchemaMetadata { Type = "string", Enum = new List<object> { "dog" } },
            ["breed"] = OpenApiSchemaMetadata.String()
        },
        Required = new List<string> { "kind", "breed" }
    };
});
```

### Polymorphic schemas with `oneOf` and a discriminator

Use `OpenApiSchemaMetadata.CreateOneOf(...)` to describe a value that may be one
of several shapes, and `WithDiscriminator(...)` to declare which property
selects the active branch. This lets client generators produce true polymorphic
types instead of a flattened union.

```csharp
OpenApiSchemaMetadata animalSchema = OpenApiSchemaMetadata
    .CreateOneOf(
        OpenApiSchemaMetadata.CreateRef("Cat"),
        OpenApiSchemaMetadata.CreateRef("Dog"))
    .WithDiscriminator("kind", new Dictionary<string, string>
    {
        ["cat"] = "#/components/schemas/Cat",
        ["dog"] = "#/components/schemas/Dog"
    });

server.Routes.PreAuthentication.Static.Add(
    HttpMethod.GET,
    "/api/animals/{id}",
    GetAnimalHandler,
    openApiMetadata: OpenApiRouteMetadata.Create("Get an animal", "Animals")
        .WithResponse(200, OpenApiResponseMetadata.Json("Animal", animalSchema)));
```

The generated schema emits `oneOf` with `$ref` branches plus a
`discriminator` block carrying `propertyName` and the optional `mapping`.

## Native AOT and Trimming

Watson supports native AOT and trimming on .NET 8 and .NET 10. The transport, routing, middleware, WebSockets, telemetry, and Watson's own JSON (API errors, health checks, OpenAPI) need no setup. Applications that don't use AOT need no changes either: the default serializer is still reflection-based and produces the same JSON as before.

Under native AOT, reflection-based JSON is disabled, so API routes need source-generated metadata for your own request and response types. Declare them on a `JsonSerializerContext` and hand it to Watson:

```csharp
[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(UserResponse))]
[JsonSerializable(typeof(CreateUserRequest))]
internal partial class AppJsonContext : JsonSerializerContext
{
}

server.Serializer = new DefaultSerializationHelper(AppJsonContext.Default);
```

Route code doesn't change. Under AOT, return named types rather than anonymous types, and set `OpenApiSettings.TypeInfoResolver` if you use your own types as OpenAPI example values. A missing type fails with an error that names it and shows the fix. [AOT.md](AOT.md) covers what to register, every difference from a non-AOT application, and how Watson validates AOT.

## Hostname Handling

`WebserverSettings.UseMachineHostname` is retained for compatibility. Since 8.0.0, Watson no longer sends a `Host` response header, so this setting does not change responses. When `Hostname` is `*` or `+`, it reads as `true`.

## Accessing From Outside Localhost

### Watson

When you bind Watson to `127.0.0.1` or `localhost`, only the local machine can reach it.

To expose Watson externally:

- Bind to the exact DNS hostname, `0.0.0.0`, `*`, or `+` as appropriate
- Ensure the HTTP `Host` header matches the binding constraints that apply to your environment
- Open the firewall port
- Run elevated when the operating system requires it
- Configure URL ACLs or certificate bindings when your OS requires them

On Windows, `netsh http show urlacl` and `netsh http add urlacl ...` are commonly needed when binding outside localhost.

## Observability and Telemetry

Watson emits standardized metrics and traces through the .NET base class library: a `Meter` and an
`ActivitySource`, both named `Watson`. Watson only emits; it never collects. A host subscribes to those
two names and owns the export pipeline, so the same instrumentation feeds Radiant, the OpenTelemetry
SDK, Prometheus, or a unit test's `MeterListener`. Watson takes no dependency on any of them. When
nothing is subscribed, emission is a near-zero-cost no-op.

The two names a consumer needs are both `Watson` (overridable via `Settings.Telemetry.MeterName` and
`ActivitySourceName`). Subscribe with a collector — for example, the OpenTelemetry SDK:

```csharp
Sdk.CreateMeterProviderBuilder().AddMeter("Watson")./* exporter */.Build();
Sdk.CreateTracerProviderBuilder().AddSource("Watson")./* exporter */.Build();
```

or [Radiant](https://github.com/jchristn/Radiant):

```csharp
settings.Sources.AddMeter("Watson");
settings.Sources.AddActivitySource("Watson");
```

### What is emitted

The four core HTTP metrics use the OpenTelemetry HTTP semantic-convention names and label sets, so
they render on stock dashboards: `http.server.request.duration`, `http.server.active_requests`,
`http.server.request.body.size`, and `http.server.response.body.size`. Everything else Watson measures
lives under a `watson.*` namespace — connections, route matches (by route type and template),
unmatched requests, authentication outcomes, aborts and disconnects, server exceptions, received/sent
bytes, uptime, and active HTTP/2 and HTTP/3 streams and WebSocket sessions.

Each request also produces a `Server` span. When an inbound `traceparent` header is present, Watson
adopts it as the parent so the request joins a distributed trace. The span carries the method, route
template, status code, scheme, protocol version, and — bidirectionally — request and response body
size and content type. High-cardinality detail (the raw path, the client address, the user agent)
lives on the span, never on a metric label. The one rule that keeps metrics healthy: `http.route` is
always the route **template** (`/users/{id}`), never the raw path.

### Client address behind a proxy

By default the span's `client.address` is the socket peer, and the raw peer is always recorded as
`network.peer.address`. Behind a reverse proxy or load balancer, turn on forwarded-header resolution
and declare the proxies you trust:

```csharp
server.Settings.Telemetry.TrustForwardedHeaders = true;
server.Settings.Telemetry.TrustedProxies.Add("10.0.0.0", "255.0.0.0");
```

Resolution walks `X-Forwarded-For` from the nearest hop over trusted proxies up to
`Settings.Telemetry.ForwardLimit`. It affects only span attributes and never a security decision, and
it stays off until you opt in — an internet-facing listener never trusts a client-supplied source IP
by accident.

### Optional in-process Prometheus endpoint

When no external collector is present, Watson can serve a Prometheus scrape endpoint itself. It is
served on the **existing** Watson listener at a configurable path, so it opens no additional port and
cannot create a listener port conflict. It is disabled by default:

```csharp
server.Settings.Telemetry.Prometheus.Enable = true;   // served at /metrics on the main listener
server.Settings.Telemetry.Prometheus.Path = "/metrics";
```

A scraper then reads `http://<host>:<port>/metrics` and sees the exporter-derived series names —
`http_server_request_duration_seconds`, `http_server_active_requests`, `watson_server_up`, and the
rest of the `watson_*` family. For anything beyond a single process, prefer an external OpenTelemetry
Collector and treat this endpoint as a zero-infrastructure convenience.

The full metric catalog, attribute keys, and design notes live in [TELEMETRY.md](TELEMETRY.md).

## Operational Notes

- If `Settings.Ssl.Enable` is `true`, configure `SslCertificate` or a PFX file before calling `Start()`
- If you enable HTTP/3, also plan for QUIC runtime availability on the target machine
- If you enable `IO.MaxRequestBodySize`, Watson enforces it against declared request body sizes
- If you enable `IO.MaxHeaderCount`, Watson limits inbound header cardinality
- For long-lived HTTP/1.1 workloads, `IO.EnableKeepAlive` can reduce connection churn
- Debug logging options live under `Settings.Debug`; wire a logger into `server.Events.Logger` if you want to receive those messages

## Running In Docker

Refer to `src/Test.Docker` and its companion documentation.

## Testing

Automated validation is covered by:

- `src/Test.Automated`: integration tests with real HTTP requests against a running server
- `src/Test.XUnit`: CI-oriented test runner that executes shared test logic from `Test.Shared` without invoking `Test.Automated`
- `src/Test.RestApi`: interactive server demonstrating all API route features (run and test manually with curl/Postman)
- `src/Test.WebsocketClient`: interactive websocket client demonstrating `WatsonWebSocketClient`
- `src/Test.Benchmark`: benchmark harness for cross-target and cross-protocol performance comparisons
- `src/Test.Aot`: native AOT validation; published as a native executable that exercises Watson and `Watson.Clients` end to end

Recommended commands:

```powershell
dotnet run --project src\Test.Automated\Test.Automated.csproj
```

```powershell
powershell -ExecutionPolicy Bypass -File src\Test.XUnit\Run-Test.XUnit.ps1
```

To see each xUnit test with pass/fail status and runtime in the console:

```powershell
dotnet test src\Test.XUnit\Test.XUnit.csproj --no-build -c Debug -f net10.0 --logger "console;verbosity=detailed"
```

For more detail, refer to [TESTING.md](TESTING.md).

## Special Thanks

Thanks to the contributors who have helped improve Watson Webserver, and to @DamienDennehy for allowing use of the `Watson.Core` package name in NuGet:

- @notesjor @shdwp @Tutch @GeoffMcGrath @jurkovic-nikola @joreg @Job79 @at1993 @MartyIX
- @pocsuka @orinem @deathbull @binozo @panboy75 @iain-cyborn @gamerhost31 @lucafabbri
- @nhaberl @grgouala @sapurtcomputer30 @winkmichael @sqlnew @SaintedPsycho @Return25
- @marcussacana @samisil @Jump-Suit @ChZhongPengCheng33 @bobaoapae @rodgers-r
- @john144 @zedle @GitHubProUser67 @bemoty @bemon @nomadeon @Infiziert90 @kyoybs

## Version History

Refer to [CHANGELOG.md](CHANGELOG.md).
