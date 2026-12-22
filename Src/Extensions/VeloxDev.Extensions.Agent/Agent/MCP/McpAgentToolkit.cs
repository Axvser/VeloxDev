using Microsoft.Extensions.AI;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Serialization;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.AI.MCP;

/// <summary>
/// MCP management tools callable by the Agent: list server status, load (install and connect) the
/// host pre-registered servers. Server configuration is provided in advance by the host
/// (<see cref="McpServerConfiguration"/>); the Agent does not construct arbitrary configs — the
/// security boundary matches the workflow tools: "host registers, Agent operates".
/// <para>
/// Reach the model through <see cref="McpScope.CreateContextProvider"/>, which contributes these tools
/// — and every connected server's — already wrapped so they obey the composing host's policy. Use
/// <see cref="CreateTools(ToolPipeline)"/> directly only when assembling providers by hand; the
/// parameterless <see cref="CreateTools()"/> returns them unwrapped, with no marshalling or accounting.
/// </para>
/// </summary>
public sealed class McpAgentToolkit(McpScope scope, IReadOnlyList<McpServerConfiguration> servers)
{
    private readonly McpScope _scope = scope ?? throw new ArgumentNullException(nameof(scope));
    private readonly IReadOnlyList<McpServerConfiguration> _servers = servers ?? [];

    /// <summary>
    /// The management tools, in registration order, and the read-only subset derived from their descriptors.
    /// </summary>
    public static readonly AgentToolDescriptor[] ManagementDescriptors =
    [
        Management(ListName, AgentPermissions.Observe, AgentToolBudgetBucket.Read),
        Management(LoadName, AgentPermissions.Configure, AgentToolBudgetBucket.Write),
        Management(UnloadName, AgentPermissions.Configure, AgentToolBudgetBucket.Write),
        Management(RemoveToolName, AgentPermissions.Configure, AgentToolBudgetBucket.Write),
        Management(DescribeName, AgentPermissions.Observe, AgentToolBudgetBucket.Read),
        Management(AddToolName, AgentPermissions.Configure, AgentToolBudgetBucket.Write),
        Management(SetArgumentsName, AgentPermissions.Configure, AgentToolBudgetBucket.Write),
        Management(ListResourcesName, AgentPermissions.Observe, AgentToolBudgetBucket.Read),
        Management(ReadResourceName, AgentPermissions.Observe, AgentToolBudgetBucket.Read),
        Management(ListPromptsName, AgentPermissions.Observe, AgentToolBudgetBucket.Read),
        Management(GetPromptName, AgentPermissions.Observe, AgentToolBudgetBucket.Read),
    ];

    /// <summary>Names of the management tools, in registration order.</summary>
    public static string[] ToolNames => [.. ManagementDescriptors.Select(d => d.Name)];

    /// <summary>Names of the management tools that only read.</summary>
    public static string[] ReadToolNames => [.. ManagementDescriptors
        .Where(d => d.RequiredPermissions == AgentPermissions.Observe)
        .Select(d => d.Name)];

    private static AgentToolDescriptor Management(string name, AgentPermissions permissions, AgentToolBudgetBucket budget)
        => new()
        {
            Name = name,
            Source = new AgentToolSource(AgentToolSourceKind.McpManagement),
            RequiredPermissions = permissions,
            BudgetBucket = budget,
        };

    /// <summary>Loads the host's pre-registered servers by name.</summary>
    public const string LoadName = "LoadMcpServers";

    /// <summary>Unloads one server mid-session.</summary>
    public const string UnloadName = "UnloadMcpServer";

    /// <summary>Removes one server and its configuration from the session.</summary>
    public const string RemoveToolName = "RemoveMcpServer";

    /// <summary>Read-only: lists server state.</summary>
    public const string ListName = "ListMcpServers";

    /// <summary>Where these tools came from, as far as a permission rule is concerned.</summary>
    internal const string ManagementSource = "mcp:management";

    /// <summary>
    /// What permission a management tool requires: read tools need Observe; capability changes need Configure.
    /// </summary>
    /// <param name="toolName">The name the tool is registered under.</param>
    /// <returns>The required permission bits.</returns>
    internal static AgentPermissions RequiredPermissionsOf(string toolName)
        => ManagementDescriptors.FirstOrDefault(
               d => string.Equals(d.Name, toolName, StringComparison.OrdinalIgnoreCase))?.RequiredPermissions
           ?? AgentPermissions.Configure;

    /// <summary>
    /// The names a host writes its rules against when the answer depends on the <i>arguments</i> rather than
    /// the tool: one kind installs software on this machine, the other only sends data out.
    /// </summary>
    public const string LocalKind = "mcp-add:local";

    /// <summary>See <see cref="LocalKind"/>.</summary>
    public const string HttpKind = "mcp-add:http";

    /// <summary>Read-only: exports a server's tool-capability prompt.</summary>
    public const string DescribeName = "DescribeMcpServer";

    /// <summary>Read-only: lists a connected server's resources.</summary>
    public const string ListResourcesName = "ListMcpResources";

    /// <summary>Read-only: reads one of a connected server's resources by URI.</summary>
    public const string ReadResourceName = "ReadMcpResource";

    /// <summary>Read-only: lists a connected server's prompt templates.</summary>
    public const string ListPromptsName = "ListMcpPrompts";

    /// <summary>Read-only: expands one of a connected server's prompt templates.</summary>
    public const string GetPromptName = "GetMcpPrompt";

    /// <summary>
    /// Name of the tool that lets the model add a server of its own. Always registered; whether a call runs
    /// is decided by the session's Configure permission and the host's rules.
    /// </summary>
    public const string AddToolName = "AddMcpServer";

    /// <summary>
    /// Name of the tool that points an already-known server at new launch arguments — a filesystem server's
    /// allowed directory, say. Registered like <see cref="AddToolName"/>; the same permission check applies
    /// at call time, because it restarts the server, which for a local mode means launching software on the
    /// user's machine.
    /// </summary>
    public const string SetArgumentsName = "SetMcpServerArguments";

    /// <summary>
    /// Creates the MCP management tools: query / load / unload / remove / describe capabilities. Adding
    /// or reconfiguring a server is always offered; whether such a call runs is decided at call time by
    /// the session's Configure permission and the host's rules.
    /// <para>
    /// A granted view registers the reading tools only (<see cref="ReadToolNames"/>). It is the MCP
    /// surface handed to a spawned child, and a child runs while its parent's turn is suspended: loading
    /// installs and launches software, and unloading or removing tears down a connection the parent may
    /// still be using. None of these is a decision a background child gets to make, so those tools do not
    /// exist on its scope.
    /// </para>
    /// </summary>
    /// <summary>Builds the management registrations for the shared tool registry.</summary>
    public IReadOnlyList<AgentToolRegistration> BuildRegistrations()
    {
        var functions = new Dictionary<string, AIFunction>(StringComparer.OrdinalIgnoreCase)
        {
            [ListName] = AIFunctionFactory.Create(ListServers, ListName),
            [DescribeName] = AIFunctionFactory.Create(DescribeServer, DescribeName),
            [ListResourcesName] = AIFunctionFactory.Create(ListResources, ListResourcesName),
            [ReadResourceName] = AIFunctionFactory.Create(ReadResource, ReadResourceName),
            [ListPromptsName] = AIFunctionFactory.Create(ListPrompts, ListPromptsName),
            [GetPromptName] = AIFunctionFactory.Create(GetPrompt, GetPromptName),
        };
        if (!_scope.IsGrantedView)
        {
            functions[LoadName] = AIFunctionFactory.Create(LoadServers, LoadName);
            functions[UnloadName] = AIFunctionFactory.Create(UnloadServer, UnloadName);
            functions[RemoveToolName] = AIFunctionFactory.Create(RemoveServer, RemoveToolName);
            functions[AddToolName] = AIFunctionFactory.Create(AddServer, AddToolName);
            functions[SetArgumentsName] = AIFunctionFactory.Create(SetServerArguments, SetArgumentsName);
        }

        return [.. ManagementDescriptors
            .Where(d => functions.ContainsKey(d.Name))
            .Select(d => new AgentToolRegistration(d, functions[d.Name]))];
    }

    /// <summary>Builds registrations for the tools exported by all connected MCP servers.</summary>
    public IReadOnlyList<AgentToolRegistration> BuildServerRegistrations()
    {
        var registrations = new List<AgentToolRegistration>();
        foreach (var (server, tool) in _scope.LoadedToolsByServer)
        {
            if (tool is not AIFunction function)
                throw new AgentToolRegistrationException(
                    $"MCP tool '{tool.Name}' from server '{server}' is not an AIFunction.", tool.Name, []);

            var canonical = AgentToolNameEncoding.ForMcp(server, function.Name);
            var descriptor = new AgentToolDescriptor
            {
                Name = canonical,
                RawName = function.Name,
                Source = new AgentToolSource(AgentToolSourceKind.McpServer, server),
                RequiredPermissions = AgentPermissions.Execute,
                BudgetBucket = AgentToolBudgetBucket.Write,
            };
            registrations.Add(new AgentToolRegistration(
                descriptor, new AgentToolAliasFunction(function, canonical)));
        }
        return registrations;
    }

    /// <summary>Builds the management and connected-server registrations together.</summary>
    public IReadOnlyList<AgentToolRegistration> BuildAllRegistrations()
        => [.. BuildRegistrations(), .. BuildServerRegistrations()];

    /// <summary>Creates the management tools, unwrapped.</summary>
    public IList<AITool> CreateTools()
        => [.. BuildRegistrations().Select(registration => (AITool)registration.Function)];

    /// <summary>
    /// Creates the management tools wrapped so that every call obeys <paramref name="tools"/>.
    /// </summary>
    public IList<AITool> CreateTools(ToolPipeline tools, AgentPipeline? pipeline = null)
    {
        if (tools is null) throw new ArgumentNullException(nameof(tools));
        return [.. new AgentToolRegistry(BuildRegistrations())
            .SelectTools(WorkflowToolCategory.All, _ => true, tools, pipeline)];
    }

    /// <summary>
    /// Adds a server the host did not pre-register and connects it. The call is governed by the session's
    /// permission set and rules. Local run modes install and launch software on the user's machine.
    /// </summary>
    [Description("Adds and connects an MCP server not pre-registered by the host. Run modes: Http (endpoint), Normal (raw command as package), or Npx/Npm/Pip/Uvx/Dotnet/Exe (managed package installation). Reusing a connected server's name reconfigures it. A server that fails to connect stays registered in Error state for retry or removal.")]
    private async Task<string> AddServer(
        [Description("Server name. Reusing the name of a connected server reconfigures it rather than adding a second one.")] string name,
        [Description("Run mode: 'Http' for remote, 'Normal' for a raw command, or 'Npx','Npm','Pip','Uvx','Dotnet','Exe' for a managed local server.")] string runMode,
        [Description("Remote mode only: the endpoint URL.")] string? endpoint = null,
        [Description("Local modes only: the command for Normal, the package name for Npx/Npm/Pip/Uvx, or the path for Dotnet/Exe.")] string? package = null,
        [Description("Optional JSON array of command-line arguments, e.g. [\"C:/data\"].")] string? argumentsJson = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Error("A server name is required.");
        if (!Enum.TryParse<McpServerRunMode>(runMode, true, out var mode)
            || !Enum.IsDefined(typeof(McpServerRunMode), mode))
            return Error($"Unknown run mode '{runMode}'. Valid: {string.Join(", ", Enum.GetNames(typeof(McpServerRunMode)))}.");
        // What may be added is a question about the *arguments*: a local package installs and runs software
        // while an Http endpoint only sends data out. So the same policy is asked about a synthesised call
        // naming the kind, and the host writes a rule like `Deny("mcp-add:local")` in its own vocabulary.
        var kind = mode == McpServerRunMode.Http ? HttpKind : LocalKind;
        var kindArguments = new Dictionary<string, object?> { ["name"] = name, ["runMode"] = mode.ToString() };
        var verdict = _scope.Judge(kind, kindArguments);
        if (verdict == PermissionDecision.Deny)
        {
            return Error(mode == McpServerRunMode.Http
                ? "Adding remote MCP servers is refused by host policy (a deny rule naming 'mcp-add:http' or a missing Configure permission)."
                : $"Adding a locally launched '{mode}' server is refused by host policy (a deny rule naming '{LocalKind}' or a missing Configure permission): it would install and run software on this machine.");
        }

        if (mode == McpServerRunMode.Http && string.IsNullOrWhiteSpace(endpoint))
            return Error("An 'endpoint' URL is required for an Http server.");
        if (mode != McpServerRunMode.Http && string.IsNullOrWhiteSpace(package))
            return Error($"A 'package' is required for a {mode} server.");

        string[] arguments = [];
        if (!string.IsNullOrWhiteSpace(argumentsJson))
        {
            try
            {
                arguments = [.. ((VeloxJsonArray)VeloxJsonValue.Parse(argumentsJson!)).Select(t => (t as VeloxJsonScalar)?.AsString()).OfType<string>()];
            }
            catch (Exception ex)
            {
                return Error($"Invalid arguments JSON: {ex.Message}");
            }
        }

        var config = new McpServerConfiguration
        {
            Name = name,
            RunMode = mode,
            Description = $"Added by the Agent{(mode == McpServerRunMode.Http ? $" ({endpoint})" : $" ({package})")}.",
            Endpoint = endpoint,
            Package = package ?? string.Empty,
            Arguments = arguments,
        };

        // Asking happens once in the wrapper; the kind-specific check covers rules about the run mode,
        // which the wrapper cannot see from the tool name alone. Standalone, the tool asks itself.
        var alreadyAsked = _scope.IsComposed && _scope.Judge(AddToolName, kindArguments) == PermissionDecision.Ask;
        if (!_scope.IsComposed || (verdict == PermissionDecision.Ask && !alreadyAsked))
        {
            var description = mode == McpServerRunMode.Http
                ? $"Connect the Agent to the remote MCP server '{name}' at {endpoint}. Its tools become available for the rest of this session."
                : $"Install (if needed) and launch the local MCP server '{name}' from package '{package}' on this machine, and give the Agent its tools for the rest of this session.";
            // Awaited without ConfigureAwait: this tool is registered through the scope, so it runs on the
            // UI thread, and everything after this point reads the UI-bound status collection.
            if (!await _scope.ConfirmationResolver($"mcp-add:{name}", description))
                return new VeloxJsonObject
                {
                    ["status"] = "denied",
                    ["message"] = "The user declined to add this server.",
                }.ToJson();
        }

        var tools = await _scope.AddAsync(config, ct);
        var status = _scope.Status.Servers.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (tools.Length == 0)
            throw new AgentToolException(
                AgentToolErrorCodes.Failed,
                $"'{name}' could not be connected: {status?.Error ?? "unknown error"}. "
                + "It remains registered in Error state; retry with LoadMcpServers or remove it with RemoveMcpServer.",
                new Dictionary<string, object?>
                {
                    ["server"] = name,
                    ["runMode"] = mode.ToString(),
                    ["toolCount"] = 0,
                    ["state"] = status?.State.ToString(),
                    ["error"] = status?.Error,
                });

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["server"] = name,
            ["runMode"] = mode.ToString(),
            ["toolCount"] = tools.Length,
            ["state"] = status?.State.ToString(),
            ["error"] = status?.Error,
            ["message"] = $"'{name}' connected — its {tools.Length} tool(s) are available on the next model request.",
        }.ToJson();
    }

    /// <summary>
    /// Points a server at new launch arguments, leaving its identity alone.
    /// </summary>
    /// <remarks>
    /// Narrower than <see cref="AddServer"/> on purpose: the model changes one directory without having to
    /// restate the run mode and package, so a slip of the pen cannot silently turn an npx server into
    /// something else. Everything else about the configuration — including the host's connection options,
    /// which the model never sees — is carried over untouched.
    /// </remarks>
    [Description("Updates the launch arguments of a locally launched MCP server and restarts that same server when the resulting list changes. Pass argumentsJson to replace the complete list, or addArgumentsJson / removeArgumentsJson to change it incrementally. Other configuration is unchanged; if the new arguments cannot be reached the current connection remains.")]
    private async Task<string> SetServerArguments(
        [Description("Server name, as ListMcpServers reports it.")] string name,
        [Description("Optional complete new argument list as a JSON array of strings, e.g. [\"C:/data\"]. Replaces the current list; do not combine with addArgumentsJson / removeArgumentsJson.")] string? argumentsJson = null,
        [Description("Optional JSON array of strings to append to the current launch arguments; duplicates are skipped.")] string? addArgumentsJson = null,
        [Description("Optional JSON array of strings to remove from the current launch arguments.")] string? removeArgumentsJson = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Error("A server name is required.");

        if (ConfigurationOf(name) is not { } current)
            return Error($"Unknown MCP server '{name}'. Known servers: {string.Join(", ", _scope.RegisteredServers.Select(s => s.Name))}.");

        if (current.RunMode == McpServerRunMode.Http)
            return Error($"'{name}' is a remote (Http) server — the host launches it, so it takes no launch arguments.");

        var hasReplace = !string.IsNullOrWhiteSpace(argumentsJson);
        var hasAdd = !string.IsNullOrWhiteSpace(addArgumentsJson);
        var hasRemove = !string.IsNullOrWhiteSpace(removeArgumentsJson);
        if (!hasReplace && !hasAdd && !hasRemove)
            return Error("Specify 'argumentsJson' to replace the list, or 'addArgumentsJson'/'removeArgumentsJson' to change it incrementally.");
        if (hasReplace && (hasAdd || hasRemove))
            return Error("Use 'argumentsJson' alone, or 'addArgumentsJson'/'removeArgumentsJson'; do not combine replace and incremental changes.");

        var previousArguments = current.Arguments ?? [];
        string[] arguments;
        try
        {
            if (hasReplace)
            {
                arguments = ParseArgumentArray(argumentsJson!, "argumentsJson");
            }
            else
            {
                var values = new List<string>(previousArguments);
                if (hasRemove)
                {
                    var remove = new HashSet<string>(
                        ParseArgumentArray(removeArgumentsJson!, "removeArgumentsJson"), StringComparer.Ordinal);
                    values.RemoveAll(remove.Contains);
                }
                if (hasAdd)
                {
                    foreach (var value in ParseArgumentArray(addArgumentsJson!, "addArgumentsJson"))
                        if (!values.Contains(value, StringComparer.Ordinal))
                            values.Add(value);
                }
                arguments = [.. values];
            }
        }
        catch (FormatException ex)
        {
            return Error(ex.Message);
        }

        if (previousArguments.SequenceEqual(arguments, StringComparer.Ordinal))
        {
            var currentStatus = _scope.Status.Servers.FirstOrDefault(
                s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["server"] = name,
                ["arguments"] = VeloxJsonValue.From(arguments),
                ["applied"] = currentStatus?.State == McpServerStatus.Connected,
                ["state"] = currentStatus?.State.ToString(),
                ["message"] = $"'{name}' already uses these launch arguments.",
            }.ToJson();
        }

        if (!_scope.TryBeginConfigurationChange())
            throw new AgentToolException(
                AgentToolErrorCodes.InvalidState, "Another MCP configuration change is in progress.");

        try
        {
            if (!_scope.IsComposed
                && !await _scope.ConfirmationResolver(
                    $"mcp-args:{name}",
                    $"Restart the MCP server '{name}' with launch arguments [{string.Join(", ", arguments)}]. "
                    + "Its tools keep their names, and the current connection keeps serving if the new arguments cannot be reached."))
            {
                return new VeloxJsonObject
                {
                    ["status"] = "denied",
                    ["message"] = "The user declined to change this server's launch arguments.",
                }.ToJson();
            }

            var reconfigured = new McpServerConfiguration
            {
                Name = current.Name,
                Description = current.Description,
                RunMode = current.RunMode,
                Package = current.Package,
                Version = current.Version,
                Arguments = arguments,
                Endpoint = current.Endpoint,
                // Carried over by reference: the host configured these, the model never sees them, and a
                // reconfigure must not quietly drop an authorization header or an environment variable.
                Options = current.Options,
            };

            var applied = await _scope.ReconfigureAsync(reconfigured, ct);
            var status = _scope.Status.Servers.FirstOrDefault(
                s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (applied == false)
                throw new AgentToolException(
                    AgentToolErrorCodes.Failed,
                    $"'{name}' could not be reached with the new arguments; the connection that was serving is still in use: {status?.Error ?? "unknown error"}.",
                    new Dictionary<string, object?>
                    {
                        ["server"] = name,
                        ["applied"] = false,
                        ["state"] = status?.State.ToString(),
                        ["error"] = status?.Error,
                    });

            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["server"] = name,
                ["arguments"] = VeloxJsonValue.From(arguments),
                // Whether the new arguments are in force NOW — false when the server is not connected.
                ["applied"] = applied == true,
                ["state"] = status?.State.ToString(),
                ["error"] = status?.Error,
                ["message"] = applied switch
                {
                    null => $"'{name}' is registered but not connected — the new arguments take effect when it is next loaded.",
                    _ => $"'{name}' restarted with the new launch arguments.",
                },
            }.ToJson();
        }
        finally
        {
            _scope.EndConfigurationChange();
        }
    }

    private static string[] ParseArgumentArray(string text, string parameterName)
    {
        try
        {
            var parsed = (VeloxJsonArray)VeloxJsonValue.Parse(text);
            var values = new List<string>(parsed.Count);
            foreach (var element in parsed)
            {
                // Strict rather than silently dropping what it cannot read: an argument list the model got
                // wrong must not quietly become a shorter one.
                if ((element as VeloxJsonScalar)?.AsString() is not { } value)
                    throw new FormatException($"Every element of '{parameterName}' must be a string.");
                values.Add(value);
            }
            return [.. values];
        }
        catch (FormatException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new FormatException($"Invalid {parameterName} JSON: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// The configuration behind a server name: what the scope has registered, else what the host handed this
    /// toolkit. Null when the name is known only from its status row, which has no configuration behind it.
    /// </summary>
    private McpServerConfiguration? ConfigurationOf(string name)
        => _scope.RegisteredServers.FirstOrDefault(
               c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
           ?? _servers.FirstOrDefault(
               c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    private static string Error(string message)
        => throw new AgentToolException(AgentToolErrorCodes.Failed, message);

    /// <summary>
    /// Exports a connected MCP server's tool capabilities as plain prompts — each tool's name and
    /// description — WITHOUT invoking the tools. Useful to describe to the user what a server can do
    /// before/after deciding to load or reconfigure it. The MCP tools are <see cref="AIFunction"/> /
    /// <see cref="AITool"/>, so each tool's <see cref="AITool.Description"/> is the standalone prompt.
    /// </summary>
    [Description("Exports a connected MCP server's tools as name/description records without invoking them.")]
    private string DescribeServer(
        [Description("Server name, e.g. \"Microsoft Learn\".")] string serverName)
    {
        // A server switched off by the host still has its tools loaded, but they are not offered to the
        // model — describing them here would advertise a capability this turn does not carry.
        if (!_scope.IsServerEnabled(serverName))
            throw new AgentToolException(
                AgentToolErrorCodes.PolicyDisabled,
                $"Server '{serverName}' is switched off by host policy; its tools are not offered. The host can switch it back on.");

        var tools = _scope.GetServerTools(serverName);
        if (tools.Count == 0)
            throw new AgentToolException(
                AgentToolErrorCodes.NotReady,
                $"Server '{serverName}' has no loaded tools (not connected).");

        var arr = new VeloxJsonArray();
        foreach (var tool in tools)
        {
            var obj = new VeloxJsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
            };
            // An MCP tool's JSON Schema (parameter structure) can be exported from AIFunction's Declaration; here the name + description are sufficient as a prompt.
            arr.Add(obj);
        }
        return new VeloxJsonObject { ["status"] = "ok", ["server"] = serverName, ["toolCount"] = arr.Count, ["tools"] = arr }.ToJson();
    }

    [Description("Lists a connected MCP server's resources (URI, name, description, MIME type).")]
    private async Task<string> ListResources(
        [Description("Server name, as ListMcpServers reports it.")] string serverName,
        CancellationToken ct = default)
    {
        if (ServerReadRefusal(serverName) is { } refusal) return refusal;

        try
        {
            var resources = await _scope.ListResourcesAsync(serverName, ct);
            var arr = new VeloxJsonArray();
            foreach (var resource in resources)
            {
                arr.Add(new VeloxJsonObject
                {
                    ["uri"] = resource.Uri,
                    ["name"] = resource.Name,
                    ["title"] = resource.Title,
                    ["description"] = resource.Description,
                    ["mimeType"] = resource.MimeType,
                });
            }

            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["server"] = serverName,
                ["resourceCount"] = arr.Count,
                ["resources"] = arr,
            }.ToJson();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return Error($"Could not list resources for '{serverName}': {ex.Message}");
        }
    }

    [Description("Reads one MCP resource by URI. Returns text or, for binary content, type and size. maxChars caps each text body.")]
    private async Task<string> ReadResource(
        [Description("Server name, as ListMcpServers reports it.")] string serverName,
        [Description("Resource URI exactly as ListMcpResources reports it, or a URI template the server documents.")] string uri,
        [Description("Maximum characters of each text body to return. 0 = no cap.")] int maxChars = 65536,
        CancellationToken ct = default)
    {
        if (ServerReadRefusal(serverName) is { } refusal) return refusal;
        if (string.IsNullOrWhiteSpace(uri)) return Error("A resource URI is required.");

        try
        {
            var result = await _scope.ReadResourceAsync(serverName, uri, ct);
            var contents = new VeloxJsonArray();
            var truncated = false;
            foreach (var content in result.Contents)
            {
                var entry = new VeloxJsonObject
                {
                    ["uri"] = content.Uri,
                    ["mimeType"] = content.MimeType,
                };

                if (content is TextResourceContents text)
                {
                    var body = text.Text ?? string.Empty;
                    if (maxChars > 0 && body.Length > maxChars)
                    {
                        entry["text"] = body.Substring(0, maxChars);
                        entry["originalLength"] = body.Length;
                        entry["truncated"] = true;
                        truncated = true;
                    }
                    else
                    {
                        entry["text"] = body;
                    }
                }
                else if (content is BlobResourceContents blob)
                {
                    // 二进制内容对模型没有可读价值，只报类型与大小；把 base64 塞进上下文只会烧 token。
                    entry["binary"] = true;
                    entry["byteLength"] = blob.DecodedData.Length;
                    entry["message"] = "Binary content is not pasted into the conversation; report its type and size to the user.";
                }
                else
                {
                    entry["kind"] = content.GetType().Name;
                }

                contents.Add(entry);
            }

            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["server"] = serverName,
                ["uri"] = uri,
                ["contentCount"] = contents.Count,
                ["truncated"] = truncated,
                ["contents"] = contents,
            }.ToJson();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return Error($"Could not read '{uri}' from '{serverName}': {ex.Message}");
        }
    }

    [Description("Lists a connected MCP server's prompt templates and their declared arguments.")]
    private async Task<string> ListPrompts(
        [Description("Server name, as ListMcpServers reports it.")] string serverName,
        CancellationToken ct = default)
    {
        if (ServerReadRefusal(serverName) is { } refusal) return refusal;

        try
        {
            var prompts = await _scope.ListPromptsAsync(serverName, ct);
            var arr = new VeloxJsonArray();
            foreach (var prompt in prompts)
            {
                var arguments = new VeloxJsonArray();
                if (prompt.ProtocolPrompt?.Arguments is { } declared)
                {
                    foreach (var argument in declared)
                    {
                        arguments.Add(new VeloxJsonObject
                        {
                            ["name"] = argument.Name,
                            ["title"] = argument.Title,
                            ["description"] = argument.Description,
                            ["required"] = argument.Required,
                        });
                    }
                }

                arr.Add(new VeloxJsonObject
                {
                    ["name"] = prompt.Name,
                    ["title"] = prompt.Title,
                    ["description"] = prompt.Description,
                    ["arguments"] = arguments,
                });
            }

            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["server"] = serverName,
                ["promptCount"] = arr.Count,
                ["prompts"] = arr,
            }.ToJson();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return Error($"Could not list prompts for '{serverName}': {ex.Message}");
        }
    }

    [Description("Expands an MCP prompt template with an optional JSON argument object. Returns the resulting messages; maxChars caps total text.")]
    private async Task<string> GetPrompt(
        [Description("Server name, as ListMcpServers reports it.")] string serverName,
        [Description("Prompt name exactly as ListMcpPrompts reports it.")] string promptName,
        [Description("Optional JSON object of arguments, e.g. {\"topic\":\"routing\"}. Omit when the prompt declares none.")] string? argumentsJson = null,
        [Description("Maximum characters of returned text across all messages. 0 = no cap.")] int maxChars = 65536,
        CancellationToken ct = default)
    {
        if (ServerReadRefusal(serverName) is { } refusal) return refusal;
        if (string.IsNullOrWhiteSpace(promptName)) return Error("A prompt name is required.");

        Dictionary<string, object?>? arguments = null;
        if (!string.IsNullOrWhiteSpace(argumentsJson))
        {
            VeloxJsonValue parsed;
            try
            {
                parsed = VeloxJsonValue.Parse(argumentsJson!);
            }
            catch (Exception ex)
            {
                return Error($"Invalid arguments JSON: {ex.Message}");
            }

            if (parsed is not VeloxJsonObject obj)
                return Error("'argumentsJson' must be a JSON object, e.g. {\"topic\":\"routing\"}.");

            arguments = new Dictionary<string, object?>(obj.Count, StringComparer.Ordinal);
            foreach (var pair in obj) arguments[pair.Key] = pair.Value.Materialize();
        }

        try
        {
            var result = await _scope.GetPromptAsync(serverName, promptName, arguments, ct);

            var messages = new VeloxJsonArray();
            var used = 0;
            var truncated = false;
            foreach (var message in result.ToChatMessages())
            {
                var text = message.Text ?? string.Empty;
                if (maxChars > 0)
                {
                    var remaining = maxChars - used;
                    if (remaining <= 0) { truncated = true; break; }
                    if (text.Length > remaining)
                    {
                        text = text.Substring(0, remaining);
                        truncated = true;
                    }
                }

                used += text.Length;
                var entry = new VeloxJsonObject
                {
                    ["role"] = message.Role.ToString(),
                    ["text"] = text,
                };
                if (text.Length == 0 && message.Contents.Count > 0)
                    entry["note"] = "Non-text content omitted.";
                messages.Add(entry);
            }

            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["server"] = serverName,
                ["prompt"] = promptName,
                ["description"] = result.Description,
                ["messageCount"] = messages.Count,
                ["truncated"] = truncated,
                ["messages"] = messages,
            }.ToJson();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return Error($"Could not expand prompt '{promptName}' from '{serverName}': {ex.Message}");
        }
    }

    // 资源/提示词读取共用的前置拒绝。被宿主关掉的服务器仍然连着，但这一轮不向模型提供任何东西，
    // 读它就等于宣传一个本轮并不存在的能力。
    private string? ServerReadRefusal(string serverName)
    {
        if (string.IsNullOrWhiteSpace(serverName))
            return Error("A server name is required.");
        if (!_scope.IsServerEnabled(serverName))
            return Error($"Server '{serverName}' is switched off by host policy; its resources and prompts are not offered. The host can switch it back on.");
        return null;
    }

    // 卸载已知服务器：移除工具、状态归零并断开连接；注册配置保留，供之后重新装载。
    [Description("Unloads a known MCP server (registered, tracked, or connected): removes its tools, resets its state to NotStarted and tears down the connection (terminating a local server process); the configuration stays registered. Use RemoveMcpServer to forget it entirely.")]
    private async Task<string> UnloadServer(
        [Description("Server name to unload, e.g. \"Microsoft Learn\".")] string serverName)
    {
        var known = await _scope.UnloadServerAsync(serverName);
        return new VeloxJsonObject
        {
            ["status"] = known ? "ok" : "not-found",
            ["server"] = serverName,
            ["message"] = known
                ? $"Unloaded '{serverName}' — its tools are removed from the Agent tool set; the configuration stays registered."
                : $"Unknown MCP server '{serverName}'.",
        }.ToJson();
    }

    // 彻底移除服务器：注销配置、移除状态行与开关、释放连接并丢弃工具。
    [Description("Removes an MCP server from the session entirely: unregisters its configuration, removes its status row, switches and tools, and tears down any connection. Useful for cleaning up a server whose connection failed or is no longer wanted; UnloadMcpServer only disconnects while keeping it registered.")]
    private async Task<string> RemoveServer(
        [Description("Server name as ListMcpServers reports it.")] string serverName)
    {
        if (string.IsNullOrWhiteSpace(serverName))
            return Error("A server name is required.");

        var removed = await _scope.RemoveServerAsync(serverName);
        return new VeloxJsonObject
        {
            ["status"] = removed ? "ok" : "not-found",
            ["server"] = serverName,
            ["message"] = removed
                ? $"Removed '{serverName}' — its configuration, status, switches and tools are gone."
                : $"Unknown MCP server '{serverName}'.",
        }.ToJson();
    }

    [Description("Lists configured MCP servers with state, enabled flag, tool counts, error, launch configuration fields and a complete launch configuration JSON object under config (name, description, runMode, package, version, arguments, endpoint). Host connection options are omitted because they may carry credentials.")]
    private string ListServers()
    {
        var status = _scope.Status;
        var arr = new VeloxJsonArray();
        foreach (var s in status.Servers)
        {
            var entry = new VeloxJsonObject
            {
                ["name"] = s.Name,
                ["runMode"] = s.RunMode.ToString(),
                ["state"] = s.State.ToString(),
                ["stateText"] = s.StateText,
                // Reported as offered-tools, not loaded-tools: a switched-off server keeps its count but
                // hands the model nothing, and saying "3 tools" here would contradict the tool set.
                ["enabled"] = s.IsEnabled,
                ["toolCount"] = s.IsEnabled ? s.ToolCount : 0,
                ["loadedToolCount"] = s.ToolCount,
                ["error"] = s.Error,
            };

            // What it was launched with, when this scope knows the configuration. Null for a server known only
            // from its status row (a test seed, or one whose configuration the host never handed over).
            //
            // Options is deliberately not projected: it carries authorization headers, an OAuth client secret
            // and environment variables — credentials the host supplied, which have no business in a prompt.
            var config = ConfigurationOf(s.Name);
            entry["description"] = config?.Description;
            entry["package"] = config?.Package;
            entry["version"] = config?.Version;
            entry["arguments"] = config is null ? null : VeloxJsonValue.From(config.Arguments);
            entry["endpoint"] = config?.Endpoint;
            entry["config"] = config is null ? null : new VeloxJsonObject
            {
                ["name"] = config.Name,
                ["description"] = config.Description,
                ["runMode"] = config.RunMode.ToString(),
                ["package"] = config.Package,
                ["version"] = config.Version,
                ["arguments"] = VeloxJsonValue.From(config.Arguments),
                ["endpoint"] = config.Endpoint,
            };

            arr.Add(entry);
        }

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["serverCount"] = status.Servers.Count,
            ["connectedCount"] = status.ConnectedCount,
            ["errorCount"] = status.ErrorCount,
            ["servers"] = arr,
        }.ToJson();
    }

    /// <summary>
    /// Loads the host-registered MCP servers: local modes install their npm/pip runtime if needed
    /// then launch the process; remote modes connect over HTTP.
    /// </summary>
    [Description("Loads the host-registered MCP servers; an optional JSON array of names limits the set. Replaces the currently loaded set: every server not named is unloaded. Returns the resulting status.")]
    private async Task<string> LoadServers(
        [Description("Optional JSON array of server names to load, e.g. [\"filesystem\"]. Empty or null loads all.")] string? namesJson = null,
        CancellationToken ct = default)
    {
        var subset = _servers;
        if (!string.IsNullOrWhiteSpace(namesJson))
        {
            try
            {
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var element in (VeloxJsonArray)VeloxJsonValue.Parse(namesJson!))
                {
                    if ((element as VeloxJsonScalar)?.AsString() is not { } name || string.IsNullOrWhiteSpace(name))
                        throw new AgentToolException(
                            AgentToolErrorCodes.InvalidArgument,
                            "Every element of 'namesJson' must be a server name string.");
                    names.Add(name);
                }
                subset = _servers.Where(s => names.Contains(s.Name)).ToArray();
            }
            catch (Exception ex) when (ex is not AgentToolException)
            {
                throw new AgentToolException(
                    AgentToolErrorCodes.InvalidArgument, $"Invalid names JSON: {ex.Message}", null, ex);
            }
        }

        if (subset.Count == 0)
            throw new AgentToolException(
                AgentToolErrorCodes.NotFound, "No matching server(s) to load.");

        var tools = await _scope.LoadAsync(subset, ct);
        var servers = new VeloxJsonArray();
        foreach (var s in _scope.Status.Servers.Where(
            s => subset.Any(c => string.Equals(c.Name, s.Name, StringComparison.OrdinalIgnoreCase))))
        {
            servers.Add(new VeloxJsonObject
            {
                ["name"] = s.Name,
                ["state"] = s.State.ToString(),
                ["stateText"] = s.StateText,
                ["toolCount"] = s.ToolCount,
                ["error"] = s.Error,
            });
        }

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["loadedToolCount"] = tools.Length,
            ["servers"] = servers,
            ["note"] = "MCP server changes are available on the next model request.",
        }.ToJson();
    }
}
