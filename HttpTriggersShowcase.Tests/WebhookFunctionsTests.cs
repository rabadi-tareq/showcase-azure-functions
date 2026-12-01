using System.Text;
using HttpTriggersShowcase.Functions;
using HttpTriggersShowcase.Options;
using HttpTriggersShowcase.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HttpTriggersShowcase.Tests;

public class WebhookFunctionsTests
{
    private const string Secret = "unit-test-secret-1234567890";
    private const string Payload = """{"id":"evt-1","type":"order.created"}""";

    private static WebhookFunctions Create() => new(
        Microsoft.Extensions.Options.Options.Create(new WebhookOptions { Secret = Secret, SignatureHeader = "X-Webhook-Signature" }),
        NullLogger<WebhookFunctions>.Instance);

    private static HttpRequest Request(string body, string? signature)
    {
        var context = new DefaultHttpContext();
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        if (signature is not null)
        {
            context.Request.Headers["X-Webhook-Signature"] = signature;
        }

        return context.Request;
    }

    private static string Sign(string body) => WebhookSignature.Compute(Secret, Encoding.UTF8.GetBytes(body));

    [Fact]
    public async Task ValidSignature_Returns200()
    {
        var result = await Create().Receive(Request(Payload, Sign(Payload)), CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
    }

    [Fact]
    public async Task ValidSignatureWithSha256Prefix_Returns200()
    {
        var result = await Create().Receive(Request(Payload, "sha256=" + Sign(Payload)), CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
    }

    [Fact]
    public async Task TamperedPayload_Returns401()
    {
        var result = await Create().Receive(Request(Payload.Replace("evt-1", "evt-2"), Sign(Payload)), CancellationToken.None);

        Assert.IsType<UnauthorizedResult>(result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-hex")]
    [InlineData("deadbeef")]
    public async Task MissingOrInvalidSignature_Returns401(string? signature)
    {
        var result = await Create().Receive(Request(Payload, signature), CancellationToken.None);

        Assert.IsType<UnauthorizedResult>(result);
    }
}
