using System;
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection;

internal sealed class MicrosoftWorkflowServiceRoot : IWorkflowServiceRoot
{
    private readonly IServiceProvider root;
    private readonly WorkflowServiceKindMap? kinds;

    internal MicrosoftWorkflowServiceRoot(IServiceProvider root, WorkflowServiceKindMap? kinds = null)
    {
        this.root = root ?? throw new ArgumentNullException(nameof(root));
        this.kinds = kinds;
    }

    public object? GetService(Type serviceType)
    {
        EnsureAllowed(WorkflowScopeKind.Application, serviceType);
        return root.GetService(serviceType);
    }

    public bool TryGet<T>(out T service) where T : class
    {
        var value = GetService(typeof(T));
        if (value is T typed)
        {
            service = typed;
            return true;
        }
        service = null!;
        return false;
    }

    public IWorkflowServiceScope CreateScope(WorkflowScopeKind kind)
    {
        var factory = root.GetService(typeof(IServiceScopeFactory)) as IServiceScopeFactory;
        var scope = factory?.CreateScope();
        return new MicrosoftWorkflowServiceScope(kind, scope, scope is null ? root : null, kinds, null);
    }

    private void EnsureAllowed(WorkflowScopeKind kind, Type serviceType)
    {
        if (kinds is not null && !kinds.Allows(kind, serviceType))
            throw new InvalidOperationException(
                $"Service '{serviceType.FullName}' is not registered for the {kind} scope.");
    }
}

internal sealed class MicrosoftWorkflowServiceScope : IWorkflowServiceScope
{
    private readonly IServiceScope? scope;
    private readonly IServiceProvider provider;
    private readonly WorkflowServiceKindMap? kinds;
    private readonly IWorkflowServiceProvider? parent;
    private bool disposed;

    internal MicrosoftWorkflowServiceScope(
        WorkflowScopeKind kind, IServiceScope? scope, IServiceProvider? provider,
        WorkflowServiceKindMap? kinds = null, IWorkflowServiceProvider? parent = null)
    {
        Kind = kind;
        this.scope = scope;
        this.provider = provider ?? scope!.ServiceProvider;
        this.kinds = kinds;
        this.parent = parent;
    }

    internal WorkflowScopeKind Kind { get; }

    public object? GetService(Type serviceType)
    {
        if (disposed) return null;
        EnsureAllowed(serviceType);
        if (parent is not null && kinds?.IsGraphOwned(serviceType) == true)
            return parent.GetService(serviceType);
        return provider.GetService(serviceType);
    }

    public IWorkflowServiceScope CreateScope(WorkflowScopeKind kind)
    {
        var factory = provider.GetService(typeof(IServiceScopeFactory)) as IServiceScopeFactory;
        var child = factory?.CreateScope();
        var childProvider = child is null ? provider : null;
        return new MicrosoftWorkflowServiceScope(kind, child, childProvider, kinds, this);
    }

    public bool TryGet<T>(out T service) where T : class
    {
        var value = GetService(typeof(T));
        if (value is T typed)
        {
            service = typed;
            return true;
        }
        service = null!;
        return false;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        scope?.Dispose();
    }

    private void EnsureAllowed(Type serviceType)
    {
        if (kinds is not null && !kinds.Allows(Kind, serviceType))
            throw new InvalidOperationException(
                $"Service '{serviceType.FullName}' is not registered for the {Kind} scope.");
    }
}
