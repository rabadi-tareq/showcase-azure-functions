using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Middleware;
using Microsoft.Extensions.Logging;

namespace HttpTriggersShowcase.Middleware;

/// <summary>
/// Registered as a singleton by the worker: depends only on singleton services.
/// Scoped services must be resolved from <c>context.InstanceServices</c>.
/// </summary>
public sealed class HttpPipelineMiddleware(ILogger<HttpPipelineMiddleware> logger) : IFunctionsWorkerMiddleware
{
    public const string CorrelationHeader = "X-Correlation-ID";

    public async Task Invoke(FunctionContext context, FunctionExecutionDelegate next)
    {
        var httpContext = context.GetHttpContext();
        if (httpContext is null)
        {
            await next(context);
            return;
        }

        var correlationId = httpContext.Request.Headers[CorrelationHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(correlationId))
        {
            correlationId = Guid.NewGuid().ToString();
        }

        httpContext.Response.Headers[CorrelationHeader] = correlationId;

        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
        {
            try
            {
                await next(context);
            }
            catch (Exception ex)
            {
                await HandleExceptionAsync(httpContext, ex, correlationId);
            }
        }
    }

    private async Task HandleExceptionAsync(HttpContext httpContext, Exception exception, string correlationId)
    {
        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogInformation("Request cancelled by the client.");
            return;
        }

        var (status, title) = exception switch
        {
            ValidationException => (StatusCodes.Status400BadRequest, "Validation failed"),
            BadHttpRequestException or System.Text.Json.JsonException => (StatusCodes.Status400BadRequest, "Bad request"),
            _ => (StatusCodes.Status500InternalServerError, "An unexpected error occurred"),
        };

        if (status >= 500)
        {
            logger.LogError(exception, "Unhandled exception.");
        }
        else
        {
            logger.LogWarning(exception, "Request rejected: {Title}", title);
        }

        if (httpContext.Response.HasStarted)
        {
            logger.LogWarning("Response already started; cannot write ProblemDetails.");
            return;
        }

        httpContext.Response.Clear();
        httpContext.Response.StatusCode = status;
        httpContext.Response.Headers[CorrelationHeader] = correlationId;

        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Instance = httpContext.Request.Path,
            Detail = status < 500 ? exception.Message : null,
        };
        problem.Extensions["correlationId"] = correlationId;

        await httpContext.Response.WriteAsJsonAsync(problem, httpContext.RequestAborted);
    }
}
