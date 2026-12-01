# Step 06 - Hand-off to the next chat

Paste this into a new chat: "Read steps/06-handoff.md and continue from 'Next steps'."

## Rules from the repo instructions (keep following)
- Ask for one terminal command at a time and append `2>&1 | clip` so the user can copy output.
- Do not run long-running scripts yourself; ask the user to run them.
- Save step notes in `steps/`, analysis notes in `docs/`.
- Edits to existing files have sometimes failed to save: after editing, verify on disk (grep or Select-String).
- No git commits or branch advice. Keep replies short.
- Azure work (second Function App, Bicep, Event Grid) is on hold until the user says otherwise.

## State of the solution (local only)
- Two Functions apps: `DurableShowcase` (port 7072, route prefix `api/v1`) and `HttpTriggersShowcase` (port 7071, prefix `api/v1`).
- Both use ONE Docker Azurite container `showcase-azurite`, started with
  `docker compose -f local\docker-compose.yml up -d`.
- Azurite is isolated on host ports **11000-11002** (not the default 10000-10002) because the user runs other Azurite instances for other repos. Both `local.settings.json` files carry a full connection string for those ports.
- Run both apps with **Ctrl+F5** (without debugger). With F5 the debugger pauses on the deliberate demo exceptions in `OrderActivities.cs` and freezes the host.
- The host must be fully restarted after editing `local.settings.json` (verify the process start time).
- Do not run `curl -H` with quoted ETag values from PowerShell 5.1 inline; the quotes get stripped. Pass headers with `-H "@file"`.

## Verified live (against isolated Azurite)
- DurableShowcase: small order, payment declined / shipping failure / out of stock (compensation, about 20s because of retries), approval wait + approve, second approve (409), reject, terminate, idempotent replay, 404, `/health`. 16 tests pass.
- HttpTriggersShowcase: health, create + replay + 400s, queue consumer, status (principal header), get + ETag 304, patch (200/412/428/409), cancel (204/409), list, SSE, inbound webhook signature, upload URL + SAS PUT + export + range 206, outbound webhook delivery with valid HMAC (`timestamp.body`).
- Details also in `steps/05-remaining-items.md`.

## Not done
- Blob-trigger validation output (only visible in the app console).
- Optional: local startup script wiring for the stack (user runs scripts themselves).
- Azure (on hold): second Function App for Durable (own storage account, ideally same plan), Bicep, Event Grid subscription for BlobCreated (missing from the ARM template).

## Tests added after this hand-off was written
- `OrderDeadLetterFunctionTests` (poison handler), `RateLimitMiddlewareTests`.
- `BlobBackedStateTests`: integration facts against the local Azurite blob endpoint (default `http://127.0.0.1:11000/devstoreaccount1`, override with env var `SHOWCASE_AZURITE_BLOB_ENDPOINT`). They skip automatically when it is unreachable. Each test uses fresh random container names.
- `DurableShowcase.Tests/OrderSagaClientTests` with a hand-rolled `FakeDurableTaskClient`: start, replay, 404, 409, approve, terminate, purge.

## Next steps
1. Decide with the user when to resume Azure work.

## Housekeeping
- The user has an npm-installed Azurite (node) on 10000-10002 for other repos. Do not stop it.
- `DurableShowcase/host.json` logging is quietened (`Azure.Core`, `Azure.Storage`, `Host.Triggers.DurableTask` at Warning).
- `docs/durable-order-saga.md` has the run instructions (ports, Ctrl+F5).
