using System.Net;
using DurableShowcase.Functions;
using Microsoft.Extensions.Logging.Abstractions;

namespace DurableShowcase.Tests;

/// <summary>
/// Validation paths return before the Durable client is touched, so a null client is safe here.
/// Paths that need the client (start, 404, 409, success) are in <see cref="OrderSagaClientTests"/>.
/// </summary>
public class OrderSagaHttpTests
{
    private readonly OrderSagaClientFunctions _functions = new(NullLogger<OrderSagaClientFunctions>.Instance);
    private readonly FakeFunctionContext _context = new();

    [Fact]
    public async Task Start_returns_400_for_invalid_json()
    {
        var req = new FakeHttpRequest(_context, "not json");
        var response = await _functions.Start(req, null!, CancellationToken.None);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Start_returns_400_for_empty_body()
    {
        var req = new FakeHttpRequest(_context, "null");
        var response = await _functions.Start(req, null!, CancellationToken.None);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("bad key!")]
    [InlineData("a/b")]
    public async Task Start_returns_400_for_invalid_idempotency_key(string key)
    {
        var req = new FakeHttpRequest(_context, """{"customerId":"c1","lines":[]}""", ("Idempotency-Key", key));
        var response = await _functions.Start(req, null!, CancellationToken.None);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Approve_returns_400_when_approver_missing()
    {
        var req = new FakeHttpRequest(_context, """{"approved":true,"approver":""}""");
        var response = await _functions.Approve(req, "x", null!, CancellationToken.None);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Approve_returns_400_for_invalid_json()
    {
        var req = new FakeHttpRequest(_context, "{");
        var response = await _functions.Approve(req, "x", null!, CancellationToken.None);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
