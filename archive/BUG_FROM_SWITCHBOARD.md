# Bug report from Switchboard: HTTP/2 issues in Watson 7.3.3

Found while making Switchboard (a reverse proxy built on Watson) stream SSE, chunked bodies and gRPC over HTTP/2.
Watson version: 7.3.3 (commit `fa4e743`). Platform: .NET 10, macOS and Linux (Docker).

There are three issues:

1. **Bug:** chunked HTTP/2 responses carry a wrong `content-length` header. Fix this first.
2. **Limitation:** HTTP/2 request bodies reach the handler only after the client finishes sending.
3. **Questionable defaults:** default response headers include request-only headers and `Cache-Control: no-cache`.

A section on why the test suite misses issue 1 follows them.

---

## 1. HTTP/2 chunked responses send `content-length: 0` (bug)

### Symptom

A handler that sets `ChunkedTransfer = true` and calls `SendChunk(...)` on an HTTP/2 connection sends a HEADERS
frame with `content-length` set to the `ContentLength` property, which is usually `0`. DATA frames with the real
body follow. This breaks RFC 9113 §8.1.1, which requires `content-length` to equal the total DATA payload, and
says a mismatched response is malformed.

- **curl** rejects the response with `curl: (16) Error in the HTTP2 framing layer` (nghttp2:
  `PROTOCOL_ERROR`, "content-length mismatch").
- **Browsers** (Chromium, Firefox) also reject a content-length mismatch on h2. We expect them to fail the
  same way, but haven't tested them.
- **.NET `HttpClient`** accepts the response and reads the whole body, which is why this goes unnoticed in .NET
  tests.
- **gRPC clients** built on nghttp2 or Go's h2 fail. Every gRPC response is a streamed body plus trailers, so
  any Watson gRPC server that streams hits this.

HTTP/1.1 is not affected: it sends `Transfer-Encoding: chunked` and no `Content-Length`. HTTP/3 is not
affected either, because `Http3Response` already checks for it.

### Where

`src/WatsonWebserver/Http2/Http2Response.cs`, in `BuildResponseHeaders()` (around line 731):

```csharp
if (!ServerSentEvents)
{
    headers.Add(new HpackHeaderField { Name = "content-length", Value = ContentLength.ToString() });
    emittedHeaders.Add("content-length");
}
```

Compare with `src/WatsonWebserver/Http3/Http3Response.cs` (around line 571), which is correct:

```csharp
if (!ServerSentEvents && !ChunkedTransfer)
```

`BuildSimpleResponseHeaders()` (around line 772) and the cached `GetEncodedSimpleResponseHeaders()` (around line
786) always emit `content-length` too. `IsSimpleResponseHeaderPath()` (around line 777) excludes SSE but not
`ChunkedTransfer`, so a chunked response with no custom headers and no default headers also takes this path.

### Fix

```csharp
// BuildResponseHeaders()
if (!ServerSentEvents && !ChunkedTransfer)
{
    headers.Add(new HpackHeaderField { Name = "content-length", Value = ContentLength.ToString() });
    emittedHeaders.Add("content-length");
}

// IsSimpleResponseHeaderPath()
if (ServerSentEvents) return false;
if (ChunkedTransfer) return false;
```

Changing only `IsSimpleResponseHeaderPath()` keeps chunked responses off the simple and cached paths, so those
paths don't need a change.

Check the same condition in the trailers path (`BuildTrailerHeaders()`). Trailers already strip `content-length`
(around line 951), which is correct.

### Reproduce

```csharp
var settings = new WebserverSettings { Hostname = "127.0.0.1", Port = 8080 };
settings.Protocols.EnableHttp2 = true;
settings.Protocols.EnableHttp2Cleartext = true;
var server = new Webserver(settings, async ctx =>
{
    ctx.Response.ChunkedTransfer = true;
    await ctx.Response.SendChunk(Encoding.UTF8.GetBytes("first\n"), false);
    await ctx.Response.SendChunk(Encoding.UTF8.GetBytes("second\n"), true);
});
server.Start();
```

```
$ curl -sv --http2-prior-knowledge http://127.0.0.1:8080/
< HTTP/2 200
< content-length: 0
...
curl: (16) Error in the HTTP2 framing layer
```

After the fix, curl prints `first` and `second`, exits 0, and shows no `content-length` header.

### Switchboard's current workaround

For streamed HTTP/2 responses, Switchboard sets `ServerSentEvents = true` while still writing raw bytes with
`SendChunk`, because that is the one path that leaves out `content-length`. The side effect: Watson adds
`Cache-Control: no-cache` when the origin sent none (around line 737). The workaround is marked
`// Watson 7.3.3 h2 content-length workaround` in `GatewayService.cs`, and Switchboard will remove it after a
Watson release with the fix.

### Why the tests don't catch it

- **`Test.Shared/SharedHttp2SmokeTests.cs`.** The route `/test/chunked-wire` exercises exactly this case. Its
  test reads frames with `Http2SharedTestUtilities.ReadResponseAsync` and checks only `:status == "200"` and the
  body text. It never compares `content-length` with the number of DATA bytes received, so
  `content-length: 0` followed by 19 bytes passes.
- **`Test.CurlInterop`** would catch it, because curl enforces the length. But its HTTP/2 cases cover only
  `/benchmark/hello` (buffered), `/benchmark/echo` (buffered) and `/benchmark/sse`. SSE is the one streaming
  path that omits `content-length`, so no curl case covers chunked responses over HTTP/2.
- **`Test.CurlInterop` is not run automatically.** It is a standalone program, and `Test.Automated`,
  `Test.XUnit` and `Test.Nunit` don't reference it.
- **.NET `HttpClient`** accepts the mismatch, so any test that uses it passes.

### Suggested tests

1. **Smoke test check.** In the `chunked-wire` test, and in a shared helper used by every raw-frame HTTP/2 test,
   assert that `content-length` is absent, or equal to the total DATA payload length when present. Applying it
   to every raw h2 response catches the whole class of bug.
2. **New smoke tests:**
   - a chunked response with no custom headers and `DefaultHeaders` cleared, to cover the simple-header path;
   - a chunked response with trailers.
3. **Curl case.** Add a `/benchmark/chunked` route to `Test.CurlInterop`, run `curl --http2` against it, and
   assert exit code 0 and the expected body. Add the same over HTTP/3 if curl supports it.
4. **Wire curl interop into the automated runners.** Skip it when `curl` isn't on the PATH (a
   `CurlCapabilities` check already exists), so CI machines with curl catch interoperability bugs that .NET
   clients hide.

---

## 2. HTTP/2 requests reach the handler only after END_STREAM (limitation)

### Symptom

On HTTP/2, a route handler runs only after the client has sent the whole request body.

- `Http2ConnectionSession` collects DATA frames into `Http2PendingRequest` (`AppendBody`, around line 498).
- It calls `DispatchRequestAsync` only when it sees END_STREAM (around lines 413, 426 and 510).
- `Http2Request.ReadChunk` always throws `InvalidOperationException` (`Http2Request.cs`, around line 181).

As a result, a handler cannot:

- start responding while the client is still sending, which is required for **gRPC client-streaming and
  bidirectional streaming** (both ends stream at once on one HTTP/2 stream);
- proxy a large upload without buffering all of it in memory, up to `IO.MaxRequestBodySize`;
- run any long-lived duplex exchange over HTTP/2.

HTTP/1.1 has `ReadChunk` for incoming chunked bodies, but HTTP/1.1 can't carry gRPC.

### Suggested change

When the HEADERS frame arrives without END_STREAM, dispatch the request right away, backed by a request body
stream that DATA frames feed:

- a bounded pipe or channel per stream, filled from the connection's read loop;
- handler reads through `Request.Data` (a stream) or a working `ReadChunk`, which returns `IsFinal` on
  END_STREAM;
- flow control: send WINDOW_UPDATE as the handler consumes data rather than as it arrives, so a slow handler
  pushes back on the client instead of using memory;
- request trailers, which arrive in a final HEADERS frame, exposed after the body completes;
- RST_STREAM from the client cancelling the body stream and `ctx.Token`.

To avoid breaking existing apps, this could be opt-in (for example `Settings.Protocols.Http2StreamingRequests`)
or per route. `DataAsBytes` and `DataAsString` would keep working by reading the stream to the end.

HTTP/3 probably has the same shape. Check `Http3` request dispatch as well.

---

## 3. Default response headers (questionable defaults)

`Core/Settings/HeaderSettings.cs`, `CreateDefaultHeaders()` (around line 40), adds these headers to every
response:

| Header | Problem |
|---|---|
| `Accept: */*` | Request header; means nothing in a response. |
| `Accept-Language: en-US, en` | Request header. |
| `Accept-Charset: ISO-8859-1, utf-8` | Request header (and deprecated). |
| `Host: localhost:8000` | Request header. `Webserver.cs` (around line 230) also overwrites it with the actual host and port, so it reveals the bound address in every response. |
| `Connection: close` | Conflicts with keep-alive on HTTP/1.1, and is a forbidden connection-specific header on HTTP/2 and HTTP/3 (RFC 9113 §8.2.2), so it must not be emitted there. Check that the h2/h3 paths filter it. |
| `Cache-Control: no-cache` | Makes every response uncacheable unless the app removes it. Apps that don't know about the default can't figure out why CDNs and browsers never cache their responses. |

A proxy is hit hardest: Switchboard has to remove all of these, or origin responses get rewritten. It now removes
them in its own code. For other Watson apps, consider changing the default to an empty set, or just the CORS
headers, in a major version, with a note in the migration guide.

Related: `HttpResponse.cs` adds `Cache-Control: no-cache` in SSE mode with `Headers.Add` (around lines 480 and
1146). When the app already set `Cache-Control`, this produces a duplicate or combined value such as
`no-cache, no-store`. Check for an existing value first, as the HTTP/2 path does.

---

## Priority

1. **Issue 1:** a one-line fix plus tests. It breaks every non-.NET HTTP/2 client that receives a streamed
   response from Watson.
2. **Issue 3, the SSE `Cache-Control` duplicate:** small.
3. **Issue 2:** a larger change, needed only for client and bidirectional gRPC streaming and large HTTP/2
   uploads.
4. **Issue 3, the default header set:** a breaking change, so it belongs in a major version.
