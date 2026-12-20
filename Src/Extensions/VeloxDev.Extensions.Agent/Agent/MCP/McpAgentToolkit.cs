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
        Management(ListName, AgentActionCategory.Read, AgentToolBudgetBucket.Read),
        Management(LoadName, AgentActionCategory.Curate, AgentToolBudgetBucket.Write),
        Management(UnloadName, AgentActionCategory.Curate, AgentToolBudgetBucket.Write),
        Management(DescribeName, AgentActionCategory.Read, AgentToolBudgetBucket.Read),
        Management(AddToolName, AgentActionCategory.Curate, AgentToolBudgetBucket.Write),
        Management(SetArgumentsName, AgentActionCategory.Curate, AgentToolBudgetBucket.Write),
        Management(ListResourcesName, AgentActionCategory.Read, AgentToolBudgetBucket.Read),
        Management(ReadResourceName, AgentActionCategory.Read, AgentToolBudgetBucket.Read),
        Management(ListPromptsName, AgentActionCategory.Read, AgentToolBudgetBucket.Read),
        Management(GetPromptName, AgentActionCategory.Read, AgentToolBudgetBucket.Read),
    ];

    /// <summary>Names of the management tools, in registration order.</summary>
    public static string[] ToolNames => [.. ManagementDescriptors.Select(d => d.Name)];

    /// <summary>Names of the management tools that only read.</summary>
    public static string[] ReadToolNames => [.. ManagementDescriptors
        .Where(d => d.PermissionCategory == AgentActionCategory.Read)
        .Select(d => d.Name)];

    private static AgentToolDescriptor Management(string name, AgentActionCategory category, AgentToolBudgetBucket budget)
        => new()
        {
            Name = name,
            Source = new AgentToolSource(AgentToolSourceKind.McpManagement),
            PermissionCategory = category,
            BudgetBucket = budget,
        };

    /// <summary>Loads the host's pre-registered servers by name.</summary>
    public const string LoadName = "LoadMcpServers";

    /// <summary>Unloads one server mid-session.</summary>
    public const string UnloadName = "UnloadMcpServer";

    /// <summary>Read-only: lists server state.</summary>
    public const string ListName = "ListMcpServers";

    /// <summary>Where these tools came from, as far as a permission rule is concerned.</summary>
    internal const string ManagementSource = "mcp:management";

    /// <summary>
    /// What a management tool does: the two that read answer questions, and the rest change what the session
    /// can reach — which is the category that still asks in every mode but Bypass.
    /// </summary>
    /// <param name="toolName">The name the tool is registered under.</param>
    /// <returns>The category.</returns>
    internal static AgentActionCategory CategoryOf(string toolName)
        => ManagementDescriptors.FirstOrDefault(
               d => string.Equals(d.Name, toolName, StringComparison.OrdinalIgnoreCase))?.PermissionCategory
           ?? AgentActionCategory.Curate;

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
    /// is decided by the session's permission mode and the host's rules.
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
    /// Creates the MCP management tools: query / load / unload / describe capabilities. Adding or
    /// reconfiguring a server is always offered; whether such a call runs is decided at call time by the
    /// session's permission mode and the host's rules.
    /// <para>
    /// A granted view registers the reading tools only (<see cref="ReadToolNames"/>). It is the MCP
    /// surface handed to a spawned child, and a child runs while its parent's turn is suspended: loading
    /// installs and launches software, and unloading tears down a connection the parent may still be
    /// using. Neither is a decision a background child gets to make, so neither tool exists on its scope.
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
                PermissionCategory = AgentActionCategory.Execute,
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
    /// The prompt text describing these tools.
    /// <para>
    /// Generated rather than fixed, because a granted view sees a different surface: it is told to use the
    /// servers it has rather than named tools it does not hold. The text does not track a permission level
    /// — a refusal names the mode or rule at call time — so it stays true while the session's mode changes.
    /// </para>
    /// </summary>
    public string BuildPromptContext()
    {
        if (_scope.IsGrantedView)
            return "MCP server tools: ListMcpServers shows each server's state, tool count and how it was launched; "
                 + "DescribeMcpServer exports a connected server's tool-capability prompt (without activating the tools). "
                 + "ListMcpResources/ReadMcpResource read a connected server's published resources, and "
                 + "ListMcpPrompts/GetMcpPrompt discover and expand its prompt templates — use them instead of guessing what a server can offer. "
                 + "The servers listed are the whole of your MCP surface — loading, unloading, adding and reconfiguring "
                 + "servers are the host's decisions, and no tool to take any of them exists on this scope. "
                 + "If the user asks for one of those, tell them it is a setting on the host's side. "
                 + "Use the tools the servers offer.";

        var sb = new StringBuilder();
        sb.Append("MCP server management tools: ListMcpServers shows each server's alive/installing/connecting/error state, its tool count, and how it was launched (run mode, package, launch arguments, endpoint); ");
        sb.Append("DescribeMcpServer exports a connected server's tool-capability prompt (without activating the tools) so you can tell the user what it can do; ");
        sb.Append("ListMcpResources/ReadMcpResource read a connected server's published resources, and ListMcpPrompts/GetMcpPrompt discover and expand its prompt templates — a server's prompts say how it recommends being used, and its resources may hold documents none of its tools expose; ");
        sb.Append("LoadMcpServers loads the servers the host pre-registered (installing and connecting when needed); ");
        sb.Append("UnloadMcpServer removes a server mid-session — its tools leave the next turn's tool set, and it can be loaded again. ");
        // Mode-independent, and deliberately so. What may run is decided at call time by the session's
        // permission mode and the host's rules, and a refusal names them — so this text does not have to
        // track a setting that can move mid-session, which is what the switch it replaces was doing.
        sb.Append("Whether adding or reconfiguring one is allowed is decided by the session's permission mode and the host's rules; ");
        sb.Append("a refused call says which mode or rule refused it. Adding a server that is launched locally installs and runs software on this machine, so it asks more often than a remote one. ");
        sb.Append(" Loading a local server installs npm/pip runtimes and may take time.");
        return sb.ToString();
    }

    /// <summary>
    /// Adds a server the host did not pre-register and connects it. Whether the call runs is decided by the
    /// session's permission mode and the host's rules; a refusal names which of them blocked it. Local run
    /// modes install and launch software on the user's machine, so they are the ones a host most often
    /// restricts.
    /// </summary>
    // 静态说明配动态档位：这里**只列有哪些模式**，不承诺这一档允许哪些 —— 那是提示词的活，
    // 而提示词按档位逐轮重渲染。写死了就会在某几档上撒谎。
    [Description("Adds and connects an MCP server that the host did not pre-register, then makes its tools available for the rest of the session. Run modes: 'Http' for a remote server (give endpoint), or 'Normal' for a raw command (give the command as package; arguments are passed verbatim, nothing is installed), or 'Npx'/'Npm'/'Pip'/'Uvx'/'Dotnet'/'Exe' for a server VeloxDev should install or locate (give package), which may install software and start it on the user's machine. Reusing the name of a server that is already connected reconfigures it rather than adding a second one. To change only a local server's launch arguments, prefer SetMcpServerArguments.")]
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
                ? "Adding remote MCP servers is refused by host policy (a deny rule naming 'mcp-add:http')."
                : $"Adding a locally launched '{mode}' server is refused by host policy (a deny rule naming '{LocalKind}'): it would install and run software on this machine.");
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

        // Asking happens once, in the wrapper, which puts every non-read call to the user under Manual and
        // AutoEdit. The exception is a rule that asks about this *kind* in a mode that would otherwise let the
        // call run — Bypass plus `Ask("mcp-add:local")` — which the wrapper cannot see, because it knows the
        // tool's name and not the run mode inside the arguments.
        // Standalone, nothing else will ask; composed, the wrapper already has, unless the rule that asked
        // is about the kind — which the wrapper cannot see, because it knows the tool name and not the args.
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
                    ["message"] = "The user declined to add this server. Do not retry without asking them.",
                }.ToJson();
        }

        var tools = await _scope.AddAsync(config, ct);
        var status = _scope.Status.Servers.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (tools.Length == 0)
            throw new AgentToolException(
                AgentToolErrorCodes.Failed,
                $"'{name}' could not be connected: {status?.Error ?? "unknown error"}.",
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
            ["message"] = $"'{name}' connected — its {tools.Length} tool(s) are available now.",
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
    [Description("Changes the launch arguments of an MCP server that is already configured — a filesystem server's allowed directory, for example — and leaves everything else about it alone. Pass the whole argument list as a JSON array of strings, e.g. [\"C:/data\",\"C:/work\"]; it REPLACES the current list, it does not append. Only servers launched locally take arguments; a remote (Http) server is launched by the host and has none. Call ListMcpServers first to see the current arguments. This restarts the server: its tools keep their names, and if the new arguments cannot be reached the connection that is serving now keeps serving.")]
    private async Task<string> SetServerArguments(
        [Description("Server name, as ListMcpServers reports it.")] string name,
        [Description("The complete new argument list as a JSON array of strings, e.g. [\"C:/data\"]. Replaces the current list.")] string argumentsJson,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Error("A server name is required.");

        if (ConfigurationOf(name) is not { } current)
            return Error($"Unknown MCP server '{name}'. Known servers: {string.Join(", ", _scope.RegisteredServers.Select(s => s.Name))}.");

        if (current.RunMode == McpServerRunMode.Http)
            return Error($"'{name}' is a remote (Http) server — the host launches it, so it takes no launch arguments.");

        string[] arguments;
        try
        {
            var parsed = (VeloxJsonArray)VeloxJsonValue.Parse(argumentsJson);
            var values = new List<string>(parsed.Count);
            foreach (var element in parsed)
            {
                // Strict rather than silently dropping what it cannot read: an argument list the model got
                // wrong must not quietly become a shorter one.
                if ((element as VeloxJsonScalar)?.AsString() is not { } text)
                    return Error("Every element of 'argumentsJson' must be a string.");
                values.Add(text);
            }

            arguments = [.. values];
        }
        catch (Exception ex)
        {
            return Error($"Invalid arguments JSON: {ex.Message}");
        }

        if (!_scope.IsComposed
            && !await _scope.ConfirmationResolver(
                $"mcp-args:{name}",
                $"Restart the MCP server '{name}' with launch arguments [{string.Join(", ", arguments)}]. "
                + "Its tools keep their names, and the current connection keeps serving if the new arguments cannot be reached."))
        {
            return new VeloxJsonObject
            {
                ["status"] = "denied",
                ["message"] = "The user declined to change this server's launch arguments. Do not retry without asking them.",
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
    [Description("Exports a connected MCP server's tool capabilities as prompts (each tool's name and description) WITHOUT invoking the tools — so you can describe to the user what the server can do before deciding to load or reconfigure it. Pass the server name. For a server not yet connected, use ListMcpServers for status and the server Description.")]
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

    [Description("Lists a connected MCP server's resources — files, documents or data it publishes for reading. Returns each resource's URI, name, description and MIME type; call ReadMcpResource with a URI to read one. Pure query. An error means the server is unknown, not connected, switched off by the host, or exposes no resources.")]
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

    [Description("Reads one resource from a connected MCP server by URI and returns its text. Binary resources are reported by type and size instead of being pasted into the conversation. maxChars caps each text body; a capped body says so and reports its original length. Pure query.")]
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

    [Description("Lists a connected MCP server's prompt templates — reusable prompts the server defines, with their arguments. Call GetMcpPrompt with a name (and the arguments it asks for) to expand one. Pure query. Use this to discover what a server recommends asking it, rather than guessing from its tools.")]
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

    [Description("Expands one of a connected MCP server's prompt templates and returns the messages it produces, ready to use as the conversation's opening turns. Pass arguments as a JSON object, e.g. {\"topic\":\"routing\"}; use ListMcpPrompts to see which arguments a prompt declares. maxChars caps the total text returned. Pure query.")]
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

    /// <summary>
    /// Unloads a connected MCP server mid-session: removes its tools from the Agent's tool set
    /// (the next conversation call no longer sees them) and resets its status to NotStarted.
    /// The server can be loaded again later with <see cref="LoadServers"/>.
    /// </summary>
    [Description("Unloads a connected MCP server mid-session: removes its tools from the Agent's tool set, resets its status to NotStarted, and tears down the connection (for a locally-launched server this terminates its process). Pass the server name. The server can be loaded again later via LoadMcpServers. Useful to free resources or drop a server no longer needed.")]
    private async Task<string> UnloadServer(
        [Description("Server name to unload, e.g. \"Microsoft Learn\".")] string serverName)
    {
        var removed = await _scope.UnloadServerAsync(serverName);
        return new VeloxJsonObject
        {
            ["status"] = removed ? "ok" : "not-found",
            ["message"] = removed ? $"Unloaded '{serverName}' — its tools are removed from the Agent tool set." : $"No loaded tools found for '{serverName}'.",
        }.ToJson();
    }

    [Description("Lists the configured MCP servers: name, description, how it is launched (run mode, package, launch arguments, endpoint), current state (NotStarted/Installing/Connecting/Connected/Error), tool count, whether the host has switched it on, and error message. A server can be connected but switched off by the host — its tools are then NOT available to you even though it is alive. Also returns aggregate counts (connected/error). Pure query — call it first to see which servers are alive, still installing, connecting, or failed, and what they were launched with. Host-supplied connection options (credentials, headers, environment) are deliberately NOT included.")]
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
    /// then launch the process; remote modes connect over HTTP. This can take a while for a fresh
    /// local install — inform the user and prefer loading only the servers you actually need.
    /// </summary>
    [Description("Loads (installs if needed and connects) the host-registered MCP servers. By default loads ALL pre-registered servers; pass a JSON array of server names to load only those (e.g. [\"filesystem\"]). This REPLACES what is loaded — every server not named here is unloaded, so use it to change which servers are open, not to add one to what is already open. Local modes install npm/pip packages and launch the process; remote modes connect over HTTP. Can take a while for a fresh install. Returns the updated status. Only loads configurations the host pre-registered.")]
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
        }.ToJson();
    }
}
