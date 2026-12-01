using HttpTriggersShowcase.Models;
using HttpTriggersShowcase.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace HttpTriggersShowcase.Functions;

public sealed class DocumentFunctions(ISasTokenService sasTokens, IDocumentReader documents)
{
    /// <summary>Endpoint 4a: validates metadata and hands back a short-lived write-only SAS URL; the bytes never touch the worker.</summary>
    [Function("CreateUploadUrl")]
    public async Task<IActionResult> CreateUploadUrl(
        [HttpTrigger(AuthorizationLevel.Function, "post", Route = "documents/upload-url")] HttpRequest req,
        CancellationToken cancellationToken)
    {
        var body = await req.ReadFromJsonAsync<DocumentUploadRequest>(cancellationToken);
        var errors = body is null
            ? new Dictionary<string, string[]> { ["body"] = ["A request body is required."] }
            : RequestValidator.Validate(body);

        if (body is not null && errors.Count == 0)
        {
            if (!DocumentPolicy.AllowedContentTypes.Contains(body.ContentType!))
            {
                errors["contentType"] = [$"Allowed content types: {string.Join(", ", DocumentPolicy.AllowedContentTypes)}."];
            }

            if (body.SizeBytes > DocumentPolicy.MaxSizeBytes)
            {
                errors["sizeBytes"] = [$"Maximum size is {DocumentPolicy.MaxSizeBytes} bytes."];
            }
        }

        if (errors.Count > 0)
        {
            return new BadRequestObjectResult(new ValidationProblemDetails(errors));
        }

        var documentId = Guid.NewGuid();
        var sas = await sasTokens.CreateUploadSasAsync(documentId, cancellationToken);
        return new OkObjectResult(new DocumentUploadResponse(documentId, sas.UploadUrl, sas.ExpiresAt));
    }

    /// <summary>Endpoint 4b: streams the document out. The stream is not disposed here; FileStreamResult owns it.</summary>
    [Function("ExportDocument")]
    public async Task<IActionResult> Export(
        [HttpTrigger(AuthorizationLevel.Function, "get", Route = "documents/{id:guid}/export")] HttpRequest req,
        Guid id,
        CancellationToken cancellationToken)
    {
        var stream = await documents.OpenReadAsync(id, cancellationToken);
        if (stream is null)
        {
            return new NotFoundObjectResult(new ProblemDetails { Status = 404, Title = "Document not found." });
        }

        return new FileStreamResult(stream, "application/octet-stream")
        {
            FileDownloadName = $"{id:N}.bin",
            EnableRangeProcessing = true,
        };
    }
}
