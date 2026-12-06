using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.Cli.Protocol;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Cli;

internal sealed record CliPluginServiceInfo(string Plugin, string Scope, string Lifetime, string ServiceType);

internal sealed class CliPluginInfo
{
    public string Name { get; init; } = "";
    public string Type { get; init; } = "";
    public string Assembly { get; init; } = "";
    public bool Initialized { get; set; }
    public List<CliPluginServiceInfo> Services { get; } = [];
    public List<string> Warnings { get; } = [];
}

// 一个会话一个插件 root。root 在树反序列化之前 attach，节点的 ContainerHelper 才能在构造时找到专用 helper。
internal sealed class CliPluginHost : IDisposable
{
    private readonly List<ICliPlugin> _plugins;
    private readonly List<CliPluginInfo> _infos;
    private readonly List<string> _warnings;
    private readonly ServiceProvider? _provider;
    private readonly IWorkflowServiceRoot? _root;
    private bool _disposed;

    private CliPluginHost(
        List<ICliPlugin> plugins,
        List<CliPluginInfo> infos,
        List<string> warnings,
        ServiceProvider? provider,
        IWorkflowServiceRoot? root)
    {
        _plugins = plugins;
        _infos = infos;
        _warnings = warnings;
        _provider = provider;
        _root = root;
    }

    public IReadOnlyList<CliPluginInfo> Plugins => _infos;

    public IReadOnlyList<string> Warnings => _warnings;

    public bool RootAttached => _root is not null;

    public static CliPluginHost Create(
        IReadOnlyList<Assembly> assemblies,
        string archivePath,
        string? workspace,
        bool executionEnabled)
    {
        var warnings = new List<string>();
        var types = Discover(assemblies, warnings);
        if (types.Count == 0)
            return new CliPluginHost([], [], warnings, null, null);

        var plugins = new List<ICliPlugin>();
        var infos = new List<CliPluginInfo>();
        foreach (var type in types)
        {
            ICliPlugin plugin;
            try
            {
                plugin = (ICliPlugin)Activator.CreateInstance(type)!;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Plugin type '{type.FullName}' could not be created: {ex.Message}", ex);
            }

            var name = string.IsNullOrWhiteSpace(plugin.Name) ? type.Name : plugin.Name;
            if (string.IsNullOrWhiteSpace(plugin.Name))
                warnings.Add($"Plugin type '{type.FullName}' returned an empty Name; '{type.Name}' is used in diagnostics.");

            plugins.Add(plugin);
            infos.Add(new CliPluginInfo
            {
                Name = name,
                Type = type.FullName ?? type.Name,
                Assembly = type.Assembly.GetName().Name ?? type.Assembly.FullName ?? "<unknown>",
            });
        }

        var registrations = new List<CliPluginServiceInfo>();
        var owners = new Dictionary<Type, string>();
        var locators = new List<IHelperLocator>();
        var services = new ServiceCollection();
        services.AddVeloxDev(configuration =>
        {
            foreach (var plugin in plugins)
            {
                try
                {
                    plugin.Configure(new CliServiceRegistry(
                        configuration, plugin.Name, owners, registrations, locators));
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        $"Plugin '{plugin.Name}' failed to configure: {ex.Message}", ex);
                }
            }

            if (locators.Count > 0)
                configuration.ApplicationServices.AddSingleton<IHelperLocator>(
                    new CliCompositeHelperLocator([.. locators]));
        });

        // 一个只声明了 Name、什么都没注册的插件不该顶掉宿主自己的 root（例如 demo 树的 EnsureAttached）。
        if (registrations.Count == 0 && locators.Count == 0)
        {
            var empty = new CliPluginHost(plugins, infos, warnings, null, null);
            empty.InitializeAll(archivePath, workspace, executionEnabled);
            return empty;
        }

        ServiceProvider provider;
        try
        {
            provider = services.BuildServiceProvider();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"The plugin service container could not be built: {ex.Message}", ex);
        }

        IWorkflowServiceRoot? root;
        try
        {
            provider.UseVeloxDev();
            root = WorkflowServices.Root;
        }
        catch (Exception ex)
        {
            provider.Dispose();
            throw new InvalidOperationException(
                $"The plugin service root could not be attached: {ex.Message}", ex);
        }

        foreach (var registration in registrations)
        {
            var info = infos.FirstOrDefault(item =>
                string.Equals(item.Name, registration.Plugin, StringComparison.Ordinal));
            info?.Services.Add(registration);
        }

        var host = new CliPluginHost(plugins, infos, warnings, provider, root);
        host.InitializeAll(archivePath, workspace, executionEnabled);
        return host;
    }

    internal static IReadOnlyList<Type> DiscoverPluginTypes(IReadOnlyList<Assembly> assemblies)
        => Discover(assemblies, warnings: null);

    // 启动后加载的程序集不会补进已建好的 root；只报告，不伪装成已生效。
    public IReadOnlyList<string> ReportLateAssemblies(IReadOnlyList<Assembly> assemblies)
    {
        var known = new HashSet<Type>(_plugins.Select(plugin => plugin.GetType()));
        var added = new List<string>();
        foreach (var type in Discover(assemblies, warnings: null))
        {
            if (!known.Add(type)) continue;
            var warning =
                $"Plugin '{type.FullName}' was loaded after the workflow service root was built; " +
                "restart the process to activate it.";
            if (_warnings.Contains(warning, StringComparer.Ordinal)) continue;
            _warnings.Add(warning);
            added.Add(warning);
        }

        return added;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        for (var index = _plugins.Count - 1; index >= 0; index--)
        {
            try
            {
                _plugins[index].Dispose();
            }
            catch (Exception ex)
            {
                _warnings.Add($"Plugin '{_plugins[index].Name}' failed to dispose: {ex.Message}");
            }
        }

        if (_root is not null && ReferenceEquals(WorkflowServices.Root, _root))
            WorkflowServices.Detach();

        _provider?.Dispose();
    }

    private void InitializeAll(string archivePath, string? workspace, bool executionEnabled)
    {
        for (var index = 0; index < _plugins.Count; index++)
        {
            var plugin = _plugins[index];
            var info = _infos[index];
            try
            {
                plugin.Initialize(new CliHostContext(plugin.Name, archivePath, workspace, executionEnabled));
                info.Initialized = true;
            }
            catch (Exception ex)
            {
                var warning = $"Plugin '{plugin.Name}' failed to initialize: {ex.Message}";
                info.Warnings.Add(warning);
                _warnings.Add(warning);
                CliLog.Warn("plugin.initialize-failed", warning, ("plugin", plugin.Name));
            }
        }
    }

    private static List<Type> Discover(IReadOnlyList<Assembly> assemblies, List<string>? warnings)
    {
        var result = new List<Type>();
        var seen = new HashSet<Type>();

        foreach (var assembly in assemblies.Distinct())
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                var loaded = new List<Type>();
                foreach (var type in ex.Types)
                    if (type is not null) loaded.Add(type);
                types = [.. loaded];

                var cause = ex.LoaderExceptions.FirstOrDefault(exception => exception is not null)?.Message;
                warnings?.Add(
                    $"'{AssemblyName(assembly)}': some types could not be loaded" +
                    (string.IsNullOrWhiteSpace(cause) ? "." : $": {cause}"));
            }
            catch (Exception ex)
            {
                warnings?.Add($"'{AssemblyName(assembly)}' could not be scanned: {ex.Message}");
                continue;
            }

            foreach (var type in types)
            {
                if (type is null || !type.IsClass || type.IsAbstract) continue;
                if (!typeof(ICliPlugin).IsAssignableFrom(type)) continue;
                if (type.GetConstructor(Type.EmptyTypes) is null)
                {
                    warnings?.Add($"Plugin type '{type.FullName}' has no public parameterless constructor.");
                    continue;
                }

                if (seen.Add(type)) result.Add(type);
            }
        }

        result.Sort((left, right) => string.CompareOrdinal(left.FullName, right.FullName));
        return result;
    }

    private static string AssemblyName(Assembly assembly)
        => assembly.GetName().Name ?? assembly.FullName ?? "<unknown>";
}
