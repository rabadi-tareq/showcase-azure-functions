using System.Net;
using System.Text.Json;
using DurableShowcase.Functions;
using DurableShowcase.Models;
using DurableShowcase.Orchestrations;
using Microsoft.DurableTask.Client;
using Microsoft.DurableTask.Converters;
using Microsoft.Extensions.Logging.Abstractions;

namespace DurableShowcase.Tests;

/// <summary>Covers the paths that need a DurableTaskClient (start, 404, 409, success), using a hand-rolled fake client.</summary>
public class OrderSagaClientTests
{
    private readonly OrderSagaClientFunctions _functions = new(NullLogger<OrderSagaClientFunctions>.Instance);
    private readonly FakeFunctionContext _context = new();
    private readonly FakeDurableTaskClient _client = new();

    private static OrchestrationMetadata Instance(string id, OrchestrationRuntimeStatus status, string? customStatus = null, string? output = null)
    {
        var metadata = new OrchestrationMetadata(OrderSagaOrchestrator.Name, id)
        {
            RuntimeStatus = status,
            SerializedCustomStatus = customStatus,
            SerializedOutput = output,
            DataConverter = JsonDataConverter.Default,
        };
        return metadata;
    }

    private static string Progress(string step) => JsonDataConverter.Default.Serialize(new SagaProgress(step))!;

    // Nested property casing depends on the worker serializer, so match names case-insensitively.
    private static JsonElement Prop(JsonElement element, string name) =>
        element.EnumerateObject().Single(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static JsonDocument ReadJson(Stream body)
    {
        body.Position = 0;
        return JsonDocument.Parse(body);
    }

    [Fact]
    public async Task Get_returns_progress_for_running_instance()
    {
        _client.Instances["s1"] = Instance("s1", OrchestrationRuntimeStatus.Running, Progress("AwaitingApproval"));

        var response = await _functions.Get(new FakeHttpRequest(_context, ""), "s1", _client, CancellationToken.None);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = ReadJson(response.Body);
        Assert.Equal("Running", json.RootElement.GetProperty("runtimeStatus").GetString());
        Assert.Equal("AwaitingApproval", Prop(json.RootElement.GetProperty("progress"), "step").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("result").ValueKind);
    }

    [Fact]
    public async Task Get_returns_result_for_completed_instance()
    {
        var result = new OrderResult("s1", OrderOutcome.Completed, null, "res-1", "pay-1", ["ship-1"]);
        _client.Instances["s1"] = Instance("s1", OrchestrationRuntimeStatus.Completed, output: JsonDataConverter.Default.Serialize(result));

        var response = await _functions.Get(new FakeHttpRequest(_context, ""), "s1", _client, CancellationToken.None);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = ReadJson(response.Body);
        Assert.Equal("Completed", json.RootElement.GetProperty("runtimeStatus").GetString());
        Assert.Equal(OrderOutcome.Completed, Prop(json.RootElement.GetProperty("result"), "outcome").GetString());
        Assert.Equal("pay-1", Prop(json.RootElement.GetProperty("result"), "paymentId").GetString());
    }

    private const string OrderJson = """{"customerId":"c1","lines":[{"sku":"A","quantity":2,"unitPrice":5.5}]}""";

    [Fact]
    public async Task Start_schedules_new_instance_using_idempotency_key_as_id()
    {
        var req = new FakeHttpRequest(_context, OrderJson, ("Idempotency-Key", "order-123"));

        var response = await _functions.Start(req, _client, CancellationToken.None);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var scheduled = Assert.Single(_client.Scheduled);
        Assert.Equal(OrderSagaOrchestrator.Name, scheduled.Name);
        Assert.Equal("order-123", scheduled.InstanceId);
        var input = Assert.IsType<OrderInput>(scheduled.Input);
        Assert.Equal("order-123", input.OrderId);
        Assert.Equal("c1", input.CustomerId);
        Assert.Equal(11m, OrderInput.TotalOf(input));
    }

    [Fact]
    public async Task Start_replay_with_same_key_does_not_schedule_a_second_instance()
    {
        _client.Instances["order-123"] = Instance("order-123", OrchestrationRuntimeStatus.Running);
        var req = new FakeHttpRequest(_context, OrderJson, ("Idempotency-Key", "order-123"));

        var response = await _functions.Start(req, _client, CancellationToken.None);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Empty(_client.Scheduled);
    }

    [Fact]
    public async Task Start_without_key_generates_instance_id()
    {
        var response = await _functions.Start(new FakeHttpRequest(_context, OrderJson), _client, CancellationToken.None);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var scheduled = Assert.Single(_client.Scheduled);
        Assert.Matches("^[0-9a-f]{32}$", scheduled.InstanceId);
    }

    [Fact]
    public async Task Get_returns_404_for_unknown_instance()
    {
        var response = await _functions.Get(new FakeHttpRequest(_context, ""), "missing", _client, CancellationToken.None);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Approve_returns_404_for_unknown_instance()
    {
        var req = new FakeHttpRequest(_context, """{"approved":true,"approver":"ann"}""");

        var response = await _functions.Approve(req, "missing", _client, CancellationToken.None);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(_client.RaisedEvents);
    }

    [Fact]
    public async Task Approve_returns_409_when_saga_is_not_awaiting_approval()
    {
        _client.Instances["s1"] = Instance("s1", OrchestrationRuntimeStatus.Running, Progress("ReservingStock"));
        var req = new FakeHttpRequest(_context, """{"approved":true,"approver":"ann"}""");

        var response = await _functions.Approve(req, "s1", _client, CancellationToken.None);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(_client.RaisedEvents);
    }

    [Fact]
    public async Task Approve_returns_409_when_saga_already_finished()
    {
        _client.Instances["s1"] = Instance("s1", OrchestrationRuntimeStatus.Completed, Progress("AwaitingApproval"));
        var req = new FakeHttpRequest(_context, """{"approved":true,"approver":"ann"}""");

        var response = await _functions.Approve(req, "s1", _client, CancellationToken.None);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Approve_returns_202_and_raises_event_when_awaiting_approval()
    {
        _client.Instances["s1"] = Instance("s1", OrchestrationRuntimeStatus.Running, Progress("AwaitingApproval"));
        var req = new FakeHttpRequest(_context, """{"approved":true,"approver":"ann","comment":"ok"}""");

        var response = await _functions.Approve(req, "s1", _client, CancellationToken.None);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var raised = Assert.Single(_client.RaisedEvents);
        Assert.Equal("s1", raised.InstanceId);
        Assert.Equal(OrderSagaOrchestrator.ApprovalEvent, raised.EventName);
        var decision = Assert.IsType<ApprovalDecision>(raised.Payload);
        Assert.True(decision.Approved);
        Assert.Equal("ann", decision.Approver);
    }

    [Fact]
    public async Task Terminate_returns_404_for_unknown_instance()
    {
        var response = await _functions.Terminate(new FakeHttpRequest(_context, ""), "missing", _client, CancellationToken.None);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(_client.Terminated);
    }

    [Fact]
    public async Task Terminate_returns_409_for_finished_instance()
    {
        _client.Instances["s1"] = Instance("s1", OrchestrationRuntimeStatus.Completed);

        var response = await _functions.Terminate(new FakeHttpRequest(_context, ""), "s1", _client, CancellationToken.None);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(_client.Terminated);
    }

    [Fact]
    public async Task Terminate_returns_202_and_terminates_running_instance()
    {
        _client.Instances["s1"] = Instance("s1", OrchestrationRuntimeStatus.Running);

        var response = await _functions.Terminate(new FakeHttpRequest(_context, ""), "s1", _client, CancellationToken.None);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("s1", Assert.Single(_client.Terminated).InstanceId);
    }

    [Fact]
    public async Task Purge_targets_only_finished_instances_older_than_seven_days()
    {
        _client.PurgedCount = 3;

        await _functions.Purge(null!, _client, CancellationToken.None);

        var filter = Assert.Single(_client.PurgeFilters);
        Assert.InRange(filter.CreatedTo!.Value, DateTimeOffset.UtcNow.AddDays(-7).AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(-7).AddMinutes(1));
        Assert.Equivalent(
            new[] { OrchestrationRuntimeStatus.Completed, OrchestrationRuntimeStatus.Failed, OrchestrationRuntimeStatus.Terminated },
            filter.Statuses!);
    }
}
