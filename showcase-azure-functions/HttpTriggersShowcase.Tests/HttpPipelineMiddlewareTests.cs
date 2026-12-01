using System.Text;
using System.Text.Json;
using HttpTriggersShowcase.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging.Abstractions;

namespace HttpTriggersShowcase.Tests;

public class HttpPipelineMiddlewareTests
{
    private sealed class StartedResponseFeature : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }

    private static (DefaultHttpContext Http, FakeFunctionContext Function) CreateContext(bool responseStarted = false)
    {
        var http = new DefaultHttpContext();
        http.Response.Body = new MemoryStream();
        if (responseStarted)
        {
            http.Features.Set<IHttpResponseFeature>(new StartedResponseFeature());
        }

        return (http, new FakeFunctionContext(http));
    }

    private static HttpPipelineMiddleware Create() => new(NullLogger<HttpPipelineMiddleware>.Instance);

    [Fact]
    public async Task UnhandledException_BecomesProblemDetails500()
    {
        var (http, function) = CreateContext();

        await Create().Invoke(function, _ => throw new InvalidOperationException("secret detail"));

        Assert.Equal(500, http.Response.StatusCode);
        http.Response.Body.Position = 0;
        var body = await new StreamReader(http.Response.Body).ReadToEndAsync();
        using var json = JsonDocument.Parse(body);
        Assert.Equal(500, json.RootElement.GetProperty("status").GetInt32());
        Assert.DoesNotContain("secret detail", body);
    }

    [Fact]
    public async Task ResponseAlreadyStarted_DoesNotWriteErrorBody()
    {
        var (http, function) = CreateContext(responseStarted: true);

        await Create().Invoke(function, _ => throw new InvalidOperationException("boom"));

        Assert.Equal(0, http.Response.Body.Length);
    }

    [Fact]
    public async Task CorrelationId_IsEchoedWhenProvided()
    {
        var (http, function) = CreateContext();
        http.Request.Headers[HttpPipelineMiddleware.CorrelationHeader] = "abc-123";

        await Create().Invoke(function, _ => Task.CompletedTask);

        Assert.Equal("abc-123", http.Response.Headers[HttpPipelineMiddleware.CorrelationHeader].ToString());
    }

    [Fact]
    public async Task CorrelationId_IsGeneratedWhenMissing()
    {
        var (http, function) = CreateContext();

        await Create().Invoke(function, _ => Task.CompletedTask);

        Assert.True(Guid.TryParse(http.Response.Headers[HttpPipelineMiddleware.CorrelationHeader].ToString(), out _));
    }

    [Fact]
    public async Task NonHttpTrigger_PassesThroughWithoutError()
    {
        var called = false;

        await Create().Invoke(new FakeFunctionContext(null), _ =>
        {
            called = true;
            return Task.CompletedTask;
        });

        Assert.True(called);
    }
}
