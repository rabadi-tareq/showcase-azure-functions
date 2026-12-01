# Step 05 - Remaining open items

Status: done except Durable Functions. Solution builds; 44 tests pass (6 new). Not yet exercised against live Azurite.

- Replay guard is blob-backed when `Storage__StateStore=Blob` (multi-instance); cleanup also purges `replay/` blobs.
- Cancel race closed in `ProcessOrder`.
- Range downloads on document export.
- `RateLimitMiddleware` (`RateLimit__PermitsPerMinute`, default 120 per caller per minute per instance).
- SSE `GET /orders/{id}/events`.
- Outbound signed webhooks via the `order-events` queue (`OutboundWebhook__TargetUrl`, `__Secret`).
- Upload validation via blob trigger and Event Grid trigger.
- Packages added: Worker.Extensions.Storage.Blobs 6.7.0, Worker.Extensions.EventGrid 3.4.2.
- ARM template sets `Storage__UploadContainer`.
- Concepts: `docs/03-additional-functions.md`.

Open: Durable Functions workflow (design decision); Event Grid subscription for BlobCreated is not in the ARM template; no tests for the blob-backed classes or the rate limiter.

Live Azurite smoke test (done, isolated Azurite on ports 11000-11002): create/replay/validation, queue consumer, status, get + ETag 304, patch (200/412/428/409), cancel (204/409), list, SSE, webhook signature, upload URL + SAS PUT + export + range 206, health. Not exercised: poison queue (the poison handler needs a message that deserializes but still makes `ProcessOrder` fail; a unit test with a fake store is the better fit), blob-trigger validation output. Outbound webhook delivery was verified against a local listener: signed `order.completed` event arrived with a valid `timestamp.body` HMAC (set `OutboundWebhook__TargetUrl` / `__Secret` in local.settings.json to enable; left unset locally so deliveries are skipped).
