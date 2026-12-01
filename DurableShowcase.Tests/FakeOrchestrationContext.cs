using Microsoft.DurableTask;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DurableShowcase.Tests;

/// <summary>
/// In-memory orchestration context: activities are resolved through a handler delegate, so the orchestrator's
/// branching, retries-as-failures, approval wait, and compensation order can be tested without a task hub.
/// </summary>
internal sealed class FakeOrchestrationContext(Func<string, object?, object?> activityHandler) : TaskOrchestrationContext
{
    public List<string> CalledActivities { get; } = [];
    public List<object?> CustomStatuses { get; } = [];
    public TaskCompletionSource<DateTime> Timer { get; } = new();
    public TaskCompletionSource<object?> ExternalEvent { get; } = new();

    public override TaskName Name => "OrderSagaOrchestrator";
    public override string InstanceId => "test-instance";
    public override ParentOrchestrationInstance? Parent => null;
    public override DateTime CurrentUtcDateTime => new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    public override bool IsReplaying => false;
    protected override ILoggerFactory LoggerFactory => NullLoggerFactory.Instance;

    public override Task<TResult> CallActivityAsync<TResult>(TaskName name, object? input = null, TaskOptions? options = null)
    {
        CalledActivities.Add(name.Name);
        try
        {
            return Task.FromResult((TResult)activityHandler(name.Name, input)!);
        }
        catch (Exception ex)
        {
            return Task.FromException<TResult>(new TaskFailedException(name.Name, 0, ex));
        }
    }

    public override Task CreateTimer(DateTime fireAt, CancellationToken cancellationToken) => Timer.Task;

    public override async Task<T> WaitForExternalEvent<T>(string eventName, CancellationToken cancellationToken = default) =>
        (T)(await ExternalEvent.Task)!;

    public override void SetCustomStatus(object? customStatus) => CustomStatuses.Add(customStatus);

    public override T? GetInput<T>() where T : default => default;

    public override void SendEvent(string instanceId, string eventName, object payload) => throw new NotSupportedException();

    public override Task<TResult> CallSubOrchestratorAsync<TResult>(TaskName orchestratorName, object? input = null, TaskOptions? options = null) =>
        throw new NotSupportedException();

    public override void ContinueAsNew(object? newInput = null, bool preserveUnprocessedEvents = true) => throw new NotSupportedException();

    public override Guid NewGuid() => Guid.Empty;
}
