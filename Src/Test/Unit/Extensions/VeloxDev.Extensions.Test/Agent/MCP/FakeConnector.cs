using VeloxDev.AI.Safety;
using Microsoft.Extensions.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Text.Json;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.MCP;

using VeloxDev.Extensions.Test.Agent;


namespace VeloxDev.Extensions.Test.Agent.MCP;

internal sealed class FakeConnector
{
    private readonly object _sync = new();
    private readonly List<RecordingClient> _clients = [];
    private readonly List<McpServerConfiguration> _attempts = [];
    private readonly Dictionary<string, ManualResetEventSlim> _open = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ManualResetEventSlim> _entered = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The tool names a configuration answers with.</summary>
    internal Func<McpServerConfiguration, IReadOnlyList<string>> Tools { get; set; } = _ => ["read_file"];

    /// <summary>Configurations to refuse, named by their first argument.</summary>
    internal HashSet<string> Refuse { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A configuration whose connect is held open until <see cref="Release"/>, by first argument.</summary>
    internal string? Held { get; set; }

    internal IReadOnlyList<RecordingClient> Clients { get { lock (_sync) return [.. _clients]; } }

    /// <summary>The last configuration a connect was asked for, whether or not it succeeded.</summary>
    internal McpServerConfiguration? LastAttempt
    {
        get { lock (_sync) return _attempts.Count > 0 ? _attempts[^1] : null; }
    }

    internal int AttemptsFor(string argument)
    {
        lock (_sync) return _attempts.Count(c => c.Arguments.Length > 0 && c.Arguments[0] == argument);
    }

    /// <summary>Blocks until a connect for that argument is inside the connector.</summary>
    internal void WaitUntilConnecting(string argument)
    {
        ManualResetEventSlim entered;
        lock (_sync)
        {
            if (!_entered.TryGetValue(argument, out entered!)) _entered[argument] = entered = new(false);
        }

        Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)),
            $"no connect for '{argument}' was started within the budget");
    }

    internal void Release(string argument)
    {
        ManualResetEventSlim open;
        lock (_sync)
        {
            if (!_open.TryGetValue(argument, out open!)) _open[argument] = open = new(false);
        }

        open.Set();
    }

    internal async Task<McpConnection> ConnectAsync(
        McpServerConfiguration config, string mcpRoot, CancellationToken ct)
    {
        var argument = config.Arguments.Length > 0 ? config.Arguments[0] : string.Empty;
        lock (_sync) _attempts.Add(config);

        if (Held == argument)
        {
            ManualResetEventSlim entered, open;
            lock (_sync)
            {
                if (!_entered.TryGetValue(argument, out entered!)) _entered[argument] = entered = new(false);
                if (!_open.TryGetValue(argument, out open!)) _open[argument] = open = new(false);
            }

            entered.Set();
            await Task.Run(() => open.Wait(TimeSpan.FromSeconds(5)), ct);
        }

        if (Refuse.Contains(argument))
            throw new InvalidOperationException($"MCP server '{config.Name}' cannot be reached at '{argument}'.");

        var client = new RecordingClient();
        lock (_sync) _clients.Add(client);

        var tools = Tools(config)
            .Select(name => (AIFunction)AIFunctionFactory.Create(
                (string? path) => $"{argument}:{name}:{path}", name))
            .ToArray();

        return new McpConnection(client, tools);
    }
}
