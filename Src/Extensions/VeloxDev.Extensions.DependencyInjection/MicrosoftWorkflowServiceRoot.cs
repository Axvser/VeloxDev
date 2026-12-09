using System;
using System.Collections.Generic;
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

    internal IServiceProvider Provider => root;

    // ServiceProvider 与它内部的根 scope 是两个对象；IServiceProvider 注入拿到的是后者。
    // 用根 scope 作为身份，UseVeloxDev 与 HostedService 才能认出“同一个 provider”。
    internal object Identity => IdentityOf(root);

    internal static object IdentityOf(IServiceProvider provider)
        => provider.GetService(typeof(IServiceProvider)) ?? provider;

    public object? GetService(Type serviceType)
    {
        if (WorkflowServiceEnumerable.TryGetElement(serviceType, out var elementType))
        {
            if (kinds is not null && !kinds.Allows(WorkflowScopeKind.Application, elementType))
                return WorkflowServiceEnumerable.Empty(elementType);

            return root.GetService(serviceType);
        }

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

        if (WorkflowServiceEnumerable.TryGetElement(serviceType, out var elementType))
            return GetEnumerable(serviceType, elementType);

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

    private object? GetEnumerable(Type serviceType, Type elementType)
    {
        // 元素类型不可见时返回空数组，而不是把全部 scope 的实例漏出去。
        if (kinds is not null && !kinds.Allows(Kind, elementType))
            return WorkflowServiceEnumerable.Empty(elementType);

        // graph-owned 的实例继续由父 graph scope 提供，保持 run/compile 与树共享同一份。
        if (parent is not null && kinds?.IsGraphOwned(elementType) == true)
            return parent.GetService(serviceType);

        return provider.GetService(serviceType);
    }

    private void EnsureAllowed(Type serviceType)
    {
        if (kinds is not null && !kinds.Allows(Kind, serviceType))
            throw new InvalidOperationException(
                $"Service '{serviceType.FullName}' is not registered for the {Kind} scope.");
    }
}

internal static class WorkflowServiceEnumerable
{
    internal static bool TryGetElement(Type serviceType, out Type elementType)
    {
        if (serviceType.IsGenericType &&
            serviceType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
        {
            elementType = serviceType.GetGenericArguments()[0];
            return true;
        }

        elementType = null!;
        return false;
    }

    internal static object Empty(Type elementType) => Array.CreateInstance(elementType, 0);
}
