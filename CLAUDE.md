# CLAUDE.md

This file provides repository-specific guidance for AI coding agents working in this codebase.

## Project Overview

Watson 7 is a transport-owning HTTP server with support for HTTP/1.1, HTTP/2, and HTTP/3.

The repository ships a single `Watson` package. The `WatsonWebserver.Core` namespace within that package contains the shared abstractions, routing, OpenAPI, health checks, settings, serialization, and API-route support.

This repository no longer uses `http.sys` as its primary server model.

## Solution Layout

- `src/WatsonWebserver/` - server implementation (concrete types at root, shared core types under `Core/`)
- `src/Test.Shared/` - **single source of truth** for all automated tests; `WatsonTestSuites.All` exposes every case as a runner-agnostic Touchstone `TestSuiteDescriptor`
- `src/Test.Automated/` - Touchstone CLI runner (`Touchstone.Cli`) over `WatsonTestSuites.All`
- `src/Test.XUnit/` - Touchstone xUnit adapter (`Touchstone.XunitAdapter`) over `WatsonTestSuites.All`
- `src/Test.Nunit/` - Touchstone NUnit adapter (`Touchstone.NunitAdapter`) over `WatsonTestSuites.All`
- `src/Test.Benchmark/` - benchmark harness for Watson 6, WatsonLite 6, Watson 7, and Kestrel
- `src/Test.Aot/` - native AOT validation app (published as a native executable; not part of `WatsonTestSuites.All`)
- `src/Test.*` - interactive/sample and feature-specific console projects

### Adding or changing tests

All test cases live in `src/Test.Shared/` and are registered in `src/Test.Shared/WatsonTestSuites.cs`. Add
coverage there (a new case in an existing suite, or a new suite). The three runners (Test.Automated,
Test.XUnit, Test.Nunit) consume `WatsonTestSuites.All` and require no per-runner edits. Never add test
logic directly to a runner project.

## Core Architecture

### Shared request pipeline

The `WatsonWebserver.Core` namespace (under `src/WatsonWebserver/Core/`) owns the common semantics:

- `WebserverBase`
- `HttpContextBase`
- `HttpRequestBase`
- `HttpResponseBase`
- route managers and routing groups
- middleware execution
- API-route helpers
- OpenAPI and health-check extensions

The concrete transport work lives under `src/WatsonWebserver/`:

- HTTP/1.1
- HTTP/2
- HTTP/3

### Routing order

Requests flow through this order:

1. `Routes.Preflight`
2. `Routes.PreRouting`
3. `Routes.PreAuthentication`
4. `Routes.AuthenticateRequest`
5. `Routes.AuthenticateApiRequest`
6. `Routes.PostAuthentication`
7. `Routes.Default`
8. `Routes.PostRouting`

Within a routing group, matching order is:

1. `Static`
2. `Content`
3. `Parameter`
4. `Dynamic`

Parameter and parameterized WebSocket routes are matched by the `UrlMatcher` NuGet package (`{name}` captures one segment, a final `{*name}` catch-all captures the raw remainder). `ParameterRoute` and `WebSocketRoute` parse their pattern into a `UrlPattern` when `Path` (or `ParameterRoute.Method`) is set, so invalid catch-alls throw `ArgumentException` at registration. The route managers evaluate routes without a catch-all first, then catch-all routes, each in registration order. `Test.Shared/UrlMatching/` is a copy of the UrlMatcher library's test suite; refresh it when the `UrlMatcher` dependency version changes.

### Access control and IP matchers

`AccessControlManager` (`DenyList`, `PermitList`) and `TelemetrySettings` (`TrustedProxies`) hold `IpMatcher.Matcher` instances, which own a match cache and are `IDisposable`. The holders, and `WebserverSettings` (`AccessControl`, `Telemetry`), are `IDisposable` and own what is assigned to them: a setter disposes the instance it replaces (unless it is the same instance, or still held by the sibling list), and `Webserver.Dispose` disposes `Settings`. Preserve this when adding new matcher-holding settings. Access-control denials send `403` via `DefaultPages`.

### Middleware behavior

`WebserverBase.Middleware` wraps the matched route handler and executes in registration order.

- Middleware runs for all route types, not only API routes.
- Middleware can short-circuit by not calling `next()`.
- `PostRouting` still runs after the route pipeline completes.

## Current package and protocol model

When updating docs or examples, assume:

- `Watson` is the single package consumers install (there is no separate `Watson.Core` package as of v7.0.4)
- HTTP/1.1 is enabled by default
- HTTP/2 and HTTP/3 require explicit configuration
- Alt-Svc is explicit and off by default

Do not write new guidance that describes Watson 7 as `HttpListener` or `http.sys` based.

## API Routes

Watson 7 supports FastAPI-like API routes directly on `WebserverBase`.

### Basic usage

```csharp
WebserverSettings settings = new WebserverSettings("127.0.0.1", 8080, false);
Webserver server = new Webserver(settings, DefaultRoute);

server.Get("/users/{id}", async (req) =>
{
    Guid id = req.Parameters.GetGuid("id");
    return new UserResponse
    {
        Id = id,
        Name = "example"
    };
});

server.Post<CreateUserRequest>("/users", async (req) =>
{
    CreateUserRequest body = req.GetData<CreateUserRequest>();
    req.Http.Response.StatusCode = 201;

    return new UserResponse
    {
        Id = Guid.NewGuid(),
        Name = body.Name
    };
});
```

### Body access rules

For API routes:

- `Post<T>`, `Put<T>`, and `Patch<T>` deserialize into `ApiRequest.Data`
- `req.GetData<T>()` is the normal typed access path
- manual access is still available through `req.Http.Request`

For low-level routes:

- `ctx.Request.DataAsBytes` fully reads and caches the body on first access
- `ctx.Request.DataAsString` fully reads and caches the body on first access
- `await ctx.Request.ReadBodyAsync(ctx.Token)` is the explicit async read path when cancellation-aware body consumption is preferred

### Error handling

Use `WebserverException` from API routes for structured JSON errors.

```csharp
server.Get("/products/{id}", async (req) =>
{
    Guid id = req.Parameters.GetGuid("id");
    throw new WebserverException(ApiResultEnum.NotFound, "Product not found: " + id);
});
```

### Serializer configuration

`WebserverBase.Serializer` controls API-route request/response serialization.

- Default: `DefaultSerializationHelper.CreateDefault()` (reflection-based where reflection-based JSON is enabled, Watson's source-generated metadata only where it is disabled)
- Replaceable by user code
- Used by `ApiRouteHandler`, `ApiResponseProcessor`, and the `AuthenticateApiRequest` denial in `WebserverBase`

```csharp
// Reflection-based; annotated [RequiresUnreferencedCode]/[RequiresDynamicCode]
server.Serializer = new DefaultSerializationHelper();

// Source-generated metadata only; native AOT safe
server.Serializer = new DefaultSerializationHelper(AppJsonContext.Default);
```

If you change API-route serialization behavior, check both:

- `src/WatsonWebserver/Core/Routing/ApiRouteHandler.cs`
- `src/WatsonWebserver/Core/Routing/ApiResponseProcessor.cs`

The reflection-based output of `DefaultSerializationHelper` is a compatibility contract: keep it byte-for-byte
stable, and keep the source-generated path equivalent to it (the `AotSerialization` suite compares them).

### Structured authentication

Use `Routes.AuthenticateApiRequest` for structured auth.

```csharp
server.Routes.AuthenticateApiRequest = async (ctx) =>
{
    string header = ctx.Request.RetrieveHeaderValue("Authorization");
    if (header == "Bearer test-token")
    {
        return new AuthResult
        {
            AuthenticationResult = AuthenticationResultEnum.Success,
            AuthorizationResult = AuthorizationResultEnum.Permitted,
            Metadata = new AuthMetadata
            {
                UserId = 1
            }
        };
    }

    return new AuthResult
    {
        AuthenticationResult = AuthenticationResultEnum.NotFound,
        AuthorizationResult = AuthorizationResultEnum.DeniedImplicit
    };
};
```

Route helpers default to pre-authentication. Use `auth: true` for post-authentication registration.

### Health checks

Health checks are configured with `UseHealthCheck`.

```csharp
server.UseHealthCheck(health =>
{
    health.Path = "/health";
    health.RequireAuthentication = false;
    health.CustomCheck = async (token) =>
    {
        return new HealthCheckResult
        {
            Status = HealthStatusEnum.Healthy,
            Description = "OK"
        };
    };
});
```

### Timeouts

API-route timeouts are configured through `Settings.Timeout.DefaultTimeout`.

```csharp
server.Settings.Timeout.DefaultTimeout = TimeSpan.FromSeconds(30);

server.Get("/slow", async (req) =>
{
    await Task.Delay(TimeSpan.FromMinutes(1), req.CancellationToken);
    return new SlowResponse
    {
        Completed = true
    };
});
```

When the timeout fires:

- the linked request token is cancelled
- Watson returns HTTP `408`
- API routes receive a structured timeout response

### OpenAPI

Use `UseOpenApi` plus fluent route metadata.

```csharp
server.UseOpenApi(api =>
{
    api.Info.Title = "Example API";
    api.Info.Version = "7.0.0";
});

server.Get(
    "/users/{id}",
    async (req) => new UserResponse(),
    openApi: metadata =>
    {
        metadata.Summary = "Get a user";
    });
```

## Low-level routes

Traditional `Func<HttpContextBase, Task>` routes remain first-class.

```csharp
private static async Task EchoBody(HttpContextBase ctx)
{
    byte[] body = ctx.Request.DataAsBytes;

    ctx.Response.StatusCode = 200;
    ctx.Response.ContentType = "application/octet-stream";
    await ctx.Response.Send(body, ctx.Token);
}
```

Important:

- every route must send a response or throw
- do not send a response from `PostRouting`
- set chunked or SSE mode before the first send call

## Protocol notes

### HTTP/1.1

- keep-alive is supported
- chunked request and response paths exist
- request parser and response writer hot paths are performance-sensitive
- `HttpRequest.IsRequestBodyComplete` decides whether the connection can be reused: true once the body was read by any accessor, including all `Content-Length` bytes of `Request.Data` (`ContentLengthStream.BytesRemaining`). A new way of reading the body must keep it true
- `PrefixBufferedStream` returns the bytes it holds without waiting for more; a pipelined request may be complete already

### HTTP/2

- h2c prior-knowledge support exists
- flow control, GOAWAY, stream lifecycle, and HPACK coverage exist
- per-stream behavior matters more than per-connection assumptions

### HTTP/3

- depends on QUIC runtime availability
- the repo intentionally handles graceful degradation when QUIC is unavailable
- Alt-Svc integration is explicit

### Response framing and fields (all protocols)

- `Core/HttpResponseFraming.cs` decides when content, `Content-Length`, and `Transfer-Encoding` may be sent (1xx/204/304/HEAD carry no content; streamed responses never declare `content-length`). Use it from every transport rather than re-deriving the rules
- `Core/HttpFieldValidator.cs` validates field names and values; `HttpResponseBase.EnsureValidFields` removes invalid response fields and throws before anything is written
- Default response headers are only the four CORS headers; do not add request-only headers or caching policy to `DefaultHeaders`
- Every raw HTTP/2 test reader asserts `content-length` equals the DATA total (`Http2SharedTestUtilities.AssertContentLengthMatchesData`); keep new readers doing the same

### Response source streams

- `Response.Send(long, Stream)` owns the stream: each protocol's override releases it in a `finally` through `ResponseSourceStream.Release`, which skips the request body stream. Keep new send paths doing the same; the `ResponseStreamDisposal` suite covers every outcome on each protocol

### TLS certificates

- `ServerCertificateProvider` sets the server certificate on both handshake paths (TCP `BuildClientStreamAsync`, QUIC `BuildQuicConnectionOptionsAsync`). With `Settings.Ssl.SslCertificateChain` non-empty it uses a cached `SslStreamCertificateContext` (`offline: true`); otherwise it sets `ServerCertificate` as before
- `SslCertificate` and `SslCertificateChain` are read per connection and must stay hot-swappable (Switchboard replaces them on ACME renewal)
- `PfxCertificateFile` loads the whole PKCS#12 collection; `CertificateChainUtilities.SelectIntermediates` drops the leaf and self-issued certificates
- `ServerCertificateContext` does not exist on netstandard2.1; keep that target on `ServerCertificate`
- `SslSettings.CertificateSelector` (8.1.0, .NET 8+): read once per handshake. Null keeps the exact pre-8.1 path (`BuildTcpAuthenticationOptions` plus `ServerCertificateProvider.Apply`, the options overload of `AuthenticateAsServerAsync`). Set, TCP uses the `ServerOptionsSelectionCallback` overload (`SelectTcpServerOptionsAsync`) and QUIC `BuildQuicConnectionOptionsWithSelectorAsync`; both build the same options and replace only the certificate. `InvokeCertificateSelectorAsync` applies `CertificateSelectorTimeoutMs` with `WaitAsync` and turns the timeout into `TimeoutException`. The QUIC accept loop continues after a failed handshake (`IsFailedQuicHandshake`)

### Streaming request bodies

- `Settings.Protocols.StreamRequestBodies` (off by default) dispatches HTTP/2 and HTTP/3 requests at HEADERS time with a forward-only `Request.Data`
- HTTP/2: `Http2RequestBodyStream`, filled by the connection read loop; connection credit is returned on receipt, stream credit on consumption (`OnStreamingBodyConsumed`)
- HTTP/3: `Http3RequestStreamReader` parses request-stream frames incrementally for both modes; `Http3RequestBodyStream` reads from it on demand
- `RequestBodyReader` implements `ReadChunk()`/`ReadBodyAsync()` over both buffered and streaming bodies
- HTTP/3 malformed requests are stream errors (`H3_MESSAGE_ERROR`); QPACK failures are connection errors (`QPACK_DECOMPRESSION_FAILED`)

## Native AOT and trimming

`Watson` and `Watson.Clients` are `IsAotCompatible` on `net8.0` and `net10.0` and build with
`TreatWarningsAsErrors`, so any trim or AOT analyzer warning fails the build. User-facing guide: `AOT.md`.

- Never introduce reflection, `dynamic`, `Type.GetType(string)` with a non-constant name, `MakeGenericType`, or
  `Expression.Compile` in library code paths. Do not suppress IL2xxx/IL3xxx warnings to get a build green.
- Serialize only through `JsonTypeInfo` overloads (`JsonSerializer.Serialize(value, typeInfo)`,
  `options.GetTypeInfo(type)`), never the `JsonSerializerOptions` or generic-inference overloads.
- Any new type Watson serializes itself (responses, errors, documents) must be added to
  `Core/WatsonJsonContext.cs`, along with the runtime types that appear in its `object`-typed members.
- Reflection-based System.Text.Json components may only be created through `Core/JsonReflectionFallback.cs`,
  which returns null when `JsonSerializer.IsReflectionEnabledByDefault` is false. That is the only place
  reflection suppressions are justified.
- After changing serialization, routing, or transport code, publish `Test.Aot` for both `net8.0` and `net10.0`
  and run it with `--require-native` (see Testing commands). Add a check to `Test.Aot` for new features that
  could behave differently under native AOT.

## Telemetry

Watson emits standardized telemetry through the BCL (`System.Diagnostics.Metrics.Meter` and
`ActivitySource`, both named `Watson`) with no dependency on any collector. A host subscribes by name.

- `WebserverTelemetry` (`Core/Telemetry/WebserverTelemetry.cs`) owns the meter and activity source and
  is reachable as `WebserverBase.Telemetry`. Configure behavior through `Settings.Telemetry`
  (`Core/Settings/TelemetrySettings.cs`).
- Contract strings live in `Core/Telemetry/WatsonTelemetryNames.cs` and are treated as public API.
- The four core HTTP metrics use OpenTelemetry semantic-convention names and label sets; everything
  else is under `watson.*`.
- Cardinality rule: `http.route` is always the route **template** (from `ctx.Route`), never the raw
  path. High-cardinality detail belongs on the span, never on a metric label.
- Per-request duration, active-requests, body sizes, and the server span are recorded inline in
  `WebserverBase.ProcessHttpContextAsync`. Connection/stream/exception/WebSocket metrics are wired to
  the existing `WebserverEvents` and `WebserverStatistics` surface inside `WebserverTelemetry`, so the
  transport hot paths are untouched.
- The optional Prometheus endpoint (`Settings.Telemetry.Prometheus`) is served on the existing
  listener via interception in `ProcessHttpContextAsync`, so it opens no extra port. It is backed by a
  `MeterListener` in `PrometheusScrapeCollector`.
- `System.Diagnostics.DiagnosticSource` (10.0.12) is referenced for the `netstandard2.1` target only.
- User-facing usage/consumption guide and metric catalog: `TELEMETRY.md`. The original implementation
  plan and design notes are archived at `archive/TELEMETRY_IMPLEMENTATION_PLAN.md`.

## Testing commands

Use these commands unless the task requires a narrower scope:

```powershell
dotnet build src\WatsonWebserver.sln -c Debug
dotnet run --project src\Test.Automated\Test.Automated.csproj -c Debug -f net10.0 -- --results results.json
dotnet test src\Test.XUnit\Test.XUnit.csproj -c Debug -f net10.0
dotnet test src\Test.Nunit\Test.Nunit.csproj -c Debug -f net10.0
dotnet run --project src\Test.Benchmark\Test.Benchmark.csproj -c Debug -f net10.0 -- --targets Watson7 --protocols http1,http2,http3 --scenarios hello,json
dotnet publish src\Test.Aot\Test.Aot.csproj -c Release -f net10.0 -r <rid> -o artifacts\aot-net10 && artifacts\aot-net10\Test.Aot --require-native
dotnet publish src\Test.Aot\Test.Aot.csproj -c Release -f net8.0 -r <rid> -o artifacts\aot-net8 && artifacts\aot-net8\Test.Aot --require-native
```

All three test runners execute the same shared suite defined in `Test.Shared/WatsonTestSuites.cs`.

`Test.Automated` is the Touchstone CLI runner (exit code 0 on all-pass, 1 on any failure; `--results <path>` exports JSON).

`Test.XUnit` and `Test.Nunit` are the Touchstone xUnit and NUnit adapters for `dotnet test`.

`Test.Benchmark` is for throughput, latency, and allocation validation, not correctness.

`Test.Aot` is published with native AOT and exits 0 on all-pass. A plain `dotnet build` of it runs the trim and AOT
analyzers over the app and both packages with warnings as errors.

## Key files

- `src/WatsonWebserver/Core/WebserverBase.cs`
- `src/WatsonWebserver/Core/WebserverSettings.cs`
- `src/WatsonWebserver/Core/Settings/`
- `src/WatsonWebserver/Core/ApiRequest.cs`
- `src/WatsonWebserver/Core/DefaultSerializationHelper.cs`
- `src/WatsonWebserver/Core/WatsonJsonContext.cs`
- `src/WatsonWebserver/Core/JsonReflectionFallback.cs`
- `src/WatsonWebserver/Core/RequestParameters.cs`
- `src/WatsonWebserver/Core/Routing/ApiRouteHandler.cs`
- `src/WatsonWebserver/Core/Routing/ApiResponseProcessor.cs`
- `src/WatsonWebserver/Core/Health/WebserverHealthExtensions.cs`
- `src/WatsonWebserver/Core/OpenApi/`
- `src/WatsonWebserver/Webserver.cs`
- `src/Test.RestApi/Program.cs`
- `src/Test.Shared/WatsonTestSuites.cs`
- `src/Test.Shared/SharedApiRouteTests.cs`
- `src/Test.Shared/LegacyCoverageSuite.cs`
- `src/Test.Shared/SharedAotSerializationTests.cs`
- `src/Test.Shared/SharedProtocolComplianceTests.cs`
- `src/Test.Aot/Program.cs`
- `src/Test.Benchmark/`

## Coding rules

These rules are mandatory in this repository:

- no `var`
- no tuples in new code
- use `using (...)` statements instead of `using` declarations
- keep `using` statements inside namespace blocks
- XML docs on all public members, even inside non-public types
- public members named `LikeThis`
- private members named `_LikeThis`
- one entity per file
- add null checks on setters where appropriate
- clamp configurable values to reasonable ranges where appropriate
- do not use `JsonElement` property accessors where a typed model should exist

## Practical guidance

- Prefer changing Core when behavior should be shared across HTTP/1.1, HTTP/2, and HTTP/3.
- Prefer transport-specific changes only when protocol framing or connection behavior differs.
- For behavioral fixes, add or update `Test.Automated` coverage first.
- For API-route changes, check README examples and `Test.RestApi`.
- For protocol work, update the archived implementation notes only when the repository actually proves the item.
