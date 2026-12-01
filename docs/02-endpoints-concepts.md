# Endpoints - concepts

All routes sit under the `api/v1` prefix from `host.json`. Trigger methods stay thin: they take a `CancellationToken`, forward it to every async call, and delegate to injected services.

## Endpoint 1 - `POST /orders` (ingestion gate)
Auth level `Function` (app-to-app, `x-functions-key`).

Flow in `OrderFunctions.CreateOrder`:
1. `Idempotency-Key` header is required, otherwise 400.
2. The body is read with `ReadFromJsonAsync` and validated with data annotations, including each order line (`lines[0].Quantity`). Invalid input returns `ValidationProblemDetails` (400).
3. `IIdempotencyStore.TryBeginAsync` is an atomic check-and-set: only one concurrent caller gets `Started`. `InProgress` returns 409. `Completed` replays the stored 202 (with `Idempotent-Replayed: true`) and does not queue again.
4. `IExternalGatewayClient.PreCheckAsync` (typed `IHttpClientFactory` client) runs as a lightweight pre-check. A rejection returns 422 and releases the key so the client can retry.
5. On success the order is recorded as `Accepted`, the key is marked `Completed`, and the function returns `CreateOrderMultiOutput`.

`CreateOrderMultiOutput` carries two properties: `[HttpResult]` for the 202 with a `Location` header (`/api/v1/orders/{id}/status`), and `[QueueOutput("orders-ingest")]` for the message. Every early exit returns the same type with `Message = null`, so the host skips enqueueing.

Why queue: the Azure load balancer cuts HTTP connections at 230 seconds regardless of `functionTimeout`, so slow work goes to a queue and the client polls.

Limits of `[QueueOutput]`: bindings are dispatched after the method returns, so a queue write failure cannot be caught in the function. If you need explicit error handling or a custom visibility delay, inject `QueueClient` instead. Also, the HTTP trigger and the queue consumer in one Function App share the same process, memory and scale controller.

If anything fails after the key was claimed, the `finally` block releases it.

## Order processor (supporting)
`OrderProcessorFunction` consumes `orders-ingest`, moves the order to `Processing`, waits 3 seconds, then `Completed`. It exists so status polling has something to observe. The queue message is deserialized with the worker serializer, which is why the three JSON layers must match.

## Endpoint 2 - `GET /orders/{id:guid}/status`
Auth level `Anonymous` on purpose: user authentication is delegated to Entra ID Easy Auth or API Management, which pass the identity in `X-MS-CLIENT-PRINCIPAL`.
- The route constraint `{id:guid}` rejects non-GUID ids before the function runs.
- `?includeDetails=true` adds details, including who is asking.
- `ClientPrincipal.TryParse` decodes the Base64 JSON header. A missing or malformed header returns 401. An unknown order returns 404.
- Anonymous means the Functions host does not authenticate. If the app is reachable without Easy Auth or APIM in front, the header can be forged. Locally that is accepted for the showcase.

## Endpoint 3 - `POST /webhooks/events`
Auth level `Anonymous`: the caller authenticates with an HMAC signature, not a function key.
- No `[FromBody]` binding. The raw bytes are read first (1 MB limit, 413 above it).
- The expected value is `HMAC-SHA256(secret, rawBody)` in hex, optionally prefixed `sha256=`, in `X-Webhook-Signature`.
- Comparison uses `CryptographicOperations.FixedTimeEquals` to avoid timing attacks. Non-hex input is treated as a mismatch.
- Mismatch returns 401. JSON is only deserialized after verification succeeds.
- The secret comes from `IOptions<WebhookOptions>`; it is validated at startup (minimum 16 characters).

## Endpoint 4 - documents
Auth level `Function`.
- `POST /documents/upload-url`: accepts small JSON metadata (`fileName`, `contentType`, `sizeBytes`), checks the allowed content types and the 500 MB limit (400 on violation), then returns a short-lived, create/write-only blob SAS URL and its expiry. The file bytes go straight from the client to blob storage and never enter the worker, which keeps them out of the ~1.5 GB Consumption memory limit and the 100 MB request limit. The client uploads with `PUT` and the header `x-ms-blob-type: BlockBlob`.
- `GET /documents/{id:guid}/export`: returns a `FileStreamResult` over a blob read stream, so memory stays flat for large files. The function must not dispose the stream; `FileStreamResult` owns it and disposes it when the response completes. A missing document returns 404.
- `BlobDocumentService` implements both `ISasTokenService` and `IDocumentReader`. SAS generation needs a shared-key connection string, which Azurite provides locally.

## State stores
`Storage__StateStore` selects the implementation. `InMemory` (local default) uses singleton in-memory stores that reset on restart and do not work across instances. `Blob` (Azure) uses `BlobIdempotencyStore` and `BlobOrderStatusStore`: idempotency begins with a blob create using `If-None-Match: *`, so only one concurrent caller across all instances gets `Started`; status records are JSON blobs in the `Storage__StateContainer` container.
