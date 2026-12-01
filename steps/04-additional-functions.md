# Step 04 - Additional functions

Status: done. Solution builds; 38 tests pass (21 original, 17 new). Not yet exercised against live Azurite.

- Added health, order query/ETag/PATCH/DELETE, poison-queue handler, hourly cleanup timer, and webhook replay protection.
- Added `Microsoft.Azure.Functions.Worker.Extensions.Timer` 4.3.1.
- `IOrderStatusStore` gained `ListAsync` and `DeleteOlderThanAsync`.
- `requests.http` entries 14-19 cover the new endpoints.
- Concepts: `docs/03-additional-functions.md`.

Open: the replay guard is single-instance; cancel does not stop an already-queued message; ideas not built (SSE, Durable Functions, outbound webhooks, Event Grid/blob triggers, range downloads).
