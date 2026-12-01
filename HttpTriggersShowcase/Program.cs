using System.Text.Json;
using System.Text.Json.Serialization;
using Azure.Core.Serialization;
using HttpTriggersShowcase.Middleware;
using HttpTriggersShowcase.Options;
using HttpTriggersShowcase.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

var builder = FunctionsApplication.CreateBuilder(args);

builder.ConfigureFunctionsWebApplication();

// Outermost middleware: wraps everything registered after it.
builder.UseMiddleware<HttpPipelineMiddleware>();
builder.UseMiddleware<RateLimitMiddleware>();

// One JSON contract for both layers: ASP.NET Core (HTTP) and Worker (bindings such as queue output).
static void ApplyJsonRules(JsonSerializerOptions options)
{
    options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
}

builder.Services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(o => ApplyJsonRules(o.SerializerOptions));
builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(o => ApplyJsonRules(o.JsonSerializerOptions));
builder.Services.Configure<WorkerOptions>(o =>
{
    var serializerOptions = new JsonSerializerOptions();
    ApplyJsonRules(serializerOptions);
    o.Serializer = new JsonObjectSerializer(serializerOptions);
});

// Fail-fast configuration.
builder.Services.AddOptions<WebhookOptions>()
    .Bind(builder.Configuration.GetSection(WebhookOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<StorageOptions>()
    .Bind(builder.Configuration.GetSection(StorageOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<ExternalGatewayOptions>()
    .Bind(builder.Configuration.GetSection(ExternalGatewayOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<RateLimitOptions>()
    .Bind(builder.Configuration.GetSection(RateLimitOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<OutboundWebhookOptions>()
    .Bind(builder.Configuration.GetSection(OutboundWebhookOptions.SectionName));
builder.Services.AddHttpClient<IOutboundWebhookClient, OutboundWebhookClient>(client => client.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) });

// Typed client via IHttpClientFactory: pooled sockets, recycled connections (SNAT hygiene).
builder.Services.AddHttpClient<IExternalGatewayClient, ExternalGatewayClient>((sp, client) =>
{
    var options = sp.GetRequiredService<IOptions<ExternalGatewayOptions>>().Value;
    client.BaseAddress = new Uri(options.BaseUrl);
    client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
})
.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    PooledConnectionLifetime = TimeSpan.FromMinutes(2),
});

if (string.Equals(builder.Configuration["Storage:StateStore"], "Blob", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton<IIdempotencyStore, BlobIdempotencyStore>();
    builder.Services.AddSingleton<IOrderStatusStore, BlobOrderStatusStore>();
    builder.Services.AddSingleton<IIdempotencyCleaner, BlobIdempotencyCleaner>();
    builder.Services.AddSingleton<IWebhookReplayGuard, BlobWebhookReplayGuard>();
}
else
{
    builder.Services.AddSingleton<IIdempotencyStore, InMemoryIdempotencyStore>();
    builder.Services.AddSingleton<IOrderStatusStore, InMemoryOrderStatusStore>();
    builder.Services.AddSingleton<IIdempotencyCleaner, NoOpIdempotencyCleaner>();
    builder.Services.AddSingleton<IWebhookReplayGuard, InMemoryWebhookReplayGuard>();
}
builder.Services.AddSingleton<BlobDocumentService>();
builder.Services.AddSingleton<ISasTokenService>(sp => sp.GetRequiredService<BlobDocumentService>());
builder.Services.AddSingleton<IDocumentReader>(sp => sp.GetRequiredService<BlobDocumentService>());

builder.Build().Run();
