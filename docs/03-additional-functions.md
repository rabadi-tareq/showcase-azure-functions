## Additional functions

- **Health** `GET /health` (anonymous): a cheap readiness probe that checks blob storage with a 3-second timeout and returns 200 or 503. Load balancers and APIM can use it without a key.
- **Order queries** (Function auth), in `OrderQueryFunctions`:
  - `GET /orders` filters by `status` and `customerId`, sorts by `createdAt` (default newest first), and pages with `limit` (max 100) and a `cursor` (the last order id of the previous page). A `Link: <...>; rel="next"` header points at the next page. It reads all status records, so it suits a showcase rather than large data sets.
  - `GET /orders/{id}` returns a strong `ETag` derived from the record. `If-None-Match` with the current ETag returns 304.
  - `PATCH /orders/{id}` is a JSON merge patch on `customerId`. `If-Match` is mandatory: missing returns 428, stale returns 412, and a completed or failed order returns 409.
  - `DELETE /orders/{id}` cancels by marking the order `Failed`; completed orders return 409. A message already queued can still overwrite this when the processor runs.
- **Poison queue handler** `HandlePoisonOrder`: a message that failed five deliveries lands in `orders-ingest-poison`, and the handler marks the order `Failed` so clients stop polling.
- **Cleanup timer** `CleanupExpiredState` runs hourly and deletes idempotency keys and status records older than 24 hours. With the in-memory store it only purges status records.
and the same event id twice within the window returns 409. With `Storage__StateStore=Blob` the guard is blob-backed (`BlobWebhookReplayGuard`, first writer wins via `If-None-Match: *`), so it holds across instances; with `InMemory` it only protects one instance.

## Round two

- **Cancel race closed**: `ProcessOrder` skips an order that is already `Failed` and re-reads the status after its work, so a cancel during processing is not overwritten by `Completed`.
- **Range downloads**: `GET /documents/{id}/export` sets `EnableRangeProcessing`, so `Range` requests return 206 partial content.
- **In-code rate limit** (`RateLimitMiddleware`): fixed one-minute window per caller (Easy Auth principal id header, else remote IP), per instance, `RateLimit__PermitsPerMinute` (default 120, 0 disables). Over the limit returns 429 with `Retry-After`; `/health` is exempt. It complements the APIM policy and is not a global limit across instances.
- **Server-Sent Events** `GET /orders/{id}/events` (Function auth): sends `event: status` when the status changes and closes on `completed`/`failed` or after two minutes; clients reconnect with `EventSource`. It polls the status store once a second.
- **Outbound webhooks**: `ProcessOrder` returns an `OrderCompletedEvent` to the `order-events` queue; `DeliverOrderEvent` posts it to `OutboundWebhook__TargetUrl`, signed `HMAC-SHA256("<timestamp>.<body>")` with `OutboundWebhook__Secret`, in the same format the inbound endpoint verifies. A non-2xx response throws, so the queue retries and then poisons. An empty target disables delivery.
- **Upload validation**: the SAS upload bypasses the API, so `ValidateUploadedBlob` (blob trigger) and `ValidateUploadedBlobFromEvent` (Event Grid `BlobCreated`) check size and content type after the fact and delete violating blobs. Use the blob trigger locally; the Event Grid one needs an event subscription in Azure.

Not built: Durable Functions order workflow (it would replace the queue processor and needs its own design decision).
