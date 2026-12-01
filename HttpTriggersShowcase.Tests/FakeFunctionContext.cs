using System.Collections.Immutable;
using Microsoft.AspNetCore.Http;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;

namespace HttpTriggersShowcase.Tests;

/// <summary>Minimal FunctionContext carrying only an HttpContext, as the ASP.NET Core integration does.</summary>
internal sealed class FakeFunctionContext : FunctionContext
{
    private readonly Dictionary<object, object> _items = new();

    public FakeFunctionContext(HttpContext? httpContext)
    {
        if (httpContext is not null)
        {
            _items["HttpRequestContext"] = httpContext;
        }
    }

    public override string InvocationId => "test";
    public override string FunctionId => "test";
    public override TraceContext TraceContext => null!;
    public override BindingContext BindingContext => null!;
    public override RetryContext RetryContext => null!;
    public override IServiceProvider InstanceServices { get; set; } = new ServiceCollection().BuildServiceProvider();
    public override FunctionDefinition FunctionDefinition => null!;
    public override IDictionary<object, object> Items { get => _items; set { } }
    public override IInvocationFeatures Features => null!;
}
