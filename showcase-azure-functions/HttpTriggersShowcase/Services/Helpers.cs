using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HttpTriggersShowcase.Services;

public static class RequestValidator
{
    public static Dictionary<string, string[]> Validate(object instance, string prefix = "")
    {
        var errors = new Dictionary<string, string[]>();
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(instance, new ValidationContext(instance), results, validateAllProperties: true);

        foreach (var result in results)
        {
            var members = result.MemberNames.Any() ? result.MemberNames : [string.Empty];
            foreach (var member in members)
            {
                var name = prefix + member;
                var message = result.ErrorMessage ?? "Invalid value.";
                errors[name] = errors.TryGetValue(name, out var existing) ? [.. existing, message] : [message];
            }
        }

        return errors;
    }
}

public static class WebhookSignature
{
    private const string Prefix = "sha256=";

    public static string Compute(string secret, ReadOnlySpan<byte> body)
    {
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool IsValid(string secret, ReadOnlySpan<byte> body, string? signatureHeader)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader))
        {
            return false;
        }

        var provided = signatureHeader.Trim();
        if (provided.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            provided = provided[Prefix.Length..];
        }

        byte[] providedBytes;
        try
        {
            providedBytes = Convert.FromHexString(provided);
        }
        catch (FormatException)
        {
            return false;
        }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body);
        return CryptographicOperations.FixedTimeEquals(expected, providedBytes);
    }
}

public sealed record ClientClaim(
    [property: JsonPropertyName("typ")] string Type,
    [property: JsonPropertyName("val")] string Value);

public sealed record ClientPrincipal(
    [property: JsonPropertyName("auth_typ")] string? AuthType,
    [property: JsonPropertyName("name_typ")] string? NameType,
    [property: JsonPropertyName("role_typ")] string? RoleType,
    [property: JsonPropertyName("claims")] IReadOnlyList<ClientClaim>? Claims)
{
    public string DisplayName =>
        Claims?.FirstOrDefault(c => c.Type == NameType)?.Value
        ?? Claims?.FirstOrDefault(c => c.Type is "name" or "preferred_username")?.Value
        ?? "unknown";

    /// <summary>Decodes the Base64 JSON that Easy Auth / API Management puts in X-MS-CLIENT-PRINCIPAL.</summary>
    public static bool TryParse(string? headerValue, out ClientPrincipal? principal)
    {
        principal = null;
        if (string.IsNullOrWhiteSpace(headerValue))
        {
            return false;
        }

        try
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(headerValue));
            principal = JsonSerializer.Deserialize<ClientPrincipal>(json);
            return principal is not null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return false;
        }
    }
}
