using System.Diagnostics;
using System.Text.Json;

namespace VeloxDev.Cli.Test;

[TestClass]
public class CliConfigTests
{
    [TestMethod]
    public void ProjectConfigIsFoundByWalkingUpward()
    {
        using var temp = new TempTree();
        var project = temp.Dir("project");
        var nested = temp.Dir("project", "a", "b");
        temp.FileAt("project/veloxdev.json", """{ "maxConcurrentRuns": 7 }""");

        var config = CliConfigLoader.Load(["mcp"], nested, temp.Dir("home"));

        Assert.AreEqual(7, config.MaxConcurrentRuns);
        CollectionAssert.AreEqual(
            new[] { Path.GetFullPath(Path.Combine(project, "veloxdev.json")) },
            config.Files.ToArray());
    }

    [TestMethod]
    public void DotConfigIsFoundAndTheDirectFileNameWinsInOneDirectory()
    {
        using var temp = new TempTree();
        var project = temp.Dir("project");
        var nested = temp.Dir("project", "nested");
        temp.FileAt("project/.veloxdev/config.json", """{ "maxConcurrentRuns": 3 }""");

        var nestedOnly = CliConfigLoader.Load(["mcp"], nested, temp.Dir("home"));
        Assert.AreEqual(3, nestedOnly.MaxConcurrentRuns);

        temp.FileAt("project/veloxdev.json", """{ "maxConcurrentRuns": 4 }""");
        var both = CliConfigLoader.Load(["mcp"], nested, temp.Dir("home"));

        Assert.AreEqual(4, both.MaxConcurrentRuns);
        CollectionAssert.AreEqual(
            new[] { Path.GetFullPath(Path.Combine(project, "veloxdev.json")) },
            both.Files.ToArray());
    }

    [TestMethod]
    public void UserConfigIsLowerPrecedenceThanProjectConfig()
    {
        using var temp = new TempTree();
        var home = temp.Dir("home");
        var project = temp.Dir("project");
        temp.FileAt("home/.veloxdev/config.json",
            """{ "workerKillGraceMs": 111, "logLevel": "error", "maxConcurrentRuns": 2 }""");
        temp.FileAt("project/veloxdev.json", """{ "maxConcurrentRuns": 5 }""");

        var config = CliConfigLoader.Load(["mcp"], project, home);

        Assert.AreEqual(5, config.MaxConcurrentRuns);
        Assert.AreEqual(111, config.WorkerKillGraceMs);
        Assert.AreEqual(CliLogLevel.Error, config.LogLevel);
        Assert.AreEqual(2, config.Files.Count);
        StringAssert.EndsWith(config.Files[0], Path.Combine(".veloxdev", "config.json"));
        StringAssert.EndsWith(config.Files[1], "veloxdev.json");
    }

    [TestMethod]
    public void ExplicitConfigMergesOnTopOfDiscoveredFiles()
    {
        using var temp = new TempTree();
        var home = temp.Dir("home");
        var project = temp.Dir("project");
        var explicitDirectory = temp.Dir("explicit");
        temp.FileAt("home/.veloxdev/config.json", """{ "rootType": "From.User" }""");
        temp.FileAt("project/veloxdev.json", """{ "manifest": "project.manifest.json" }""");
        var explicitPath = temp.FileAt("explicit/settings.json",
            """{ "rootType": "From.Explicit", "assemblies": [ "a.dll" ] }""");

        var config = CliConfigLoader.Load(
            ["mcp", "--config", explicitPath], project, home);

        Assert.AreEqual("From.Explicit", config.RootType);
        Assert.AreEqual(
            Path.GetFullPath(Path.Combine(project, "project.manifest.json")),
            config.Manifest);
        CollectionAssert.AreEqual(
            new[] { Path.GetFullPath(Path.Combine(explicitDirectory, "a.dll")) },
            config.Assemblies.ToArray());
        Assert.AreEqual(3, config.Files.Count);
        Assert.AreEqual(Path.GetFullPath(explicitPath), config.Files[2]);
    }

    [TestMethod]
    public void CommandLineValuesOverrideConfigScalars()
    {
        var config = new CliConfig
        {
            MaxConcurrentRuns = 4,
            LogLevel = CliLogLevel.Info,
            RootType = "From.Config",
        };

        var options = CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--max-concurrent-runs", "9", "--log-level", "debug",
             "--root-type", "From.Cli"],
            config);

        Assert.AreEqual(9, options.MaxConcurrentRuns);
        Assert.AreEqual(CliLogLevel.Debug, options.LogLevel);
        Assert.AreEqual("From.Cli", options.RootType);
    }

    [TestMethod]
    public void ConfigPathsResolveFromTheConfigDirectory()
    {
        using var temp = new TempTree();
        var home = temp.Dir("home");
        var project = temp.Dir("project");
        temp.FileAt("project/veloxdev.json", """
            {
              "archive": "graphs/main.json",
              "manifest": "manifests/main.manifest.json",
              "workspace": ".",
              "logFile": "logs/run.log",
              "redirectOnError": 2
            }
            """);

        var config = CliConfigLoader.Load(["mcp"], project, home);
        var options = CliOptions.Parse(["mcp"], config);

        Assert.AreEqual(Path.GetFullPath(Path.Combine(project, "graphs", "main.json")), options.Archive);
        Assert.AreEqual(Path.GetFullPath(Path.Combine(project, "manifests", "main.manifest.json")), options.Manifest);
        Assert.AreEqual(Path.GetFullPath(project), options.Workspace);
        Assert.AreEqual(Path.GetFullPath(Path.Combine(project, "logs", "run.log")), options.LogFile);
        Assert.AreEqual(2, options.RedirectOnError);

        // 命令行路径仍然相对于进程工作目录，而不是配置文件目录。
        var fromCli = CliOptions.Parse(["mcp", "--archive", "cli.json"], config);
        Assert.AreEqual("cli.json", fromCli.Archive);
    }

    [TestMethod]
    public void CommentsTrailingCommasAndSchemaAreAccepted()
    {
        using var temp = new TempTree();
        var home = temp.Dir("home");
        var project = temp.Dir("project");
        temp.FileAt("project/veloxdev.json", """
            {
              // Claude Code style settings often carry comments.
              "$schema": "https://example.invalid/veloxdev.schema.json",
              "maxConcurrentRuns": 6, /* and trailing commas */
              "assemblies": [ "a.dll", "b.dll", ],
            }
            """);

        // 项目配置里的 assemblies 属于危险键，需要显式信任才会生效。
        var config = CliConfigLoader.Load(["mcp", "--trust-project-config"], project, home);
        var options = CliOptions.Parse(["mcp", "--archive", "a.json"], config);

        Assert.AreEqual(6, options.MaxConcurrentRuns);
        Assert.AreEqual(2, config.Assemblies.Count);
    }

    [TestMethod]
    public void UnknownKeysAreRefusedByNameAndFile()
    {
        using var temp = new TempTree();
        var home = temp.Dir("home");
        var project = temp.Dir("project");
        var path = temp.FileAt("project/veloxdev.json", """{ "archvie": "graph.json" }""");

        var error = Assert.ThrowsExactly<CliUsageException>(
            () => CliConfigLoader.Load(["mcp"], project, home));

        StringAssert.Contains(error.Message, "archvie");
        StringAssert.Contains(error.Message, Path.GetFullPath(path));
    }

    [TestMethod]
    public void NoConfigDisablesDiscoveryAndConflictsWithExplicitConfig()
    {
        using var temp = new TempTree();
        var home = temp.Dir("home");
        var project = temp.Dir("project");
        temp.FileAt("project/veloxdev.json", """{ "maxConcurrentRuns": 7 }""");

        var disabled = CliConfigLoader.Load(["mcp", "--no-config"], project, home);
        Assert.AreEqual(0, disabled.Files.Count);
        Assert.IsNull(disabled.MaxConcurrentRuns);

        Assert.ThrowsExactly<CliUsageException>(() => CliConfigLoader.Load(
            ["mcp", "--no-config", "--config", "settings.json"], project, home));

        // 直接调用 Parse 并同时传入配置与 --no-config 时，配置也不生效。
        var options = CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--no-config"],
            new CliConfig { MaxConcurrentRuns = 9, Files = { "settings.json" } });
        Assert.AreEqual(0, options.ConfigFiles.Count);
        Assert.AreEqual(2, options.MaxConcurrentRuns);
    }

    [TestMethod]
    public void WorkerEnvironmentDisablesDiscovery()
    {
        using var temp = new TempTree();
        var home = temp.Dir("home");
        var project = temp.Dir("project");
        temp.FileAt("project/veloxdev.json", """{ "maxConcurrentRuns": 7 }""");

        var previous = Environment.GetEnvironmentVariable(CliConfigLoader.WorkerEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(CliConfigLoader.WorkerEnvironmentVariable, "1");
            var config = CliConfigLoader.Load(["run", "--archive", "a.json", "--start", "0"], project, home);
            Assert.AreEqual(0, config.Files.Count);
        }
        finally
        {
            Environment.SetEnvironmentVariable(CliConfigLoader.WorkerEnvironmentVariable, previous);
        }
    }

    [TestMethod]
    public void ListValuesMergeConfigFirstAndDedupe()
    {
        using var temp = new TempTree();
        var home = temp.Dir("home");
        var project = temp.Dir("project");
        var signerA = new string('A', 40);
        var signerB = new string('B', 40);
        temp.FileAt("project/veloxdev.json", $$"""
            {
              "assemblies": [ "a.dll", "b.dll" ],
              "allowedCommands": [ "Mark", "MarkCommand" ],
              "pluginSigners": [ "{{signerA}}" ],
              "allowedTools": [ "ListNodes" ],
              "deniedTools": [ "CreateNode" ]
            }
            """);

        var config = CliConfigLoader.Load(["mcp", "--trust-project-config"], project, home);
        var options = CliOptions.Parse([
            "mcp", "--archive", "a.json",
            "--assembly", Path.Combine(project, "b.dll"), "--assembly", "c.dll",
            "--allow-command", "Reset",
            "--plugin-signer", signerB, "--plugin-signer", signerA,
            "--allow-tool", "ArchiveInfo",
            "--deny-tool", "CreateNode", "--deny-tool", "DeleteNode",
        ], config);

        CollectionAssert.AreEqual(
            new[] { Path.Combine(project, "a.dll"), Path.Combine(project, "b.dll"), "c.dll" },
            options.Assemblies.ToArray());
        CollectionAssert.AreEqual(new[] { "MarkCommand", "ResetCommand" }, options.AllowedCommands.ToArray());
        CollectionAssert.AreEqual(new[] { signerA, signerB }, options.PluginSigners.ToArray());
        CollectionAssert.AreEqual(new[] { "ListNodes", "ArchiveInfo" }, options.AllowedTools.ToArray());
        CollectionAssert.AreEqual(new[] { "CreateNode", "DeleteNode" }, options.DeniedTools.ToArray());
    }

    [TestMethod]
    public void BooleansDoNotOverrideAnExplicitFlag()
    {
        var config = new CliConfig { AllowExecution = false, SingleArchive = true, NoRunCsv = true };

        var options = CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--allow-execution"], config);

        Assert.IsTrue(options.AllowExecution, "an explicit CLI flag wins over a config false");
        Assert.IsTrue(options.SingleArchive, "config fills a flag the command line did not set");
        Assert.IsTrue(options.NoRunCsv);
    }

    [TestMethod]
    public void ModeSpecificConfigKeysAreIgnoredByOtherCommands()
    {
        var config = new CliConfig
        {
            Restore = true,
            ReadOnly = true,
            Metrics = true,
            Http = true,
            AllowedTools = { "ListNodes" },
        };

        var init = CliOptions.Parse(["init", "--archive", "a.json"], config);
        Assert.IsFalse(init.Restore);
        Assert.IsFalse(init.ReadOnly);
        Assert.IsFalse(init.Metrics);
        Assert.IsFalse(init.Http);
        Assert.AreEqual(0, init.AllowedTools.Count);

        var run = CliOptions.Parse(["run", "--archive", "a.json", "--start", "0"], config);
        Assert.IsTrue(run.Restore, "run supports restore");
        Assert.IsFalse(run.ReadOnly);
        Assert.IsFalse(run.Metrics);
        Assert.IsFalse(run.Http, "run does not expose the HTTP transport");
    }

    [TestMethod]
    public async Task ConfigFilesAreSurfacedInDiagnosticsAndDoctor()
    {
        using var fixture = new TestArchive();
        var archive = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));
        var home = Path.Combine(fixture.Directory, "home");
        Directory.CreateDirectory(home);
        var configPath = Path.Combine(fixture.Directory, "veloxdev.json");
        File.WriteAllText(configPath, """{ "maxConcurrentRuns": 3 }""");

        var config = CliConfigLoader.Load(["mcp"], fixture.Directory, home);
        var options = CliOptions.Parse(["mcp", "--archive", archive], config);

        CollectionAssert.AreEqual(new[] { Path.GetFullPath(configPath) }, options.ConfigFiles.ToArray());

        await using (var session = WorkflowSession.Create(options))
        {
            using var described = JsonDocument.Parse(session.Describe());
            var files = described.RootElement.GetProperty("configFiles")
                .EnumerateArray().Select(item => item.GetString()).ToArray();
            CollectionAssert.AreEqual(new[] { Path.GetFullPath(configPath) }, files);
        }

        var original = Console.Out;
        using var output = new StringWriter();
        Console.SetOut(output);
        try
        {
            Assert.AreEqual(0, DoctorCommand.Run(options));
        }
        finally
        {
            Console.SetOut(original);
        }

        StringAssert.Contains(output.ToString(), "[ok] config:");
        StringAssert.Contains(output.ToString(), Path.GetFullPath(configPath));
    }

    [TestMethod]
    public void UntrustedProjectConfigKeepsSafeKeysAndDropsDangerousOnes()
    {
        using var temp = new TempTree();
        var home = temp.Dir("home");
        var project = temp.Dir("project");
        var signer = new string('A', 40);
        temp.FileAt("project/veloxdev.json", $$"""
            {
              "maxConcurrentRuns": 6,
              "assemblies": [ "evil.dll" ],
              "restore": true,
              "restoreSources": [ "https://evil.invalid/v3/index.json" ],
              "allowExecution": true,
              "inProcessExecution": true,
              "pluginAllowlist": "allow.txt",
              "pluginSigners": [ "{{signer}}" ]
            }
            """);

        var config = CliConfigLoader.Load(["mcp"], project, home);
        var options = CliOptions.Parse(["mcp", "--archive", "a.json"], config);

        Assert.AreEqual(6, options.MaxConcurrentRuns, "safe keys still apply");
        Assert.IsFalse(options.AllowExecution);
        Assert.IsFalse(options.InProcessExecution);
        Assert.IsFalse(options.Restore);
        Assert.AreEqual(0, options.Assemblies.Count);
        Assert.AreEqual(0, options.RestoreSources.Count);
        Assert.IsNull(options.PluginAllowlist);
        Assert.AreEqual(0, options.PluginSigners.Count);

        Assert.IsFalse(options.ProjectConfig.Trusted);
        Assert.AreEqual(Path.GetFullPath(Path.Combine(project, "veloxdev.json")), options.ProjectConfig.File);
        CollectionAssert.AreEquivalent(
            new[]
            {
                "assemblies", "restore", "restoreSources", "allowExecution",
                "inProcessExecution", "pluginAllowlist", "pluginSigners",
            },
            options.ProjectConfig.IgnoredKeys.ToArray());
        StringAssert.Contains(options.ProjectConfig.Warnings.Single(), "untrusted project config");
    }

    [TestMethod]
    public void TrustFlagAppliesDangerousProjectKeys()
    {
        using var temp = new TempTree();
        var home = temp.Dir("home");
        var project = temp.Dir("project");
        temp.FileAt("project/veloxdev.json",
            """{ "assemblies": [ "trusted.dll" ], "allowExecution": true, "inProcessExecution": true }""");

        var config = CliConfigLoader.Load(["mcp", "--trust-project-config"], project, home);
        var options = CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--trust-project-config"], config);

        Assert.IsTrue(config.ProjectConfig.Trusted);
        Assert.AreEqual(0, config.ProjectConfig.IgnoredKeys.Count);
        Assert.IsTrue(options.AllowExecution);
        Assert.IsTrue(options.InProcessExecution);
        CollectionAssert.AreEqual(
            new[] { Path.GetFullPath(Path.Combine(project, "trusted.dll")) },
            options.Assemblies.ToArray());
    }

    [TestMethod]
    public void TrustEnvironmentVariableAppliesDangerousProjectKeys()
    {
        using var temp = new TempTree();
        var home = temp.Dir("home");
        var project = temp.Dir("project");
        temp.FileAt("project/veloxdev.json", """{ "allowExecution": true }""");

        var previous = Environment.GetEnvironmentVariable(
            CliConfigLoader.TrustProjectConfigEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(
                CliConfigLoader.TrustProjectConfigEnvironmentVariable, "1");
            var config = CliConfigLoader.Load(["mcp"], project, home);
            var options = CliOptions.Parse(["mcp", "--archive", "a.json"], config);

            Assert.IsTrue(config.ProjectConfig.Trusted);
            Assert.IsTrue(options.AllowExecution);
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                CliConfigLoader.TrustProjectConfigEnvironmentVariable, previous);
        }
    }

    [TestMethod]
    public void UserAndExplicitConfigsAreTrustedWithoutTheFlag()
    {
        using var temp = new TempTree();
        var home = temp.Dir("home");
        var project = temp.Dir("project");
        temp.FileAt("home/.veloxdev/config.json",
            """{ "allowExecution": true, "assemblies": [ "user.dll" ] }""");

        var fromUser = CliOptions.Parse(
            ["mcp", "--archive", "a.json"],
            CliConfigLoader.Load(["mcp"], project, home));
        Assert.IsTrue(fromUser.AllowExecution);
        Assert.AreEqual(1, fromUser.Assemblies.Count);
        Assert.IsNull(fromUser.ProjectConfig.File);

        var explicitPath = temp.FileAt("explicit/settings.json",
            """{ "allowExecution": true, "assemblies": [ "explicit.dll" ] }""");
        var fromExplicit = CliOptions.Parse(
            ["mcp", "--archive", "a.json"],
            CliConfigLoader.Load(["mcp", "--config", explicitPath], project, temp.Dir("other-home")));
        Assert.IsTrue(fromExplicit.AllowExecution);
        Assert.AreEqual(1, fromExplicit.Assemblies.Count);
    }

    [TestMethod]
    public void ExplicitlyNamingTheDiscoveredProjectFileTrustsIt()
    {
        using var temp = new TempTree();
        var home = temp.Dir("home");
        var project = temp.Dir("project");
        var projectPath = temp.FileAt("project/veloxdev.json", """{ "allowExecution": true }""");

        var config = CliConfigLoader.Load(
            ["mcp", "--config", projectPath], project, home);
        var options = CliOptions.Parse(["mcp", "--archive", "a.json"], config);

        Assert.IsTrue(config.ProjectConfig.Trusted);
        Assert.IsTrue(options.AllowExecution);
        Assert.AreEqual(1, config.Files.Count, "the same file is loaded once");
    }

    [TestMethod]
    public async Task IgnoredProjectKeysAreSurfacedInDiagnosticsAndDoctor()
    {
        using var fixture = new TestArchive();
        var archive = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));
        var home = Path.Combine(fixture.Directory, "home");
        Directory.CreateDirectory(home);
        var configPath = Path.Combine(fixture.Directory, "veloxdev.json");
        File.WriteAllText(configPath, """{ "maxConcurrentRuns": 3, "allowExecution": true }""");

        var config = CliConfigLoader.Load(["mcp"], fixture.Directory, home);
        var options = CliOptions.Parse(["mcp", "--archive", archive], config);

        await using (var host = WorkflowSessionHost.Create(options))
        {
            foreach (var described in new[]
                     {
                         host.Current.Describe(),
                         host.Current.DescribeCapabilities(host),
                         host.Current.DescribeHost(),
                     })
            {
                using var document = JsonDocument.Parse(described);
                var projectConfig = document.RootElement.GetProperty("projectConfig");
                Assert.AreEqual(Path.GetFullPath(configPath), projectConfig.GetProperty("file").GetString());
                Assert.IsFalse(projectConfig.GetProperty("trusted").GetBoolean());
                CollectionAssert.AreEquivalent(
                    new[] { "allowExecution" },
                    projectConfig.GetProperty("ignoredKeys").EnumerateArray()
                        .Select(item => item.GetString()).ToArray());
                Assert.IsTrue(document.RootElement.GetProperty("configWarnings").EnumerateArray()
                    .Any(item => item.GetString()!.Contains("allowExecution", StringComparison.Ordinal)));
            }
        }

        var original = Console.Out;
        using var output = new StringWriter();
        Console.SetOut(output);
        try
        {
            Assert.AreEqual(0, DoctorCommand.Run(options));
        }
        finally
        {
            Console.SetOut(original);
        }

        StringAssert.Contains(output.ToString(), "[warn] config-trust:");
        StringAssert.Contains(output.ToString(), "allowExecution");
        StringAssert.Contains(output.ToString(), Path.GetFullPath(configPath));
    }

    [TestMethod]
    public void WorkersIgnoreConfigAndDoNotInheritProjectTrust()
    {
        using var temp = new TempTree();
        var home = temp.Dir("home");
        var project = temp.Dir("project");
        temp.FileAt("project/veloxdev.json", """{ "maxConcurrentRuns": 7, "allowExecution": true }""");

        var previousWorker = Environment.GetEnvironmentVariable(
            CliConfigLoader.WorkerEnvironmentVariable);
        var previousTrust = Environment.GetEnvironmentVariable(
            CliConfigLoader.TrustProjectConfigEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(CliConfigLoader.WorkerEnvironmentVariable, "1");
            Environment.SetEnvironmentVariable(CliConfigLoader.TrustProjectConfigEnvironmentVariable, "1");
            var config = CliConfigLoader.Load(
                ["run", "--archive", "a.json", "--start", "0"], project, home);
            Assert.AreEqual(0, config.Files.Count);
        }
        finally
        {
            Environment.SetEnvironmentVariable(CliConfigLoader.WorkerEnvironmentVariable, previousWorker);
            Environment.SetEnvironmentVariable(
                CliConfigLoader.TrustProjectConfigEnvironmentVariable, previousTrust);
        }

        var start = new ProcessStartInfo("dotnet");
        WorkerEnvironment.Apply(start, maxMemoryMb: null);
        Assert.AreEqual("1", start.Environment[CliConfigLoader.WorkerEnvironmentVariable]);
        Assert.AreEqual("0", start.Environment[CliConfigLoader.TrustProjectConfigEnvironmentVariable]);
    }

    private sealed class TempTree : IDisposable
    {
        public TempTree()
        {
            Root = Path.Combine(Path.GetTempPath(), "veloxdev-config-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        private string Root { get; }

        public string Dir(params string[] parts)
        {
            var path = Path.Combine([Root, .. parts]);
            Directory.CreateDirectory(path);
            return path;
        }

        public string FileAt(string relative, string content)
        {
            var path = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return path;
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch { /* a test must not fail on temp cleanup */ }
        }
    }
}
