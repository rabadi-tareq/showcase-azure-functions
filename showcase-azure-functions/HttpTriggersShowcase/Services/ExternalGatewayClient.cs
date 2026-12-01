using HttpTriggersShowcase.Options;
using Microsoft.Extensions.Options;

namespace HttpTriggersShowcase.Services;

public interface IExternalGatewayClient
{
    Task<bool> PreCheckAsync(string reference, CancellationToken cancellationToken);
}

public sealed class ExternalGatewayClient(HttpClient httpClient, IOptions<ExternalGatewayOptions> options) : IExternalGatewayClient
{
    public async Task<bool> PreCheckAsync(string reference, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return true;
        }

        using var response = await httpClient.GetAsync(
            $"precheck/{Uri.EscapeDataString(reference)}", cancellationToken);
        return response.IsSuccessStatusCode;
    }
}
