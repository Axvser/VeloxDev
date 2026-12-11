using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

/// <summary>End-to-end checks for the single static task surface and its per-task worker routing.</summary>
[TestClass]
public class TaskRouterTests
{
    [TestMethod]
    public async Task OneSurfaceRoutesEveryTaskCall()
    {
        var workspace = Path.Combine(
            TestPaths.Temp, "veloxdev-task-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            var (cli, cliDirectory) = CliLocation();
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Command = "dotnet",
                Arguments = [cli, "mcp", "--workspace", workspace],
                Name = "veloxdev-task-router-test",
                WorkingDirectory = cliDirectory,
                StandardErrorLines = _ => { },
            });

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);

            var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
            Assert.IsTrue(tools.Any(tool => tool.Name == "WorkspaceInfo"));
            Assert.IsTrue(tools.Any(tool => tool.Name == "CreateTask"));
            Assert.IsTrue(tools.Any(tool => tool.Name == "ListTasks"));
            Assert.IsTrue(tools.Any(tool => tool.Name == "ListNodes"));

            var listNodes = tools.Single(tool => tool.Name == "ListNodes");
            StringAssert.Contains(listNodes.JsonSchema.GetRawText(), "taskId",
                "every task-scoped tool must require taskId in its schema");

            var resources = await client.ListResourcesAsync(new ListResourcesRequestParams());
            Assert.IsTrue(resources.Resources.Any(resource => resource.Uri.ToString() == "veloxdev://workspace/info"));
            Assert.IsTrue(resources.Resources.Any(resource => resource.Uri.ToString() == "veloxdev://tasks"));
            var prompts = await client.ListPromptsAsync(new ListPromptsRequestParams());
            Assert.IsTrue(prompts.Prompts.Any(prompt => prompt.Name == "workflow-task-operator"));
            var prompt = await client.GetPromptAsync(new GetPromptRequestParams { Name = "workflow-task-operator" });
            Assert.IsTrue(prompt.Messages.Count > 0);

            var created = await client.CallToolAsync(
                "CreateTask",
                new Dictionary<string, object?> { ["description"] = "router test" },
                cancellationToken: timeout.Token);
            using var createdJson = JsonDocument.Parse(Text(created));
            var taskId = createdJson.RootElement.GetProperty("task").GetProperty("id").GetString()!;
            Assert.IsTrue(taskId.Length == 36);

            var nodes = await client.CallToolAsync(
                "ListNodes",
                new Dictionary<string, object?> { ["taskId"] = taskId },
                cancellationToken: timeout.Token);
            StringAssert.Contains(Text(nodes), "[]");

            var closed = await client.CallToolAsync(
                "CloseTask",
                new Dictionary<string, object?> { ["taskId"] = taskId, ["save"] = false },
                cancellationToken: timeout.Token);
            using var closedJson = JsonDocument.Parse(Text(closed));
            Assert.AreEqual("ok", closedJson.RootElement.GetProperty("status").GetString());
        }
        finally
        {
            try { Directory.Delete(workspace, recursive: true); } catch { /* worker may still release a handle */ }
        }
    }

    private static string Text(CallToolResult result)
        => string.Join("", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static (string Cli, string Directory) CliLocation()
    {
        var testDirectory = new DirectoryInfo(AppContext.BaseDirectory);
        var configuration = testDirectory.Parent!.Name;

        var overrideRoot = Environment.GetEnvironmentVariable("VELOXDEV_TEST_ROOT");
        DirectoryInfo? root = string.IsNullOrWhiteSpace(overrideRoot)
            ? testDirectory
            : new DirectoryInfo(overrideRoot);
        if (string.IsNullOrWhiteSpace(overrideRoot))
        {
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "VeloxDev.slnx")))
                root = root.Parent;
        }

        Assert.IsNotNull(root, "could not locate VeloxDev.slnx above " + AppContext.BaseDirectory);
        var cliDirectory = CliOutputDirectory(root!.FullName, configuration);
        var cli = Path.Combine(cliDirectory, "veloxdev.dll");
        Assert.IsTrue(File.Exists(cli), $"The CLI was not built at its own output: {cli}");
        return (cli, cliDirectory);
    }

    // The CLI targets whatever TFM its csproj names; the harness must follow the output that actually exists
    // instead of a hardcoded folder, or a clean net10.0 build silently runs a stale net8.0 binary.
    internal static string CliOutputDirectory(string root, string configuration)
    {
        var bin = Path.Combine(root, "Src", "Cli", "VeloxDev.Cli", "bin", configuration);
        var preferred = Path.Combine(bin, new DirectoryInfo(AppContext.BaseDirectory).Name);
        if (File.Exists(Path.Combine(preferred, "veloxdev.dll"))) return preferred;

        var candidates = Directory.Exists(bin)
            ? Directory.GetDirectories(bin)
                .Where(directory => File.Exists(Path.Combine(directory, "veloxdev.dll")))
                .OrderByDescending(directory => TfmRank(Path.GetFileName(directory)))
                .ToArray()
            : [];
        Assert.IsTrue(candidates.Length > 0, $"The CLI was not built under {bin}");
        return candidates[0];
    }

    private static (int Major, int Minor) TfmRank(string name)
    {
        var digits = name.StartsWith("net", StringComparison.OrdinalIgnoreCase) ? name[3..] : name;
        var parts = digits.Split('.');
        var major = parts.Length > 0 && int.TryParse(parts[0], out var parsedMajor) ? parsedMajor : -1;
        var minor = parts.Length > 1 && int.TryParse(parts[1], out var parsedMinor) ? parsedMinor : -1;
        return (major, minor);
    }
}
