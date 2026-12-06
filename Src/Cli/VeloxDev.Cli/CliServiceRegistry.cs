using Microsoft.Extensions.DependencyInjection;
using VeloxDev.Cli.Protocol;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Cli;

// 一个插件一份注册面；owners 在同一次 root 构建里跨插件共享，用来拒绝重复的服务类型。
internal sealed class CliServiceRegistry(
    WorkflowServiceConfiguration configuration,
    string plugin,
    Dictionary<Type, string> owners,
    List<CliPluginServiceInfo> registrations,
    List<IHelperLocator> locators) : ICliServiceRegistry
{
    public void Add(CliServiceScope scope, Type serviceType, object instance)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        ArgumentNullException.ThrowIfNull(instance);
        if (!serviceType.IsInstanceOfType(instance))
            throw new ArgumentException(
                $"'{instance.GetType().FullName}' is not assignable to '{serviceType.FullName}'.", nameof(instance));

        // 多个节点库各报一个 locator；CLI 把它们合成一个服务，而不是让最后一个覆盖前面所有。
        if (serviceType == typeof(IHelperLocator))
        {
            locators.Add((IHelperLocator)instance);
            Record(scope, CliServiceLifetime.Singleton, serviceType);
            return;
        }

        Claim(serviceType);
        Builder(scope).Add(ServiceDescriptor.Singleton(serviceType, instance));
        Record(scope, CliServiceLifetime.Singleton, serviceType);
    }

    public void Add(CliServiceScope scope, CliServiceLifetime lifetime, Type serviceType, Func<object> factory)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        ArgumentNullException.ThrowIfNull(factory);
        if (serviceType.IsGenericTypeDefinition)
            throw new ArgumentException(
                "An open generic service type cannot be registered by a plugin; register a closed type.", nameof(serviceType));
        if (serviceType == typeof(IHelperLocator))
            throw new ArgumentException(
                "Register IHelperLocator as an instance; the CLI composes locators from every plugin.", nameof(serviceType));

        Claim(serviceType);
        var descriptor = lifetime switch
        {
            CliServiceLifetime.Singleton => ServiceDescriptor.Singleton(serviceType, _ => factory()),
            CliServiceLifetime.Scoped => ServiceDescriptor.Scoped(serviceType, _ => factory()),
            CliServiceLifetime.Transient => ServiceDescriptor.Transient(serviceType, _ => factory()),
            _ => throw new ArgumentOutOfRangeException(nameof(lifetime), lifetime, "Unknown service lifetime."),
        };
        Builder(scope).Add(descriptor);
        Record(scope, lifetime, serviceType);
    }

    private WorkflowServiceBuilder Builder(CliServiceScope scope)
        => scope switch
        {
            CliServiceScope.Application => configuration.ApplicationServices,
            CliServiceScope.Graph => configuration.GraphServices,
            CliServiceScope.Runtime => configuration.RuntimeServices,
            CliServiceScope.Compile => configuration.CompileTimeServices,
            _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unknown service scope."),
        };

    private void Claim(Type serviceType)
    {
        if (owners.TryGetValue(serviceType, out var owner))
            throw new InvalidOperationException(
                $"Service '{serviceType.FullName}' is already registered by plugin '{owner}'; " +
                $"plugin '{plugin}' cannot register it again.");

        owners[serviceType] = plugin;
    }

    private void Record(CliServiceScope scope, CliServiceLifetime lifetime, Type serviceType)
        => registrations.Add(new CliPluginServiceInfo(
            plugin,
            scope.ToString(),
            lifetime.ToString(),
            serviceType.FullName ?? serviceType.Name));
}
