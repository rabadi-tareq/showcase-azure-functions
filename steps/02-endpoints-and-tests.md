# Milestone 2 - Endpoints, tests and smoke requests (local profile)

**Status:** done. Both projects build and all 21 tests pass.

- Endpoint 1: `POST /orders` with idempotency, validation, pre-check and multi-output (202 + queue message).
- Endpoint 2: `GET /orders/{id:guid}/status` with `X-MS-CLIENT-PRINCIPAL` and `?includeDetails`.
- Endpoint 3: `POST /webhooks/events` with raw-body HMAC-SHA256 verification.
- Endpoint 4: `POST /documents/upload-url` (blob SAS) and `GET /documents/{id:guid}/export` (`FileStreamResult`).
- Supporting: `OrderProcessorFunction` queue consumer, in-memory stores, `BlobDocumentService`, validation and signature helpers.
- Tests (`HttpTriggersShowcase.Tests`, xUnit): orders and idempotency (including a concurrency test), webhook signatures, status and principal, and middleware (ProblemDetails, `HasStarted`, correlation ID, non-HTTP triggers).
- `HttpTriggersShowcase/requests.http`: 13 smoke requests.

**Not yet verified:** a live run against Azurite (queue consumer, SAS upload, export streaming).

**Open items for the Azure profile:** durable idempotency and status stores, Easy Auth or APIM in front of the anonymous endpoints, Bicep, pinning `Azure.Storage.Blobs`.

Details: `docs/02-endpoints-concepts.md`.
