using System.Net;
using HttpTriggersShowcase.Middleware;
using HttpTriggersShowcase.Options;
using Microsoft.AspNetCore.Http;

namespace HttpTriggersShowcase.Tests;

public class RateLimitMiddlewareTests
{
    private static RateLimitMiddleware Create(int permits) =>
        new(Microsoft.Extensions.Options.Options.Create(new RateLimitOptions { PermitsPerMinute = permits }));

    private static (DefaultHttpContext Http, FakeFunctionContext Function) CreateContext(
        string path = "/api/v1/orders", string? principal = null, string ip = "10.0.0.1")
    {
        var http = new DefaultHttpContext();
        http.Request.Path = path;
        http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        http.Response.Body = new MemoryStream();
        if (principal is not null)
        {
            http.Request.Headers["X-MS-CLIENT-PRINCIPAL-ID"] = principal;
        }

        return (http, new FakeFunctionContext(http));
    }

    private static async Task<bool> Invoke(RateLimitMiddleware middleware, FakeFunctionContext function)
    {
        var reachedNext = false;
        await middleware.Invoke(function, _ =>
        {
            reachedNext = true;
            return Task.CompletedTask;
        });
        return reachedNext;
    }

    [Fact]
    public async Task RequestsWithinLimit_PassThrough()
    {
        var middleware = Create(3);

        for (var i = 0; i < 3; i++)
        {
            var (http, function) = CreateContext();
            Assert.True(await Invoke(middleware, function));
            Assert.Equal(200, http.Response.StatusCode);
        }
    }

    [Fact]
    public async Task RequestOverLimit_Returns429WithRetryAfter_AndSkipsNext()
    {
        var middleware = Create(2);
        for (var i = 0; i < 2; i++)
        {
            await Invoke(middleware, CreateContext().Function);
        }

        var (http, function) = CreateContext();
        var reachedNext = await Invoke(middleware, function);

        Assert.False(reachedNext);
        Assert.Equal(429, http.Response.StatusCode);
        Assert.True(int.TryParse(http.Response.Headers["Retry-After"].ToString(), out var retryAfter));
        Assert.InRange(retryAfter, 1, 60);
        Assert.Contains("application/json", http.Response.ContentType);
        Assert.True(http.Response.Body.Length > 0);
    }

    [Fact]
    public async Task EachCallerHasItsOwnBudget_ByPrincipalThenByIp()
    {
        var middleware = Create(1);

        Assert.True(await Invoke(middleware, CreateContext(principal: "alice").Function));
        Assert.False(await Invoke(middleware, CreateContext(principal: "alice").Function));
        Assert.True(await Invoke(middleware, CreateContext(principal: "bob").Function));

        Assert.True(await Invoke(middleware, CreateContext(ip: "10.0.0.2").Function));
        Assert.False(await Invoke(middleware, CreateContext(ip: "10.0.0.2").Function));
    }

    [Fact]
    public async Task PrincipalIsPreferredOverIp()
    {
        var middleware = Create(1);

        Assert.True(await Invoke(middleware, CreateContext(principal: "alice", ip: "10.0.0.1").Function));
        Assert.False(await Invoke(middleware, CreateContext(principal: "alice", ip: "10.0.0.9").Function));
    }

    [Fact]
    public async Task HealthEndpoint_IsExemptEvenWhenLimitExhausted()
    {
        var middleware = Create(1);
        await Invoke(middleware, CreateContext().Function);
        Assert.False(await Invoke(middleware, CreateContext().Function));

        for (var i = 0; i < 5; i++)
        {
            var (http, function) = CreateContext(path: "/api/v1/health");
            Assert.True(await Invoke(middleware, function));
            Assert.Equal(200, http.Response.StatusCode);
        }
    }

    [Fact]
    public async Task ZeroPermits_DisablesLimiter()
    {
        var middleware = Create(0);

        for (var i = 0; i < 10; i++)
        {
            Assert.True(await Invoke(middleware, CreateContext().Function));
        }
    }

    [Fact]
    public async Task NonHttpTrigger_PassesThrough()
    {
        var reachedNext = await Invoke(Create(1), new FakeFunctionContext(null));

        Assert.True(reachedNext);
    }
}
