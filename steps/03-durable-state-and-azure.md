# Step 03 - Durable state, Docker, Azure settings

Status: done (build passes; tests deferred by request).

- Pinned `Azure.Storage.Blobs` to 12.30.2.
- Added `Services/BlobOrderStores.cs`: blob-backed idempotency (atomic create with If-None-Match) and order status, safe across instances.
- `Storage__StateStore` selects `InMemory` (local default) or `Blob` (Azure) in `Program.cs`. `Storage__StateContainer` names the container.
- Added `HttpTriggersShowcase/Dockerfile`, `.dockerignore`, and `local/secrets/host.json` (fixed local keys).
- `infra/subscription-deploy.json` now sets Storage, Webhook, ExternalGateway app settings and a `webhookSecret` secure parameter. Runtime default is `10.0`. JSON validated.
- Easy Auth (`authsettingsV2`, allow anonymous) is created only when `entraClientId` is set. APIM (Consumption, `/v1` API, rate limit, `x-functions-key` header) is created only when `apimPublisherEmail` is set; `apimFunctionKey` is supplied after the first code deploy.

Open: set the real gateway URL and secret at deploy time; the function app is still directly reachable (not locked to APIM); run the tests and a live Azurite smoke test.
