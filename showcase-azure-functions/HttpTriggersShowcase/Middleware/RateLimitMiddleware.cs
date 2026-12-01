using System.Collections.Concurrent;
using HttpTriggersShowcase.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Middleware;
using Microsoft.Extensions.Options;

namespace HttpTriggersShowcase.Middleware;

/// <summary>
/// Fixed-window, per-caller rate limit (per instance). Complements the APIM policy; the key is the Easy Auth
/// principal id when present, otherwise the remote IP. Health probes are exempt.
/// </summary>
public sealed class RateLimitMiddleware(IOptions<RateLimitOptions> options) : IFunctionsWorkerMiddleware
{
    private sealed class Window
    {
        public long Start;
        public int Count;
    }

    private readonly ConcurrentDictionary<string, Window> _windows = new();

    public async Task Invoke(FunctionContext context, FunctionExecutionDelegate next)
    {
        var http = context.GetHttpContext();
        var limit = options.Value.PermitsPerMinute;
        if (http is null || limit <= 0 || http.Request.Path.Value?.EndsWith("/health", StringComparison.OrdinalIgnoreCase) == true)
        {
            await next(context);
            return;
        }

        var key = http.Request.Headers["X-MS-CLIENT-PRINCIPAL-ID"].FirstOrDefault()
            ?? http.Connection.RemoteIpAddress?.ToString()
            ?? "unknown";

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var window = _windows.GetOrAdd(key, _ => new Window { Start = now });
        bool allowed;
        long retryAfter;
        lock (window)
        {
            if (now - window.Start >= 60)
            {
                window.Start = now;
                window.Count = 0;
            }

            window.Count++;
            allowed = window.Count <= limit;
            retryAfter = Math.Max(1, 60 - (now - window.Start));
        }

        if (_windows.Count > 10_000)
        {
            foreach (var pair in _windows)
            {
                if (now - pair.Value.Start >= 120)
                {
                    _windows.TryRemove(pair.Key, out _);
                }
            }
        }

        if (allowed)
        {
            await next(context);
            return;
        }

        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        http.Response.Headers["Retry-After"] = retryAfter.ToString();
        await http.Response.WriteAsJsonAsync(
            new ProblemDetails { Status = 429, Title = "Too many requests." },
            http.RequestAborted);
    }
}
