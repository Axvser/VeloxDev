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
    public string Version { get; init; } = "";
    public int ProtocolVersion { get; init; }
    public CliHostCapabilities Requires { get; init; }
    public int Order { get; init; }
    public IReadOnlyList<string> DependsOn { get; init; } = [];
    public bool Initialized { get; set; }
    public List<CliPluginServiceInfo> Services { get; } = [];
    public List<string> Warnings { get; } = [];
    public List<CliDiagnostic> Diagnostics { get; } = [];
}

internal sealed class CliPluginDescriptor
{
    public required Type Type { get; init; }
    public required string Name { get; init; }
    public string Version { get; init; } = "";
    public int ProtocolVersion { get; init; }
    public CliHostCapabilities Requires { get; init; }
    public int Order { get; init; }
    public IReadOnlyList<string> DependsOn { get; init; } = [];
}

// 一个会话一个插件 provider。树反序列化后绑到它上面，节点 helper 在 graph scope 变化时重解析专用 helper。
internal sealed class CliPluginHost : IDisposable
{
    private readonly List<ICliPlugin> _plugins;
    private readonly List<CliPluginInfo> _infos;
    private readonly List<string> _warnings;
    private readonly ServiceProvider? _provider;
    private readonly ICliTaskContext? _taskContext;
    private readonly CancellationTokenSource _stopping;
    private bool _disposed;

    private CliPluginHost(
        List<ICliPlugin> plugins,
        List<CliPluginInfo> infos,
        List<string> warnings,
        ServiceProvider? provider,
        CliHostCapabilities capabilities,
        ICliTaskContext? taskContext,
        CancellationTokenSource stopping)
    {
        _plugins = plugins;
        _infos = infos;
        _warnings = warnings;
        _provider = provider;
        Capabilities = capabilities;
        _taskContext = taskContext;
        _stopping = stopping;
    }

    public IReadOnlyList<CliPluginInfo> Plugins => _infos;

    public IReadOnlyList<string> Warnings => _warnings;

    public CliHostCapabilities Capabilities { get; }

    internal IServiceProvider? Services => _provider;

    public bool RootAttached => _provider is not null;

    public static CliPluginHost Create(
        IReadOnlyList<Assembly> assemblies,
        string archivePath,
        string? workspace,
        bool executionEnabled,
        CliHostCapabilities capabilities = CliHostCapabilities.None,
        ICliTaskContext? taskContext = null)
    {
        if (executionEnabled) capabilities |= CliHostCapabilities.Execution;
        if (taskContext is not null) capabilities |= CliHostCapabilities.TaskMode;

        var warnings = new List<string>();
        var types = Discover(assemblies, warnings);
        return CreateForTypes(types, archivePath, workspace, executionEnabled, capabilities, taskContext, warnings);
    }

    internal static CliPluginHost CreateForTypes(
        IReadOnlyList<Type> types,
        string archivePath,
        string? workspace,
        bool executionEnabled,
        CliHostCapabilities capabilities,
        ICliTaskContext? taskContext,
        List<string>? warnings = null)
    {
        warnings ??= [];
        var stopping = new CancellationTokenSource();
        if (types.Count == 0)
            return new CliPluginHost([], [], warnings, null, capabilities, taskContext, stopping);

        var descriptors = BuildDescriptors(types, capabilities, warnings);
        var ordered = OrderDescriptors(descriptors);

        var plugins = new List<ICliPlugin>();
        var infos = new List<CliPluginInfo>();
        foreach (var descriptor in ordered)
        {
            ICliPlugin plugin;
            try
            {
                plugin = (ICliPlugin)Activator.CreateInstance(descriptor.Type)!;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Plugin type '{descriptor.Type.FullName}' could not be created: {ex.Message}", ex);
            }

            var name = string.IsNullOrWhiteSpace(plugin.Name) ? descriptor.Name : plugin.Name;
            if (string.IsNullOrWhiteSpace(plugin.Name))
                warnings.Add(
                    $"Plugin type '{descriptor.Type.FullName}' returned an empty Name; '{descriptor.Name}' is used in diagnostics.");
            if (!string.Equals(name, descriptor.Name, StringComparison.Ordinal))
                warnings.Add(
                    $"Plugin metadata names '{descriptor.Name}' but ICliPlugin.Name is '{name}'; dependencies use '{descriptor.Name}'.");

            plugins.Add(plugin);
            infos.Add(new CliPluginInfo
            {
                Name = name,
                Type = descriptor.Type.FullName ?? descriptor.Type.Name,
                Assembly = descriptor.Type.Assembly.GetName().Name
                    ?? descriptor.Type.Assembly.FullName ?? "<unknown>",
                Version = descriptor.Version,
                ProtocolVersion = descriptor.ProtocolVersion,
                Requires = descriptor.Requires,
                Order = descriptor.Order,
                DependsOn = descriptor.DependsOn,
            });
        }

        var registrations = new List<CliPluginServiceInfo>();
        var owners = new Dictionary<Type, string>();
        var collections = new HashSet<Type>();
        var locators = new List<IHelperLocator>();
        var services = new ServiceCollection();
        services.AddVeloxDev(configuration =>
        {
            foreach (var plugin in plugins)
            {
                try
                {
                    plugin.Configure(new CliServiceRegistry(
                        configuration, plugin.Name, owners, collections, registrations, locators));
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
            var empty = new CliPluginHost(
                plugins, infos, warnings, null, capabilities, taskContext, stopping);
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

        foreach (var registration in registrations)
        {
            var info = infos.FirstOrDefault(item =>
                string.Equals(item.Name, registration.Plugin, StringComparison.Ordinal));
            info?.Services.Add(registration);
        }

        var host = new CliPluginHost(
            plugins, infos, warnings, provider, capabilities, taskContext, stopping);
        host.InitializeAll(archivePath, workspace, executionEnabled);
        return host;
    }

    internal static IReadOnlyList<Type> DiscoverPluginTypes(IReadOnlyList<Assembly> assemblies)
        => Discover(assemblies, warnings: null);

    // 启动后加载的程序集不会补进已建好的 provider；只报告，不伪装成已生效。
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

        try { _stopping.Cancel(); } catch (ObjectDisposedException) { }

        for (var index = _plugins.Count - 1; index >= 0; index--)
        {
            try
            {
                if (_plugins[index] is IAsyncCliPlugin asyncPlugin)
                    asyncPlugin.DisposeAsync().GetAwaiter().GetResult();
                else
                    _plugins[index].Dispose();
            }
            catch (Exception ex)
            {
                _warnings.Add($"Plugin '{_plugins[index].Name}' failed to dispose: {ex.Message}");
            }
        }

        _provider?.Dispose();
        _stopping.Dispose();
    }

    internal static List<CliPluginDescriptor> BuildDescriptors(
        IReadOnlyList<Type> types,
        CliHostCapabilities capabilities,
        List<string> warnings)
    {
        var result = new List<CliPluginDescriptor>();
        foreach (var type in types)
        {
            var attribute = type.GetCustomAttribute<CliPluginAttribute>(inherit: false);
            var fallbackName = type.Name;
            var name = string.IsNullOrWhiteSpace(attribute?.Name) ? fallbackName : attribute!.Name;
            if (attribute is not null && string.IsNullOrWhiteSpace(attribute.Name))
                warnings.Add($"Plugin type '{type.FullName}' declares an empty CliPluginAttribute.Name; '{fallbackName}' is used.");

            var protocolVersion = attribute?.ProtocolVersion ?? 0;
            if (protocolVersion > CliProtocol.Version)
            {
                throw new InvalidOperationException(
                    $"Plugin '{name}' targets CLI protocol {protocolVersion}, " +
                    $"but this host implements protocol {CliProtocol.Version}.");
            }

            var requires = attribute?.Requires ?? CliHostCapabilities.None;
            var missing = requires & ~capabilities;
            if (missing != CliHostCapabilities.None)
            {
                throw new InvalidOperationException(
                    $"Plugin '{name}' requires capabilities {missing}, " +
                    $"which the host does not provide (host: {capabilities}).");
            }

            result.Add(new CliPluginDescriptor
            {
                Type = type,
                Name = name,
                Version = attribute?.Version ?? string.Empty,
                ProtocolVersion = protocolVersion,
                Requires = requires,
                Order = attribute?.Order ?? 0,
                DependsOn = attribute?.DependsOn ?? Array.Empty<string>(),
            });
        }

        var duplicate = result
            .GroupBy(descriptor => descriptor.Name, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
            throw new InvalidOperationException(
                $"Two plugins declare the name '{duplicate.Key}'; plugin names must be unique.");

        return result;
    }

    internal static List<CliPluginDescriptor> OrderDescriptors(
        IReadOnlyList<CliPluginDescriptor> descriptors)
    {
        var byName = descriptors.ToDictionary(descriptor => descriptor.Name, StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<CliPluginDescriptor>();

        foreach (var descriptor in descriptors
                     .OrderBy(item => item.Order)
                     .ThenBy(item => item.Name, StringComparer.Ordinal))
        {
            Visit(descriptor);
        }

        return ordered;

        void Visit(CliPluginDescriptor descriptor)
        {
            if (visited.Contains(descriptor.Name)) return;
            if (!visiting.Add(descriptor.Name))
                throw new InvalidOperationException(
                    $"Plugin dependency cycle at '{descriptor.Name}'.");

            foreach (var dependencyName in descriptor.DependsOn)
            {
                if (!byName.TryGetValue(dependencyName, out var dependency))
                {
                    throw new InvalidOperationException(
                        $"Plugin '{descriptor.Name}' depends on '{dependencyName}', which is not loaded.");
                }
                Visit(dependency);
            }

            visiting.Remove(descriptor.Name);
            visited.Add(descriptor.Name);
            ordered.Add(descriptor);
        }
    }

    private void InitializeAll(string archivePath, string? workspace, bool executionEnabled)
    {
        for (var index = 0; index < _plugins.Count; index++)
        {
            var plugin = _plugins[index];
            var info = _infos[index];
            var stateDirectory = ResolveStateDirectory(plugin.Name, info);
            var context = new CliHostContext(
                plugin.Name, archivePath, workspace, executionEnabled, Capabilities,
                _taskContext, stateDirectory, _provider, info.Diagnostics, _stopping.Token);
            try
            {
                if (plugin is IAsyncCliPlugin asyncPlugin)
                    asyncPlugin.InitializeAsync(context, _stopping.Token).GetAwaiter().GetResult();
                else
                    plugin.Initialize(context);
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

    private string? ResolveStateDirectory(string pluginName, CliPluginInfo info)
    {
        if (_taskContext is null) return null;
        var directory = Path.Combine(_taskContext.StateDirectory, SafeSegment(pluginName));
        try
        {
            Directory.CreateDirectory(directory);
            return directory;
        }
        catch (Exception ex)
        {
            var warning = $"Plugin '{pluginName}' state directory could not be created: {ex.Message}";
            info.Warnings.Add(warning);
            _warnings.Add(warning);
            return null;
        }
    }

    private static string SafeSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string(value.Select(character => invalid.Contains(character) ? '_' : character).ToArray()).Trim();
        return name.Length == 0 ? "plugin" : name;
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
