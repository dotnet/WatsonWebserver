# Change Log

## Current Version

`v8.1.2`

## v8.1.2

Security fix release for HTTP/1.1: a request could be hidden in the body of another one (request smuggling) behind a proxy that reads the message differently. Upgrade when Watson runs behind a proxy or load balancer.

- Fixed: trailer fields after a chunked body stayed on the connection, where the rest of them was read as the next request. They are now read with the body, checked, and discarded (at most 64 KB)
- Fixed: a request whose `Transfer-Encoding` does not end in `chunked` was handled as if it had no body, and its body was read as the next request. It is now answered with 400, as are codings other than `chunked`, `gzip`, `x-gzip`, and `deflate`. Before, any value that contained the text `chunked` counted as `chunked`
- Chunked bodies are read strictly: 400 for bytes after the data of a chunk, for a chunk size with a sign or with white space before it, for a size line of more than 8 KB, and for lines that do not end in CRLF
- Request headers: 400 for white space between a header name and the colon, for a carriage return without a line feed, and for a `Content-Length` with a sign
- Fixed: `Stop()` and `Dispose()` left open keep-alive connections working. A client that reused one, such as a proxy with a connection pool, was still answered by a server that had been stopped, after the application had released what its routes use. Over HTTP/1.1 an idle connection now closes at once, and a request that arrives on it after the stop is not answered, so the client sends it again on a new connection. HTTP/2 and HTTP/3 connections get GOAWAY, refuse new streams, and close when the streams that run are finished. A request that is being handled when `Stop()` is called is still answered
- Upgrading: a client that sends such requests now gets 400 and the connection is closed. `ReadChunk()` and `Http1ChunkReader.ReadAsync` consume the trailer fields with the final chunk
- Added 38 cases to the `Http1RequestBodies` suite for request framing, 4 for stopping, and 3 to `ProtocolGap`

## v8.1.1

Bug fix release for HTTP/1.1 request bodies: connections are reused after uploads, and pipelined requests no longer stall.

- Fixed: with `Settings.IO.EnableKeepAlive` on, the connection was closed after every request whose body the handler read through `Request.Data`, even when it had read all of it. The response said `Connection: close` and the client had to open a new connection for its next request. The connection now stays open once all `Content-Length` bytes have been read from `Request.Data`, as it already did for `ReadBodyAsync()`, `DataAsBytes`, and `DataAsString`. It still closes when part of the body was not read, or when the response started before the body was read
- Fixed: a pipelined request could stall. When a client sent a request before the answer to the one before it had arrived, and both reached the server in one read, the server waited for more bytes although the second request was already complete
- A chunked request body is copied once. `ReadChunk()` reads each chunk into one array instead of a new buffer for each read, a growing `MemoryStream`, and a final copy. At most 1 MiB is reserved before data arrives, whatever length the chunk declares
- Upgrading: as with `ReadBodyAsync()`, the request's token is now canceled when the client disconnects after its body was read through `Request.Data`. Before, the handler ran to the end without noticing
- Added the `Http1RequestBodies` suite to `Test.Shared` (19 cases, consumed by all three runners)

## v8.1.0

Feature release: choose the server certificate for each TLS handshake, for example by the server name the client sent (SNI).

### Certificate selection per handshake

- Added `Settings.Ssl.CertificateSelector` (`Func<SslCertificateSelectionContext, CancellationToken, ValueTask<SslStreamCertificateContext>>`, default `null`, .NET 8 and later). When set, it is called once for each TLS handshake on the TCP listener (HTTP/1.1 and HTTP/2) and on the QUIC listener (HTTP/3). Returning a certificate context serves it, with its intermediates, for that handshake; returning `null` serves `SslCertificate` and `SslCertificateChain` as before. ALPN, protocol versions, and client certificate settings are built exactly as without a selector
- `SslCertificate` (or `PfxCertificateFile`) is still required with a selector: it is served when the selector returns `null`, including to clients that send no server name
- Added `SslCertificateSelectionContext`: `ServerName` (the SNI name, empty when the client sent none), `ClientHello`, `LocalEndPoint`, `RemoteEndPoint`, and `IsQuic`
- The selector may complete asynchronously, so a certificate can be obtained during the handshake. TCP uses the `SslStream.AuthenticateAsServerAsync(ServerOptionsSelectionCallback, ...)` overload; QUIC calls it from `QuicListenerOptions.ConnectionOptionsCallback`
- Added `Settings.Ssl.CertificateSelectorTimeoutMs` (default 30000, clamped to 100-600000). A selector that throws or runs past the timeout fails that handshake only; the exception (a `TimeoutException` for a timeout) is raised through `Events.ExceptionEncountered`, and the listener keeps accepting connections. A selector that ignores its token is abandoned at the timeout
- Unchanged when no selector is set: the handshake path, its options, and its allocations are the same as in 8.0.4

### HTTP/3 listener

- Fixed: an exception from `QuicListener.AcceptConnectionAsync` for one connection whose handshake failed (for example a client offering no common TLS parameters, or now a certificate selector that throws) ended the HTTP/3 accept loop, so the listener could stop accepting HTTP/3 connections until the server was restarted. A failed handshake is now reported through `Events.ExceptionEncountered` and the loop continues; only stopping the server ends it

### Tests

- Added the `TlsCertificateSelector` suite to `Test.Shared` (10 cases, consumed by all three runners): selection by SNI over HTTP/1.1 and HTTP/2 (ALPN still negotiates `h2`), HTTP/3 (where QUIC is available), the context values including an empty server name for an IP connection, a null answer falling back to the configured certificate and chain, an asynchronous selector, a throwing selector and a selector past its timeout failing only their own handshakes, and assigning and clearing the selector at runtime while an open connection keeps its certificate
- `TlsChainProbeClient` can connect every request to a loopback port, so a test sends any server name without DNS

## v8.0.4

Bug fix release: a client canceling a request no longer drops its HTTP/2 connection.

- Fixed: when a client reset an HTTP/2 stream, the server could close the whole connection without a GOAWAY, failing every other request on it. The session canceled the request and then read its context to raise `RequestAborted` and `RequestorDisconnected`, but canceling let the request finish and dispose that context first, and the resulting `NullReferenceException` ended the session. A handler that threw on cancellation hit this rarely. One that caught the cancellation and returned normally was much more exposed. A request now waits for the session to finish with its context before disposing it
- HTTP/3 had the same ordering when a connection was lost, which could skip canceling the connection's remaining requests. It is fixed the same way
- Fixed: `RequestAborted` and `RequestorDisconnected` could each be raised twice for one request when the request and its disconnect monitor detected the disconnect at the same moment
- Added a case to the HTTP/2 resilience tests that forces the HTTP/2 order above

## v8.0.3

Bug fix release: two races in starting and restarting the server.

- Fixed: `Start()` could leave HTTP/3 dead until the server was restarted. It launched the HTTP/3 accept loop before marking the server as listening, and a loop that ran first saw the server as stopped and exited. Clients then connected but hung until they timed out, while HTTP/1.1 and HTTP/2 worked normally. In testing this hit up to a few percent of starts. `StartAsync()` was not affected, nor were servers without HTTP/3, which is off by default
- Fixed: calling `Stop()` and then `Start()` or `StartAsync()` on the same server could leave it marked as not listening, on every protocol. The stopped run's accept loop cleared the flag as it ended, even if the server had already been restarted. `IsListening` then returned false, `Stop()` threw, and the accept loops could exit
- Added two cases to the `ProtocolCompliance` suite in `Test.Shared`, covering both races
- `Watson.Clients` 8.0.2 -> 8.0.3 (versioned in lockstep; no client code changes)

## v8.0.2

Bug fix release: streams passed to `Response.Send(long, Stream)` are always disposed.

- Fixed: `Response.Send(long contentLength, Stream stream)` leaked the stream, along with any file handle or lock released on its disposal. HTTP/1.1 disposed it only after sending a complete, non-empty body: not for a zero content length, a HEAD, 204, or 304 response, a failed read, a rejected send, or a client that disconnected partway through. HTTP/2 and HTTP/3 never disposed it
- Watson now owns the stream on every protocol and disposes it however the send ends. The exception is the request body stream (`ctx.Request.Data`), which belongs to the connection, so echoing it back leaves the connection usable
- Upgrading: code that kept using a stream after `Send` returned on HTTP/2 or HTTP/3, or after an empty or failed HTTP/1.1 response, must no longer do so. Disposing the stream yourself after `Send` remains safe
- Dependency update: `System.Text.Json` 10.0.12 -> 10.0.16, for [GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg) and [GHSA-mr7c-36pq-2g89](https://github.com/advisories/GHSA-mr7c-36pq-2g89)
- Added the `ResponseStreamDisposal` suite to `Test.Shared` (27 cases, consumed by all three runners): complete, non-seekable, empty, HEAD, 204, failed-read, abandoned, and rejected responses, and request-body echo with connection reuse, each over HTTP/1.1, HTTP/2, and HTTP/3 (where QUIC is available)
- `Watson.Clients` 8.0.1 -> 8.0.2 (versioned in lockstep; no client code changes)

## v8.0.1

Bug fix release: TLS servers now send their intermediate CA certificates.

### TLS certificate chain

- Fixed: during the TLS handshake Watson sent only the server's leaf certificate. The intermediates that link it to a trusted root were sent only if the operating system happened to find them in its own certificate stores: never on macOS, not in a fresh Linux container, and only sometimes on Windows. Clients that do not already hold the intermediate or fetch it through AIA (curl, OpenSSL, Java, Go, .NET clients with a custom trust store, most API clients) rejected the connection. This affected every certificate issued through an intermediate, including Let's Encrypt, ZeroSSL, Google Trust Services, DigiCert, and private CAs, on the TCP (HTTP/1.1 and HTTP/2) and QUIC (HTTP/3) listeners
- Added `Settings.Ssl.SslCertificateChain` (`X509Certificate2Collection`, default `null`). Its certificates are sent after `SslCertificate`, leaf first and root omitted, the same as nginx with `ssl_certificate fullchain.pem` and Kestrel. The leaf and any self-signed (root) certificates in the collection are skipped, so a full chain from an ACME service can be assigned as is. Watson supplies the chain through `SslStreamCertificateContext`, built without network access (`offline: true`), so no AIA or OCSP fetch happens during a handshake
- Fixed: `PfxCertificateFile` loaded only the certificate with the private key and discarded the rest of the file, so a correctly built full-chain PFX still served only the leaf. The whole file is now loaded: the certificate with the private key becomes `SslCertificate`, and the file's other non-self-signed certificates fill `SslCertificateChain` unless the caller has already set it
- `SslCertificate` and `SslCertificateChain` are still read on each new connection, so certificates can be replaced at runtime (for example after an ACME renewal); connections already open keep their certificate. The certificate context is cached and rebuilt only when the certificate, the chain collection, or the chain's contents change. Assigning `SslCertificate` clears a chain that was loaded from the PFX file, because it belongs to the previous certificate; a chain the caller assigned is kept
- Unchanged when no chain is configured: a self-signed certificate, or a PFX holding only the leaf, is passed to the TLS stack as before
- On netstandard2.1 the TLS stack offers no way to supply a chain, so `SslCertificateChain` is not sent there; the PFX file is still loaded the same way

### Tests

- Added the `TlsCertificateChain` suite to `Test.Shared` (11 cases, consumed by all three runners). It builds a root, intermediate, and leaf in memory, and connects with a client that trusts only the root, is given no intermediates, and never downloads certificates. It checks that the intermediate is sent and the root is not, that the chain builds over HTTP/1.1, HTTP/2, and HTTP/3 (where QUIC is available), and that PFX files with and without a password and a root supply the chain. It also covers replacing the certificate and chain at runtime, changing the chain collection in place, the PFX chain being cleared or kept on reassignment, and unchanged behavior for a self-signed certificate
- `Test.Aot` checks chain delivery over TLS for HTTP/1.1 and HTTP/2 under native AOT (51 checks on .NET 8 and .NET 10)
- `Watson.Clients` 8.0.0 -> 8.0.1 (versioned in lockstep; no client code changes)

## v8.0.0

Protocol-compliance release. The major version reflects the smaller default response header set; see [Upgrading to 8.0.0](#upgrading-to-800).

### HTTP/2 chunked responses

- Fixed: a response written with `SendChunk()` on HTTP/2 declared the first chunk's size as `content-length` whenever the response had no extra headers and a known first-chunk length. RFC 9113 section 8.1.1 makes a `content-length` that does not equal the DATA total malformed, so curl/nghttp2, Go, Envoy, gRPC clients, and browsers reset the stream with `PROTOCOL_ERROR`. Streamed (chunked and server-sent event) responses on HTTP/2 and HTTP/3 now never carry `content-length`, and an application-set `Content-Length` header is not forwarded on them
- Fixed: HTTP/1.1 no longer sends an application-set `Content-Length` together with `Transfer-Encoding: chunked` (RFC 9112 section 6.2), and ignores an application-set `Transfer-Encoding`

### Streaming request bodies (HTTP/2 and HTTP/3)

- Added `Settings.Protocols.StreamRequestBodies` (default `false`). When enabled, HTTP/2 and HTTP/3 requests are dispatched as soon as their headers arrive, and `Request.Data` is a forward-only stream the handler reads while the client is still sending. This enables long-lived uploads and bidirectional (gRPC-style) streaming
- HTTP/2: connection-level credit is returned as DATA arrives and stream-level credit as the handler reads, so a slow handler applies backpressure to its own stream without blocking siblings. HTTP/3 reads DATA frames from the QUIC stream on demand, so QUIC flow control applies the backpressure
- A body shorter or longer than its `content-length` resets the stream (`PROTOCOL_ERROR` / `H3_MESSAGE_ERROR`), a body over `IO.MaxRequestBodySize` resets it (`CANCEL` / `H3_REQUEST_CANCELLED`), and a client reset fails the pending read with `IOException`. Request trailers are available once the body has been read to the end
- When the response completes before the body has been read, Watson sends `RST_STREAM(NO_ERROR)` (RFC 9113 section 8.1) or aborts reading with `H3_NO_ERROR` (RFC 9114 section 4.1)
- `ReadChunk()` now works on HTTP/2 and HTTP/3 in both modes (previously it threw). Each chunk is the next block of body bytes; the chunk ending the body has `IsFinal` set
- `Http2StreamStateMachine` transitions are now synchronized, because the connection read loop and handler tasks can both drive a streaming request

### Response framing and field validation

- Fixed: 1xx, 204, and 304 responses, and responses to HEAD, never carry content on any protocol (RFC 9110 sections 6.4.1, 9.3.2, 15.3.5, 15.4.5). Data a handler sends for them is discarded. On HTTP/2 a bodiless response ends the stream on its HEADERS frame
- Fixed: 1xx and 204 responses no longer send `Content-Length` (RFC 9110 section 8.6), and 304 responses send it only when the handler set a nonzero length. 1xx and 204 never send `Transfer-Encoding`
- Fixed: response header and trailer values containing CR, LF, or NUL, and names that are not valid tokens, were written to HTTP/1.1 responses verbatim, allowing response splitting. Such fields are now removed and the send throws `InvalidOperationException`, so the route's exception handling produces a 500. `DefaultHeaders` are validated at startup (`WebserverConfigurationException`)
- HTTP/2 and HTTP/3 now trim leading and trailing whitespace from response field values (RFC 9113 section 8.2.1) and never send `TE` (RFC 9113 section 8.2.2)

### Default response headers

- Changed: `HeaderSettings.DefaultHeaders` now contains only `Access-Control-Allow-Origin`, `Access-Control-Allow-Methods`, `Access-Control-Allow-Headers`, and `Access-Control-Expose-Headers`. `Accept`, `Accept-Language`, `Accept-Charset`, and `Host` are request fields with no defined meaning on a response; `Cache-Control: no-cache` disabled caching of every response; `Connection: close` was always overridden by Watson's keep-alive logic
- `WebserverSettings.UseMachineHostname` only chose the value of the removed `Host` response header. It is retained for compatibility and no longer affects responses

### HTTP/3

- Fixed: malformed requests (invalid, duplicate, missing, or misplaced pseudo-headers, uppercase names, connection-specific headers, `content-length` mismatches, invalid trailers) are stream errors of type `H3_MESSAGE_ERROR`, as RFC 9114 section 4.1.2 requires. Previously they closed the whole connection and every other request on it
- Fixed: QPACK literals with the never-indexed (N) bit were rejected. Clients set that bit on sensitive fields such as `authorization` and `cookie` (RFC 9204 section 4.5.6), so those requests failed. They are now accepted
- Fixed: QPACK decoding failures close the connection with `QPACK_DECOMPRESSION_FAILED` (RFC 9204 section 2.2), and a nonexistent static-table index no longer escapes the stream handler as an unhandled exception
- Fixed: a request stream that ends inside a frame is `H3_FRAME_ERROR` instead of being treated as complete, and control-stream or reserved frame types on a request stream are `H3_FRAME_UNEXPECTED` (RFC 9114 sections 7.1 and 7.2)
- Fixed: request DATA is read incrementally instead of allocating each frame at its declared length; header sections are bounded by `Http3.MaxFieldSectionSize`, or `IO.MaxIncomingHeadersSize` when that is 0. A buffered body over `IO.MaxRequestBodySize` closes the connection with `H3_EXCESSIVE_LOAD`, matching HTTP/2's connection error
- Fixed: Watson advertised `SETTINGS_MAX_FIELD_SECTION_SIZE = 0`, which tells clients that no request headers fit. With the default of 0 the setting is now omitted, meaning no advertised limit (RFC 9114 section 7.2.4.1)

### Resource and flow-control hardening

- Fixed: HTTP/2 pre-allocated a request buffer of the declared `content-length`, so a single HEADERS frame could allocate up to 2 GB. Pre-allocation is capped at 1 MiB and a declared length over `IO.MaxRequestBodySize` is rejected before any body arrives
- Fixed: HTTP/2 and HTTP/3 kept a copy of every streamed (`SendChunk`, `SendEvent`, stream) response in memory for the life of the request. Streamed bytes are no longer retained
- Fixed: HTTP/2 connection and stream WINDOW_UPDATE thresholds are now derived from the actual window sizes, so very small `InitialWindowSize` values no longer stall and very large values no longer delay credit
- Fixed: HTTP/2 and HTTP/3 request `content-length` values must be plain digits (`+5` and ` 5` were accepted)

### Tests

- Added the `ProtocolCompliance` suite to `Test.Shared` (41 cases, consumed by all three runners): HTTP/1.1, HTTP/2, and HTTP/3 framing for chunked, trailer, 204, 304, and HEAD responses; CR/LF header rejection; default headers and their validation; HTTP/2 and HTTP/3 streaming (early dispatch, duplex echo, flow-control backpressure, `content-length` mismatches, client reset, trailers, body limits); HTTP/3 stream-versus-connection errors, truncated frames, control frames on request streams, and QPACK failures; and curl interoperability for HTTP/2 (and HTTP/3 where curl supports it), skipped when curl is not installed
- Every raw HTTP/2 response read by the shared test utilities is now checked for a `content-length` that matches its DATA (RFC 9113 section 8.1.1)
- Updated 16 legacy HTTP/3 cases to expect a stream error with a usable connection, and replaced the never-indexed QPACK case with a valid never-indexed field that must be accepted. Re-captured the HTTP/2 golden frame fixtures; the only difference is the removed default headers
- h2spec 2.6.0 against dedicated h2c listeners, in both buffered and streaming modes: 144 of 144 applicable RFC 9113 checks pass, with the two RFC 7540 self-dependency checks not applicable as before
- `Test.Aot` adds native AOT checks that chunked and 204 responses declare no length, and that a 300 KB HTTP/2 upload read with `ReadChunk()` completes in both buffered and streaming modes (49 checks on .NET 8 and .NET 10)
- `Watson.Clients` 7.3.3 -> 8.0.0 (versioned in lockstep; no client code changes)

### Upgrading to 8.0.0

- **Default headers.** Responses no longer carry `Accept`, `Accept-Language`, `Accept-Charset`, `Cache-Control: no-cache`, or `Host`. If a client or cache relied on `Cache-Control: no-cache`, add it back: `settings.Headers.DefaultHeaders["Cache-Control"] = "no-cache";`. Server-sent event responses still send `Cache-Control: no-cache`
- **HTTP/2 chunked responses** no longer carry `content-length`. A client that read the first chunk's length as the response length now reads the stream to its end, which is the correct behavior
- **Bodiless responses.** Data sent for 204, 304, or HEAD responses is discarded, and 204 responses no longer include `Content-Length: 0`
- **Invalid header values** (CR, LF, NUL, or a non-token name) now make the send throw instead of being written. Invalid `DefaultHeaders` fail at startup
- **HTTP/3 malformed requests** reset only their stream. A client that relied on the connection closing must handle `H3_MESSAGE_ERROR` on the stream
- **HTTP/3 never-indexed QPACK fields** are accepted, and QPACK errors use `QPACK_DECOMPRESSION_FAILED` (new `Http3ErrorCode.QpackDecompressionFailed`)
- **Streaming request bodies** are opt-in. With `StreamRequestBodies` off, request handling is unchanged apart from `ReadChunk()` now working on HTTP/2 and HTTP/3
- No public types or members were removed. Added: `ProtocolSettings.StreamRequestBodies` and `Http3ErrorCode.QpackDecompressionFailed`

## v7.3.2

- Fixed: HTTP/2 PRIORITY, PRIORITY_UPDATE, and unknown frame types no longer close the connection, fixing partially loaded pages and failures in Firefox ([#197](https://github.com/dotnet/WatsonWebserver/issues/197)). Valid PRIORITY frames are ignored without creating streams or advancing the GOAWAY last-stream ID. Malformed PRIORITY receives FRAME_SIZE_ERROR; orphaned CONTINUATION and client PUSH_PROMISE receive PROTOCOL_ERROR
- Fixed: a client resetting one HTTP/2 stream no longer closes sibling requests. Late response writes throw `OperationCanceledException`, raise `Events.RequestAborted`, and skip `Routes.Exception` and `Events.ExceptionEncountered`
- Fixed: committed HTTP/2 frame batches finish with the connection token, preventing request cancellation from interrupting a frame or header block. Transport failures fault the writer and prevent subsequent writes. Terminal stream gates prevent queued HEADERS, DATA, or trailers from following a reset, and unwritten reservations refund connection credit exactly once
- Fixed: late DATA after a server reset is discarded with full connection-window accounting, including padding. Discarded HEADERS are HPACK-decoded to preserve the dynamic table. Recent normal and client-reset closures retain STREAM_CLOSED errors. Closure history is bounded; evicted history uses conservative minimal processing so in-flight DATA and HEADERS after local resets remain safe
- Fixed: large HTTP/2 byte-array and stream responses no longer deadlock with default 65,535-byte flow-control windows ([#198](https://github.com/dotnet/WatsonWebserver/issues/198)). Available DATA is submitted before waiting for more credit. Small batched responses now reserve flow-control credit too
- Fixed: inbound frame lengths are checked before payload allocation/read, including initial SETTINGS and CONTINUATION. SETTINGS ACK frames now receive the same payload and stream-ID validation as other SETTINGS
- Fixed: idle-stream RST_STREAM and WINDOW_UPDATE, invalid lower stream creation, and misplaced HPACK table-size updates now receive the required protocol errors. Stream-window overflow resets only the affected stream
- Fixed: incremental SETTINGS retain unspecified values and apply initial-window deltas to existing streams, including negative windows and resuming blocked responses
- Fixed: peer GOAWAY enters draining state so existing responses and control frames can complete. Dedicated h2c listeners validate malformed prefaces as HTTP/2 instead of falling back to HTTP/1.1
- Added the `Http2Resilience` suite to `Test.Shared`, consumed by all three runners, with raw-frame, TLS, writer cancellation, credit-refund, HPACK, rapid-reset, soak, golden-frame, and explicit RFC 9113 self-dependent PRIORITY/HEADERS coverage. Added an RFC-aware h2spec report interpreter that preserves raw results and keeps applicable failures visible. Native AOT checks now include large responses
- Corrected the 32 KB HTTP/2 body-access test inputs to split DATA at the advertised frame limit; body-content assertions remain unchanged
- `Watson.Clients` 7.3.1 -> 7.3.2 (versioned in lockstep; no client code changes)
- HTTP/3 audit findings are tracked separately in [#200](https://github.com/dotnet/WatsonWebserver/issues/200); ignored-frame/reset rate-limit follow-up is [#199](https://github.com/dotnet/WatsonWebserver/issues/199)

### Compatibility notes

- No public API, dependency, framework, setting, or default changes. Successful in-window HTTP/2 response frame sequences match 7.3.1 after normalizing the Date value. Larger responses can have different DATA boundaries. HTTP/1.1 and HTTP/3 code are unchanged
- Code catching `Http2StreamStateException` around writes to a peer-reset HTTP/2 stream now sees `OperationCanceledException`. Exception callbacks for those requests are replaced by the abort event
- Application handler tasks remain counted until they finish, preserving the existing work bound during rapid resets. The optional SETTINGS_NO_RFC7540_PRIORITIES advertisement is deferred

## v7.3.1

- Fixed: on HTTP/1.1, finishing a chunked response with an empty final chunk (`SendChunk(Array.Empty<byte>(), true)`, the documented pattern) wrote the terminating chunk twice, so the response ended in `0\r\n\r\n0\r\n\r\n`. Node.js clients (Postman/Newman, `http`, `undici`) failed with "Expected HTTP/", on connections kept open after the response (chunked responses carry the default `Connection: close` unless the application sets `Connection: keep-alive`) the client read the extra bytes as the start of the next response, and curl reported leftover bytes. An empty final chunk now writes only the terminator, `0\r\n\r\n`
- Non-empty final chunks, non-final chunks, `Send(...)`, server-sent events, HTTP/2, and HTTP/3 are byte-for-byte unchanged. HTTP/2 and HTTP/3 already ended the stream correctly for an empty final chunk
- `Watson.Clients` 7.3.0 -> 7.3.1 (versioned in lockstep with `Watson`; no code changes)
- Added the `ChunkTerminator` suite to `Test.Shared` (6 cases, wired into all three runners): exact HTTP/1.1 wire bytes for an empty final chunk after data, a bodyless `202` with a single empty final chunk, and a non-empty final chunk, connection reuse after an empty final chunk on a response that opts in to keep-alive, and clean HTTP/2 stream completion for empty final chunks

### Compatibility notes

- No public API, setting, or default changes. The only wire change is that the 5 invalid bytes after an HTTP/1.1 response ending with an empty final chunk are no longer sent. Clients that dropped a pooled connection because unexpected data arrived on it can now reuse it

## v7.3.0

- Native AOT and trimming support on .NET 8 and .NET 10. `Watson` and `Watson.Clients` are marked `IsAotCompatible` for `net8.0` and `net10.0`, and the trim, AOT, and single-file analyzers report no warnings. See [AOT.md](AOT.md)
- Added `DefaultSerializationHelper(IJsonTypeInfoResolver)`, which serializes through source-generated metadata only. Pass a `JsonSerializerContext` declaring the application's types (`new DefaultSerializationHelper(AppJsonContext.Default)`); Watson's own types are combined in automatically
- Added `DefaultSerializationHelper.UsesReflection`
- Added `OpenApiSettings.TypeInfoResolver` for application types used as OpenAPI example, default, or enum values under native AOT
- Watson's own JSON (`ApiErrorResponse`, timeout, authentication, and deserialization errors, `HealthCheckResult`, the OpenAPI document, and the OpenAPI error response) now uses source-generated metadata, so it works when reflection-based serialization is disabled
- The default serializer assigned to `WebserverBase.Serializer` uses reflection where reflection-based serialization is enabled (unchanged), and falls back to Watson's source-generated metadata where it is disabled, so Watson's own responses keep working under native AOT. Serializing an application type with no metadata throws an `InvalidOperationException` that names the type and shows the fix; from an API route this is a structured `500`
- `DefaultSerializationHelper` no longer uses `dynamic`. The reflection-based exception converter writes the same properties as before without the runtime binder, and the `NameValueCollection` converter writes directly to the JSON writer
- `WebserverStatistics` uses `Enum.GetValues<HttpMethod>()` on .NET 5 and later, and `OpenApiParameterMetadata.In` uses `JsonStringEnumConverter<ParameterLocation>`
- Removed the `Microsoft.CSharp` dependency from the `netstandard2.1` target (it was only needed for `dynamic`)
- `WatsonWebserver.csproj` now builds with `TreatWarningsAsErrors`, matching `Watson.Clients`
- `Watson.Clients` 7.2.3 -> 7.3.0 (versioned in lockstep with `Watson`; marked `IsAotCompatible`, no code changes)
- Added the `AotSerialization` suite to `Test.Shared` (24 cases, wired into all three runners): the source-generated serialization path without reflection, compared with the reflection-based path for API errors, health results, application types, exceptions, and OpenAPI 3.0, 3.1, and 3.2 documents, plus end-to-end API routes, typed bodies, errors, timeouts, authentication, and health checks over HTTP
- Added `src/Test.Aot`, a native AOT application published as a native executable for `net8.0` and `net10.0` that exercises routing, API routes, typed bodies, errors, timeouts, authentication, health checks, OpenAPI, middleware, chunked responses, server-sent events, the Prometheus endpoint, and WebSockets through `Watson.Clients`, over HTTP/1.1 and HTTP/2 (h2c)

### Compatibility notes

- Applications that don't use native AOT or trimming need no changes. The default serializer's JSON output, including exceptions, enums, dates, and OpenAPI documents, is byte-for-byte unchanged
- The parameterless `DefaultSerializationHelper()` constructor is now annotated `[RequiresUnreferencedCode]` and `[RequiresDynamicCode]`. Only projects with the trim or AOT analyzers enabled see warnings where they call it: IL2026 under `PublishTrimmed` or `IsTrimmable`, and IL2026 and IL3050 under `PublishAot` or `IsAotCompatible`; with `TreatWarningsAsErrors` those warnings fail the build, which is the intended prompt to use the resolver constructor
- `OpenApiDocumentGenerator` no longer serializes with `SerializerOptions` directly; it copies the options on first use and caches the copy. Changes made to the same `SerializerOptions` instance after the first `Generate` call are not observed (previously they threw, because System.Text.Json locks options after first use); assign a new instance instead
- The `netstandard2.1` target no longer brings in `Microsoft.CSharp` transitively. Projects that used `dynamic` and relied on Watson to supply that package must reference it themselves

## v7.2.3

- Updated `Timestamps` 1.0.12 -> 1.0.13 (packaging and test-dependency refresh; public API unchanged)
- `Watson.Clients` 7.2.2 -> 7.2.3 (versioned in lockstep with `Watson`; no dependency changes)
- Added the `HTTP/1.1 :: Context Timestamp Records Messages` case to the `OptimizationCoverage` suite, covering the `HttpContextBase.Timestamp` surface backed by `Timestamps`: start set at request entry, rapid `AddMessage` calls all recorded, and `End`/`TotalMs` populated once the response completes

## v7.2.2

- Updated `IpMatcher` 1.0.6 -> 1.1.0. Each matcher now holds a bounded least-recently-used match cache (default 4096 entries), `Remove` clears cached matches so an address matched through a removed network stops matching, and `Matcher` implements `IDisposable`
- `AccessControlManager`, `TelemetrySettings`, and `WebserverSettings` now implement `IDisposable` and own the IP matchers they hold. Assigning a different `DenyList`, `PermitList`, `TrustedProxies`, `AccessControl`, or `Telemetry` disposes the replaced instance, and disposing the owner disposes its matchers. Without this, a replaced matcher that had produced a subnet match kept its match cache alive for the life of the process
- `Webserver.Dispose` now disposes its `Settings` (releasing the access-control and trusted-proxy match caches) and keeps the settings instance, instead of replacing it with a newly allocated `WebserverSettings`
- Fixed access-control denials returning `500` instead of `403`: there was no default 403 page, so sending the denial threw. Added `WebserverConstants.PageContent403` and a default 403 entry in `WebserverPages`, and a status code with no default page now sends an empty body instead of failing
- Updated `RegexMatcher` 1.0.9 -> 1.1.0 (entries evaluated in guaranteed insertion order, `Get` returns a snapshot, `ValueExists` uses value equality)
- Updated `System.Text.Json` and `System.Diagnostics.DiagnosticSource` 10.0.11 -> 10.0.12 (`netstandard2.1` target)
- `Watson.Clients` 7.0.15 -> 7.2.2 (now versioned in lockstep with `Watson`): updated `Microsoft.Bcl.AsyncInterfaces` 10.0.11 -> 10.0.12 (net462/net48 targets)
- Updated test and tooling dependencies: Touchstone 0.1.12 -> 0.2.0, NUnit 4.6.1 -> 5.0.0, NUnit.Analyzers 4.14.0 -> 4.15.0, NUnit3TestAdapter 6.2.0 -> 6.3.0, Microsoft.NET.Test.Sdk 18.9.0 -> 18.10.1, RestWrapper 3.3.0 -> 3.3.1, Microsoft.Playwright 1.62.0 -> 1.63.0
- Added the `MatcherDisposal` suite to `Test.Shared` (matcher replacement, sharing, and disposal across all owners, the IpMatcher cache behavior Watson relies on, and end-to-end access-control denial), wired into all three runners

### Compatibility notes

- A matcher, access control manager, or telemetry settings object assigned to Watson settings is owned by them. If you assign the same `Matcher` to more than one owner, replacing or disposing one owner disposes it for the others too. A disposed matcher still matches correctly; it only stops caching
- Disposing a `Webserver` disposes the `WebserverSettings` passed to it. Reusing those settings for another server works, but their IP matchers no longer cache matches. Build new settings for each server where match caching matters

## v7.2.1

- Updated `UrlMatcher` 3.0.2 -> 3.1.0
- Parameter routes (including API routes registered with `Get`, `Post`, and the other helpers, and `HostBuilder.MapParameterRoute`) and parameterized WebSocket routes now support catch-all segments: `/files/{*path}` matches `/files`, `/files/a`, and `/files/a/b/c.txt`, capturing the raw remainder (`""`, `a`, `a/b/c.txt`) with repeated and trailing slashes kept and nothing decoded
- Parameter routes without a catch-all are evaluated before catch-all routes (each group in registration order), so `/api/{*rest}` never shadows `/api/users/{id}` regardless of registration order
- Route patterns are parsed once when a route is added (or when `ParameterRoute.Path`, `ParameterRoute.Method`, or `WebSocketRoute.Path` is set) instead of on every request. An invalid catch-all (not the entire last segment, or more than one) now throws `ArgumentException` at registration, and the route is not added
- OpenAPI documents a catch-all route `/files/{*path}` as `/files/{path}` with a `path` path parameter
- UrlMatcher 3.1.0 fix: a failed parameter match no longer leaves values captured before the failing segment
- Added the `CatchAllRouting` suite (manager, precedence, registration, `HostBuilder`, OpenAPI, and end-to-end HTTP and WebSocket coverage) and the UrlMatcher library's own 358-case suite (`UrlMatcher.*`) to `Test.Shared`, wired into all three runners

### Compatibility notes

- Only route paths that put an asterisk inside braces are affected. `{*name}` was previously an ordinary single-segment parameter named `*name`; it is now a catch-all named `name`. `{*}` was a parameter named `*`; it is now a literal
- Paths such as `/{*rest}/edit` were previously accepted and now throw `ArgumentException` when the route is added
- Parameterized WebSocket routes match the normalized request path (lowercased, trailing slash added), so a WebSocket catch-all value is lowercase and ends with `/`

## v7.2.0

- Added opt-in OpenAPI 3.1 and 3.2 document generation selected via `OpenApiSettings.Version`; OpenAPI 3.0 remains the default so existing documents are byte-for-byte unchanged
- Aligned the 3.1 Schema Object with JSON Schema 2020-12: removed `nullable` in favor of `"null"` type entries (and `anyOf` for nullable `$ref`), replaced `format: binary`/`byte` with `contentMediaType`/`contentEncoding`, and moved schema examples to the `examples` array
- Added 3.1 document surface: `info.summary`, `license.identifier`, `webhooks` (with optional `paths`), `jsonSchemaDialect`, reference `summary`/`description` siblings, and the `mutualTLS` security scheme
- Added 3.2 document surface: `$self`, the first-class `query` method with `additionalOperations` for other non-standard methods, streaming `itemSchema`, hierarchical tags (`summary`/`parent`/`kind`), server `name`, and the OAuth2 device authorization flow with `oauth2MetadataUrl`
- Added `OpenApiSettings.RequireAuthentication` to register `/openapi.json` and `/swagger` behind authentication; the default keeps them public and unchanged
- Fixed OAuth2 and OpenID Connect security schemes being silently dropped from `components.securitySchemes`
- Added generation-time validation (`OpenApiValidationException`) for version-incompatible constructs, mutually exclusive license fields, OAuth2 schemes without flows, nullable schemas without a base type, and duplicate `operationId` values
- Deduplicated the `UseOpenApi` registration path, made the `OpenApiDocumentGenerator` stateless and thread-safe, hardened the OpenAPI error response, emitted HEAD alongside GET for content routes, skipped rather than emitted lossy dynamic-route path templates, and made the Swagger UI asset version configurable via `OpenApiSettings.SwaggerUiVersion`
- Added positive, negative, and HTTP-level OpenAPI coverage in `Test.Shared` (`SharedOpenApiCompositionTests`, `SharedOpenApiEndpointTests`), wired into all three runners, and added `OPENAPI.md`

## v7.1.1

- Refreshed shipping dependencies with no public API changes: `IpMatcher` 1.0.5 -> 1.0.6, `System.Text.Json` 10.0.5 -> 10.0.11, and `System.Diagnostics.DiagnosticSource` 8.0.1 -> 10.0.11, picking up upstream security and reliability servicing
- Hardened access-control IP matching so unsupported or cross-address-family matcher failures are treated as no match, preserving default-permit/default-deny behavior instead of aborting the request
- Refreshed `Watson.Clients` dependencies (net462/net48 targets): `Microsoft.Bcl.AsyncInterfaces` 10.0.0 -> 10.0.11 and `System.Buffers` 4.6.0 -> 4.6.1
- Updated test/tooling dependencies (RestWrapper, Inputty, Newtonsoft.Json, Microsoft.Playwright, Microsoft.NET.Test.Sdk, NUnit + adapter, xUnit visual-studio runner) to current releases and adapted `Test.Routing` to RestWrapper's `SendAsync` API
- Added negative and edge API-route coverage in `Test.Shared`: malformed JSON body returns HTTP 400, unhandled handler exception returns HTTP 500 `InternalError`, empty typed body deserializes to a null model, and unknown JSON fields are ignored

## Unreleased

- Added `Watson.Clients`, a companion package in this repository for outbound websocket client usage
- Added `WatsonWebSocketClient`, `WebSocketClientSettings`, `WebSocketClientStatistics`, and client-side `WebSocketMessage` with whole-message receive semantics and a raw `ClientWebSocket` escape hatch
- Added exhaustive shared websocket-client coverage in `Test.Shared`, wired into both `Test.XUnit` and `Test.Automated`, and extended server/client interop validation through that suite
- Updated `Test.WebsocketClient` to exercise `WatsonWebSocketClient` instead of raw `ClientWebSocket`
- Expanded `README.md` and `MIGRATING_FROM_WATSONWEBSOCKET.md` so WatsonWebsocket client migrations now have first-class documentation alongside the server guidance

## v7.1.0

- Added standardized, OpenTelemetry-shaped telemetry emitted through a `Watson` `Meter` and `ActivitySource`; a host (Radiant, the OpenTelemetry SDK, Prometheus, or any listener) subscribes by name with no dependency taken by Watson on any collector
- Added the four OpenTelemetry HTTP server metrics (`http.server.request.duration`, `http.server.active_requests`, `http.server.request.body.size`, `http.server.response.body.size`) with label sets matching the OpenTelemetry HTTP semantic conventions
- Added `watson.*` metrics for connections, routing (match/unmatched by route type and template), authentication outcomes, aborts/disconnects, server exceptions, received/sent bytes, uptime/up, active HTTP/2 and HTTP/3 streams, and WebSocket sessions/handshakes
- Added a per-request `Server` span with W3C context propagation (`traceparent`/`tracestate`), bidirectional body-size and content-type attributes, and exception events
- Added forwarded-header (`X-Forwarded-For` / `X-Forwarded-Proto`) client-address resolution for spans, gated by `Settings.Telemetry.TrustForwardedHeaders` and a trusted-proxy allow-list; the raw socket peer is always recorded separately as `network.peer.address`
- Added an optional in-process Prometheus scrape endpoint served on the existing Watson listener at a configurable path (`Settings.Telemetry.Prometheus`), so it opens no additional port and cannot create a listener port conflict; disabled by default
- Added `WebserverSettings.Telemetry` (`TelemetrySettings`) and `WebserverBase.Telemetry` (`WebserverTelemetry`); metrics that mirror the existing events and statistics surface are wired to it without touching the transport hot paths
- Added shared telemetry coverage (`SharedTelemetryTests`) exercised through `MeterListener`/`ActivityListener`, wired into both `Test.Automated` and `Test.XUnit`
- Added a `System.Diagnostics.DiagnosticSource` (8.0.1) package reference for the `netstandard2.1` target, where `Meter`/`ActivitySource` are not in-box

## v7.0.15

- Fixed active in-flight caller disconnect propagation so HTTP/1.1 socket disconnects, HTTP/2 `RST_STREAM` frames, and HTTP/3 response-side stream closures cancel the active request token and raise `RequestAborted` / `RequestorDisconnected` while route handlers are still running
- Added shared protocol regression coverage for HTTP/1.1 caller disconnects and HTTP/2 `RST_STREAM` cancellation, wired into both `Test.Automated` and `Test.XUnit`

## v7.0.14

- Fixed HTTP/1.1 disconnect detection so transport aborts on response writes mark the active request aborted, cancel the per-request token, raise `RequestAborted`, and raise the existing `RequestorDisconnected` event
- Implemented the previously-declared `RequestorDisconnected` event plumbing so disconnect observability now works end-to-end instead of remaining dead API surface
- Corrected response observability so failed HTTP/1.1 sends no longer emit a false `ResponseSent` signal, and chunked/SSE finalization no longer marks failed final writes as successful
- Prevented disconnect-triggered response send failures from falling through to the default "route did not send a response" HTTP 500 path
- Added deterministic shared-core coverage for disconnect transport-failure classification, request termination state, and failed final chunk/SSE sends
- Added end-to-end shared smoke coverage for successful chunked/SSE observability and for a client disconnect during a large HTTP/1.1 response, wired into both `Test.XUnit` and `Test.Automated`

## v7.0.13

- Fixed issue `#192`, a shutdown race where disposing the server during active connection teardown could trigger an unobserved task `NullReferenceException` while releasing `_RequestSemaphore`
- Captured the request semaphore per connection so shutdown can safely dispose and null the shared field without breaking in-flight `finally` blocks
- Added regression coverage for disposing the server while idle TCP connections are still unwinding

## v7.0.12

- Added OpenAPI schema composition support: `OpenApiSchemaMetadata.OneOf`, `OpenApiSchemaMetadata.Discriminator`, `OpenApiSchemaMetadata.CreateOneOf(...)`, and `OpenApiSchemaMetadata.WithDiscriminator(...)`
- Added `OpenApiDiscriminatorMetadata` modeling `propertyName` and an optional `mapping`
- Added `OpenApiSettings.Schemas` for registering reusable component schemas emitted under `components.schemas`
- Updated `OpenApiDocumentGenerator` to emit `oneOf`, `discriminator`, and `components.schemas`; the `$ref` short-circuit in `BuildSchema` is preserved for OpenAPI 3.0 compatibility
- Added shared `Test.Shared.SharedOpenApiCompositionTests` covering metadata helpers, component schema registration, `oneOf` with `$ref` branches, discriminator with and without mapping, scalar field regression, and `$ref` short-circuit; wired into `Test.Automated` and `Test.XUnit`

## v7.0.11

- Suppressed CA1416 platform compatibility warnings on QUIC call sites that are already guarded by runtime detection
- Fixed test ordering so the HTTP observability test no longer runs in the middle of the WebSocket test group

## v7.0.10

- Added `netstandard2.1` target for broader runtime compatibility (e.g. Unity, Xamarin, older .NET Core 3.x hosts)
- HTTP/3 and QUIC features require .NET 8 or later; on `netstandard2.1` they are gracefully unavailable
- Added conditional polyfills for `Stream.ReadExactlyAsync`, `SHA1.HashData`, `FrozenDictionary`, `Task.WaitAsync`, `IThreadPoolWorkItem`, and `SslProtocols.Tls13` on older target frameworks
- Added `System.Text.Json` and `Microsoft.CSharp` package references for the `netstandard2.1` target
- Added cross-protocol route method parity test suite covering GET, POST, PUT, DELETE, PATCH, HEAD, and OPTIONS across HTTP/1.1, HTTP/2, and HTTP/3 for static routes, parameter routes, dynamic (regex) routes, content routes, and API routes
- Added `netstandard2.1` compatibility unit tests validating runtime detection, protocol normalization, SHA1 handshake fallback, static route manager dictionary fallback, and server construction

## v7.0.9

- Fixed request timing so `HttpContextBase.Timestamp` starts at request entry instead of first lazy access
- Switched request/response elapsed timing to monotonic stopwatch-based measurement to avoid wall-clock skew spikes
- Added regression coverage for context timing and retained coverage for pooled HTTP/1.1 request-state reset

## v7.0.4

- Merged `Watson.Core` into the `Watson` package as a single assembly
- The `WatsonWebserver.Core` namespace is preserved for backward compatibility
- Core source files now live under `src/WatsonWebserver/Core/`
- Consumers install only the `Watson` NuGet package; there is no longer a separate `Watson.Core` package
- Existing `using WatsonWebserver.Core;` statements require no changes

## v7.0.0

Watson 7.0 is a major release that expands the server from an HTTP/1.1-focused model into a unified multi-protocol platform with shared consumer semantics across HTTP/1.1, HTTP/2, and HTTP/3.

### WebSockets

- Added native Watson 7 HTTP/1.1 WebSocket support with Watson-owned handshake handling and `WebSocketSession`
- Added websocket route registration through `server.WebSocket(...)`, including same-path HTTP and websocket dispatch
- Added websocket session enumeration, connectivity checks, and disconnect-by-guid APIs
- Added websocket observability events for session start, session end, and handshake failure
- Added `Test.WebsocketServer` and `Test.WebsocketClient` interactive sample applications
- Added shared websocket coverage in `Test.Shared`, surfaced through both `Test.XUnit` and `Test.Automated`
- Added initial websocket benchmark coverage in `Test.Benchmark`
- Added websocket-specific documentation in `README.md`, `WEBSOCKETS_API.md`, `MIGRATING_FROM_WATSONWEBSOCKET.md`, and `TESTING.md`

### Protocols And Transport

- Added protocol-level configuration through `WebserverSettings.Protocols`
- Added support in `Watson` for:
  - HTTP/1.1
  - HTTP/2 over TLS
  - HTTP/2 cleartext prior knowledge when explicitly enabled
  - HTTP/3 over TLS/QUIC
- Added runtime HTTP/3 availability detection and startup normalization
- Added Alt-Svc emission support through `WebserverSettings.AltSvc`
- Added HTTP/2 and HTTP/3 connection, request, response, and protocol-processing paths

### Consumer Configuration Surface

- Added `ProtocolSettings`
  - `EnableHttp1`
  - `EnableHttp2`
  - `EnableHttp3`
  - `EnableHttp2Cleartext`
  - `IdleTimeoutMs`
  - `MaxConcurrentStreams`
  - `Http2`
  - `Http3`
- Added `AltSvcSettings`
  - `Enabled`
  - `Authority`
  - `Port`
  - `Http3Alpn`
  - `MaxAgeSeconds`
- Added HTTP/3 tuning through `Http3Settings`
  - `MaxFieldSectionSize`
  - `QpackMaxTableCapacity`
  - `QpackBlockedStreams`
  - `EnableDatagram`
- Retained and extended `WebserverSettings.IO`, `Ssl`, `Headers`, `AccessControl`, `Debug`, and `UseMachineHostname`

### Validation And Runtime Safety

- Added `WebserverSettingsValidator` protocol validation
- Startup now fails fast when:
  - all protocols are disabled
  - HTTP/2 is enabled on a transport that does not support it
  - HTTP/3 is enabled on a transport that does not support it
  - HTTP/2 is enabled without TLS and without explicit cleartext prior-knowledge mode
  - HTTP/3 is enabled without TLS
  - Alt-Svc is enabled while HTTP/3 is disabled
- When HTTP/3 is configured but QUIC is unavailable at runtime, Watson now disables HTTP/3 and Alt-Svc for that process start rather than advertise unsupported behavior

### Request And Response Semantics

- Unified request and response consumption model across protocols through `HttpContextBase`, `HttpRequestBase`, and `HttpResponseBase`
- Added protocol metadata to request and context objects
  - negotiated protocol
  - connection metadata
  - stream metadata
- Clarified chunked-transfer semantics:
  - HTTP/1.1 request `ReadChunk()` remains available for actual chunked transfer-encoding
  - HTTP/2 and HTTP/3 requests now explicitly reject `ReadChunk()` because those protocols do not expose HTTP/1.1 chunk semantics
  - `SendChunk()` and `SendEvent()` remain available across protocols, with HTTP/2 and HTTP/3 using transport-native framing semantics
- Added request trailer support when the protocol permits it
- Added response trailer support when the protocol permits it
- Added `ReadBodyAsync()` to make full-body reads explicit and cache-aware

### FastAPI-Like API Route Integration (SwiftStack)

Watson 7.0 integrates the SwiftStack REST experience directly into the webserver, providing a FastAPI-like developer experience without requiring a separate library.

- Added `server.Get()`, `server.Post<T>()`, `server.Put<T>()`, `server.Patch<T>()`, `server.Delete()`, `server.Head()`, `server.Options()` convenience methods on `WebserverBase`
- Added `ApiRequest` wrapper providing typed access to URL parameters, query parameters, headers, and deserialized request body
- Added `RequestParameters` class with typed accessors (`GetInt`, `GetGuid`, `GetBool`, `GetEnum<T>`, `TryGetValue<T>`, etc.)
- Added automatic JSON serialization of handler return values via `ApiResponseProcessor`
  - `null` returns empty response
  - `string` returns `text/plain`
  - Objects return `application/json`
  - `(object, int)` tuples set custom HTTP status codes
- Added `WebserverException` for structured error responses mapping to HTTP status codes
- Added `ApiErrorResponse` with `ApiResultEnum` for consistent error payloads
- Added middleware pipeline (`MiddlewarePipeline`, `MiddlewareDelegate`) with per-request execution and short-circuit support
- Added structured authentication via `AuthenticateApiRequest` returning `AuthResult` with automatic 401 responses
- Added request timeout support via `WebserverSettings.Timeout` with cooperative cancellation and 408 responses
- Added built-in health check endpoints via `UseHealthCheck()` with custom check delegates
- Added `RoutingGroupApiExtensions` for API route registration on `RoutingGroup` instances
- API routes support all existing Watson features: OpenAPI metadata, exception handlers, pre/post-authentication groups

### Routing, Lifecycle, And Extensibility

- Preserved the existing Watson routing pipeline while aligning it with the 7.0 shared protocol architecture
- Continued support for:
  - preflight routes
  - pre-routing hooks
  - pre-authentication routes
  - authentication hooks
  - post-authentication routes
  - default routes
  - post-routing hooks
- Retained `HostBuilder` fluent configuration support
- Added or expanded lifecycle metadata and cancellation handling through `HttpContextBase`
- Retained `Metadata` on `HttpContextBase` for application-defined request state

### OpenAPI / Swagger

- Added built-in OpenAPI 3.0 document generation
- Added built-in Swagger UI hosting
- Added `UseOpenApi()` extension methods on `WebserverBase`
- Added route-level OpenAPI metadata support for documented endpoints
- Added `Test.OpenApi` coverage and examples

### Performance

The 7.0 optimization program benchmarked each candidate independently and retained only the items that improved throughput without introducing correctness regressions.

Kept optimizations in the 7.0 line:

- Item 3: static-route reads now use frozen snapshots and the normalized path is reused
- Item 4: cached `JsonSerializerOptions` in `DefaultSerializationHelper`
- Item 5: cached serialized header prefixes on the simple-response path
- Item 7: pooled HTTP/1.1 request/response/context objects for keep-alive reuse
- Item 12: lazy header materialization for HTTP/2 and HTTP/3 requests
- Item 17: internal `ConfigureAwait(false)` consistency fix on the response path

Optimization candidates that regressed performance or behavior were benchmarked, documented, and reverted before release.

### Testing And Tooling

- Added `Test.RestApi` interactive server demonstrating all API route integration features
- Replaced `Test.All` with `Test.Automated`
- Added `Test.XUnit` with unit tests for core types (`RequestParameters`, `MiddlewarePipeline`, `AuthResult`, `WebserverException`, `ApiErrorResponse`, `TimeoutSettings`)
- Refactored automated tests to emit:
  - per-test pass/fail result lines
  - per-test runtime
  - final aggregate pass/fail summary
  - final failed-test enumeration
- Expanded automated coverage for the higher-risk 7.0 areas, including:
  - route snapshot coherency
  - serializer behavior
  - cached response header paths
  - pooled HTTP/1.1 object reset behavior
  - HTTP/2 and HTTP/3 lazy header materialization behavior
- Added stable execution scripts and testing documentation for repository contributors

### Breaking Changes And Behavioral Changes

- Watson 7.0 should be treated as a major release for consumers
- Protocol enablement is now explicit and validated
- HTTP/2 cleartext use requires explicit prior-knowledge opt-in
- HTTP/3 requires TLS and depends on runtime QUIC availability
- `ReadChunk()` is now explicitly an HTTP/1.1-only API surface
- Multi-protocol deployments should prefer protocol-agnostic body reads through `ReadBodyAsync()`, `Data`, `DataAsBytes`, or `DataAsString`
- `UseMachineHostname` behavior remains part of the host-handling model and is forced when wildcard hostnames such as `*` or `+` are used

## Previous Versions

### v6.6.0

- Fixed post-authentication content routes calling the pre-authentication handler
- Fixed `PostRouting` not being awaited
- Fixed static `CancellationTokenSource` sharing across contexts
- Added directory traversal protection in content-route file serving
- Added `MaxRequestBodySize`
- Added `MaxHeaderCount`
- Added `IDisposable` support to context, request, and response base classes
- Fixed `MemoryStream` leaks on response paths
- Improved route-manager and body-read performance
- Replaced route-manager `lock` usage with `ReaderWriterLockSlim`
- Added preparatory HTTP/1.1 annotations ahead of protocol work

### v6.5.x

- Added OpenAPI and Swagger support

### v6.4.x

- Minor breaking changes to server-sent events

### v6.3.x

- Changed `SendChunk` to accept `isFinal`
- Added server-sent events
- Minor internal refactor

### v6.2.x

- Added exception-handler support for static, content, parameter, and dynamic routes

### v6.1.x

- Moved `ContentRouteHandler` into `ContentRouteManager`

### v6.0.x

- Major refactor consolidating WatsonWebserver and HttpServerLite concepts
- Consolidated shared types into `WatsonWebserver.Core`
- Removed attribute routes
- Unified constructors
- Simplified SSL configuration around `X509Certificate2`
- Introduced current routing architecture and host-builder changes

### v5.1.x

- Added `HostBuilder`

### v5.0.x

- Moved to `NameValueCollection`
- Reintroduced header and query helper methods on `HttpRequest`

### v4.x

- Added parameter routes
- Added response/request data helper changes
- Added route details within `HttpContext`
- Added improved constructor and hostname behavior
- Added support for unknown HTTP methods

### v3.x

- Added and expanded chunked-transfer support
- Moved route callbacks to async `Task` signatures
- Added stream and callback improvements
- Added statistics and multi-listener support

### v2.x

- Added pre-routing callback
- Added automatic decoding of chunked inbound requests
- Added request and response stream support
- Simplified constructors and response model

### v1.x

- Added static routes, dynamic routes, content routes, whitelist/blacklist behavior, multiple-host support, and early framework portability work
