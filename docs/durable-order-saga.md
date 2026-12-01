# Durable Functions order saga (DurableShowcase)

Separate Function App (own task hub `DurableShowcaseHub`, port 7072) so its lifecycle is independent of `HttpTriggersShowcase`.

## Flow

1. Validate the order. Invalid orders are rejected with no side effects.
2. Reserve inventory (retried: 3 attempts, 5s then 10s backoff).
3. If the total is 1000 or more, wait for an approval event or a 24h durable timer. Rejection or timeout releases inventory.
4. Charge payment (retried).
5. Ship every line in parallel (fan-out/fan-in).
6. On any failure, undo completed steps in reverse order (refund, then release). A failing compensation is logged and the rest still run.

Progress is published with `SetCustomStatus` and returned by `GET /orders/saga/{id}`.

## Patterns shown

- Function chaining, fan-out/fan-in, human interaction with timeout, saga compensation.
- Idempotent start: the `Idempotency-Key` header is the instance id.
- Deterministic orchestrator: only `context.CurrentUtcDateTime`, durable timers and activities; no I/O or `Guid.NewGuid` inside it.
- Retry policies via `TaskOptions.FromRetryPolicy`.
- Daily timer purges finished history older than 7 days.

## Demo failure triggers

| Input | Effect |
| --- | --- |
| SKU `OUT-*` | Out of stock at reservation |
| customerId `declined` | Payment fails, inventory released |
| SKU `NOSHIP-*` | Shipping fails, refund then release |

## Run locally

Start Azurite with `docker compose -f local/docker-compose.yml up -d`, then run `DurableShowcase` (Ctrl+F5, so the debugger doesn't pause on the demo's deliberate failures). Use `DurableShowcase/requests.http`.

The showcase Azurite listens on ports 11000-11002 (not the default 10000-10002), so it stays isolated from other Azurite instances. `local.settings.json` carries the matching connection string.

## Tests

`DurableShowcase.Tests` runs the orchestrator against an in-memory `FakeOrchestrationContext`, covering the success, approval, rejection, timeout and compensation paths (10 tests).

## Not covered

- Activities are simulated; real ones must be idempotent per OrderId.
- HTTP endpoints are not unit tested.
- No Azure deployment resources yet: needs its own Function App and storage account.
- Changing orchestrator logic while instances are in flight breaks replay; version carefully.
