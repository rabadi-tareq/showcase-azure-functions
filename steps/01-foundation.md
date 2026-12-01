# Milestone 1 - Shared foundation (local profile)

**Status:** done, project builds.

- New project `showcase-azure-functions/HttpTriggersShowcase` (net10.0, isolated worker + ASP.NET Core integration), added to the solution.
- `Program.cs`: `ConfigureFunctionsWebApplication`, aligned JSON rules on ASP.NET Core and Worker layers, fail-fast options, typed `IHttpClientFactory` client.
- `host.json`: `api/v1` prefix and HTTP throttling.
- `local.settings.json`: Azurite storage, explicit CORS origins, placeholder secrets.
- `Middleware/HttpPipelineMiddleware.cs`: correlation ID, ProblemDetails, `HasStarted` guard, non-HTTP trigger guard.
- `local/docker-compose.yml`: Azurite (blob/queue/table) for Docker Desktop.

**Next:** see `02-endpoints-and-tests.md`.
