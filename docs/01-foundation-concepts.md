# Shared foundation - concepts

## Execution model
The Functions host talks to the isolated worker over two channels: HTTP is proxied to the worker's embedded Kestrel, while non-HTTP bindings (for example `[QueueOutput]`) travel over gRPC. This is why the project uses `ConfigureFunctionsWebApplication()`: it exposes native `HttpContext`, `IActionResult` and `ProblemDetails`.

## Serializer alignment
Three JSON layers exist and do not share settings. `Program.cs` applies one rule set (camelCase, string enums, ignore nulls) to all of them:
- `Microsoft.AspNetCore.Http.Json.JsonOptions` - used by `Request.ReadFromJsonAsync` and `Response.WriteAsJsonAsync` (for example the middleware's ProblemDetails). A plain `Configure<JsonSerializerOptions>` is not read by it.
- `Microsoft.AspNetCore.Mvc.JsonOptions` - used when an `IActionResult` such as `OkObjectResult` or `AcceptedResult` is formatted.
- `WorkerOptions.Serializer` - used for binding payloads such as queue messages.

## Middleware (`HttpPipelineMiddleware`)
- Runs for every trigger type, so it returns early when `GetHttpContext()` is null.
- Singleton lifetime: it only takes singleton dependencies.
- Registered first, so it is outermost.
- Correlation ID: read from `X-Correlation-ID` or generated, put in a logging scope, and set on the response headers before the function runs, so it is already present on streamed responses and is re-applied after an error clears the response.
- Exceptions become RFC 7807 `ProblemDetails`; 5xx responses do not leak exception messages.
- `Response.HasStarted` is checked before writing, so an active stream is never corrupted.
- Client-cancelled requests are logged and not turned into errors.

## Configuration
`WebhookOptions`, `StorageOptions` and `ExternalGatewayOptions` are validated with data annotations and `ValidateOnStart`, so a bad configuration fails at startup.

## Outbound HTTP
`IExternalGatewayClient` is a typed client from `IHttpClientFactory` with an explicit timeout and `PooledConnectionLifetime`, avoiding SNAT port exhaustion. Locally `ExternalGateway:Enabled` is `false`, so the pre-check always passes.

## Throttling
`host.json` sets `maxConcurrentRequests` 100, `maxOutstandingRequests` 200 and `dynamicThrottlesEnabled`.

## Local profile
`local/docker-compose.yml` runs Azurite in Docker Desktop. `local.settings.json` uses `UseDevelopmentStorage=true`. CORS lists explicit origins.
