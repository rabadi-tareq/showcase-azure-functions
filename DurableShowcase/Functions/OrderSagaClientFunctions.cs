using System.Net;
using System.Text.Json;
using DurableShowcase.Models;
using DurableShowcase.Orchestrations;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.DurableTask.Client;
using Microsoft.Extensions.Logging;
using Microsoft.DurableTask;

namespace DurableShowcase.Functions;

/// <summary>HTTP surface for the saga: start (idempotent), status, approve/reject, terminate, plus a purge timer.</summary>
public sealed class OrderSagaClientFunctions(ILogger<OrderSagaClientFunctions> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// POST /orders/saga. The Idempotency-Key header becomes the instance id, so a retried request returns the
    /// existing instance instead of starting a second saga. Returns 202 with the standard status URLs.
    /// </summary>
    [Function("StartOrderSaga")]
    public async Task<HttpResponseData> Start(
        [HttpTrigger(AuthorizationLevel.Function, "post", Route = "orders/saga")] HttpRequestData req,
        [DurableClient] DurableTaskClient client,
        CancellationToken cancellationToken)
    {
        OrderRequest? body;
        try
        {
            body = await JsonSerializer.DeserializeAsync<OrderRequest>(req.Body, Json, cancellationToken);
        }
        catch (JsonException)
        {
            body = null;
        }

        if (body is null)
        {
            return await Problem(req, HttpStatusCode.BadRequest, "A valid JSON body is required.", cancellationToken);
        }

        var key = req.Headers.TryGetValues("Idempotency-Key", out var values) ? values.FirstOrDefault() : null;
        if (key is not null && (key.Length is 0 or > 100 || key.Any(c => !char.IsLetterOrDigit(c) && c is not '-' and not '_')))
        {
            return await Problem(req, HttpStatusCode.BadRequest, "Idempotency-Key must be 1-100 letters, digits, '-' or '_'.", cancellationToken);
        }

        var instanceId = key ?? Guid.NewGuid().ToString("N");
        var existing = await client.GetInstanceAsync(instanceId, cancellationToken);
        if (existing is null)
        {
            var input = new OrderInput(instanceId, body.CustomerId, body.Lines ?? []);
            await client.ScheduleNewOrchestrationInstanceAsync(
                OrderSagaOrchestrator.Name,
                input,
                new StartOrchestrationOptions { InstanceId = instanceId },
                cancellationToken);
            logger.LogInformation("Started order saga {InstanceId}.", instanceId);
        }

        return await client.CreateCheckStatusResponseAsync(req, instanceId, cancellationToken);
    }

    /// <summary>GET /orders/saga/{instanceId}: runtime status, current step (custom status), and result when finished.</summary>
    [Function("GetOrderSaga")]
    public async Task<HttpResponseData> Get(
        [HttpTrigger(AuthorizationLevel.Function, "get", Route = "orders/saga/{instanceId}")] HttpRequestData req,
        string instanceId,
        [DurableClient] DurableTaskClient client,
        CancellationToken cancellationToken)
    {
        var instance = await client.GetInstanceAsync(instanceId, getInputsAndOutputs: true, cancellationToken);
        if (instance is null)
        {
            return await Problem(req, HttpStatusCode.NotFound, "Order saga not found.", cancellationToken);
        }

        var response = req.CreateResponse();
        await response.WriteAsJsonAsync(new
        {
            instanceId,
            runtimeStatus = instance.RuntimeStatus.ToString(),
            progress = instance.SerializedCustomStatus is null ? null : instance.ReadCustomStatusAs<SagaProgress>(),
            result = instance.RuntimeStatus == OrchestrationRuntimeStatus.Completed ? instance.ReadOutputAs<OrderResult>() : null,
            createdAt = instance.CreatedAt,
            lastUpdatedAt = instance.LastUpdatedAt,
        }, cancellationToken);
        return response;
    }

    /// <summary>POST /orders/saga/{instanceId}/approval with { "approved": bool, "approver": "...", "comment": "..." }.</summary>
    [Function("ApproveOrderSaga")]
    public async Task<HttpResponseData> Approve(
        [HttpTrigger(AuthorizationLevel.Function, "post", Route = "orders/saga/{instanceId}/approval")] HttpRequestData req,
        string instanceId,
        [DurableClient] DurableTaskClient client,
        CancellationToken cancellationToken)
    {
        ApprovalDecision? decision;
        try
        {
            decision = await JsonSerializer.DeserializeAsync<ApprovalDecision>(req.Body, Json, cancellationToken);
        }
        catch (JsonException)
        {
            decision = null;
        }

        if (decision is null || string.IsNullOrWhiteSpace(decision.Approver))
        {
            return await Problem(req, HttpStatusCode.BadRequest, "Body must include approved and approver.", cancellationToken);
        }

        var instance = await client.GetInstanceAsync(instanceId, getInputsAndOutputs: true, cancellationToken);
        if (instance is null)
        {
            return await Problem(req, HttpStatusCode.NotFound, "Order saga not found.", cancellationToken);
        }

        var progress = instance.SerializedCustomStatus is null ? null : instance.ReadCustomStatusAs<SagaProgress>();
        if (!instance.IsRunning || progress?.Step != "AwaitingApproval")
        {
            return await Problem(req, HttpStatusCode.Conflict, "Order saga is not awaiting approval.", cancellationToken);
        }

        await client.RaiseEventAsync(instanceId, OrderSagaOrchestrator.ApprovalEvent, decision, cancellationToken);
        return req.CreateResponse(HttpStatusCode.Accepted);
    }

    /// <summary>DELETE /orders/saga/{instanceId}: hard stop. No compensation runs; use rejection for a clean cancel.</summary>
    [Function("TerminateOrderSaga")]
    public async Task<HttpResponseData> Terminate(
        [HttpTrigger(AuthorizationLevel.Function, "delete", Route = "orders/saga/{instanceId}")] HttpRequestData req,
        string instanceId,
        [DurableClient] DurableTaskClient client,
        CancellationToken cancellationToken)
    {
        var instance = await client.GetInstanceAsync(instanceId, cancellationToken);
        if (instance is null)
        {
            return await Problem(req, HttpStatusCode.NotFound, "Order saga not found.", cancellationToken);
        }

        if (!instance.IsRunning)
        {
            return await Problem(req, HttpStatusCode.Conflict, "Order saga has already finished.", cancellationToken);
        }

        await client.TerminateInstanceAsync(instanceId, "Terminated via API.", cancellationToken);
        return req.CreateResponse(HttpStatusCode.Accepted);
    }

    /// <summary>Daily purge of finished instance history older than 7 days, so the task hub does not grow forever.</summary>
    [Function("PurgeOrderSagaHistory")]
    public async Task Purge(
        [TimerTrigger("0 0 3 * * *")] TimerInfo timer,
        [DurableClient] DurableTaskClient client,
        CancellationToken cancellationToken)
    {
        var filter = new PurgeInstancesFilter(
            CreatedFrom: DateTimeOffset.MinValue,
            CreatedTo: DateTimeOffset.UtcNow.AddDays(-7),
            Statuses: [OrchestrationRuntimeStatus.Completed, OrchestrationRuntimeStatus.Failed, OrchestrationRuntimeStatus.Terminated]);
        var result = await client.PurgeAllInstancesAsync(filter, cancellationToken);
        logger.LogInformation("Purged {Count} finished order saga instances.", result.PurgedInstanceCount);
    }

    private static async Task<HttpResponseData> Problem(HttpRequestData req, HttpStatusCode status, string title, CancellationToken cancellationToken)
    {
        var response = req.CreateResponse(status);
        await response.WriteAsJsonAsync(new { status = (int)status, title }, "application/problem+json", cancellationToken);
        return response;
    }
}
