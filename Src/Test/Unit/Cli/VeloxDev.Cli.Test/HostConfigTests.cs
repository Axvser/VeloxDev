using VeloxDev.Cli;
using VeloxDev.Cli.Sandbox;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

[TestClass]
public class HostConfigTests
{
    [TestMethod]
    public void LoadsHostKeysAndResolvesPathsFromTheConfigDirectory()
    {
        using var fixture = new ConfigFixture();
        var config = HostConfig.Load(fixture.Write("""
            {
              // comments and trailing commas are accepted
              "workspace": "work",
              "sandbox": "docker",
              "dockerImage": "veloxdev-taskworker:test",
              "taskMemoryMb": 256,
              "taskCpuPercent": 50,
              "taskMaxProcesses": 32,
              "taskMaxOpenFiles": 1024,
              "maxTaskWorkers": 2,
              "taskIdleMinutes": 5,
              "taskStartTimeoutMs": 10000,
              "taskCallTimeoutMs": 20000,
              "taskMaxFailures": 2,
              "maxTasks": 100,
              "importRoots": ["imports"],
              "allowExecution": true,
              "allowedCommands": ["Mark"],
              "readOnly": false,
              "allowedTools": ["ListNodes"],
              "deniedTools": ["DeleteNode"],
              "metrics": true,
              "maxResultChars": 4096,
              "strictPluginVersions": true,
              "pluginAllowlist": "plugins.sha256",
              "pluginSigners": ["AABB"],
              "http": true,
              "httpHost": "127.0.0.1",
              "httpPort": 9123,
              "httpTokenFile": "token.txt",
              "httpMaxBodyBytes": 1024,
              "httpRateLimit": 30,
              "logLevel": "debug",
              "logFormat": "json",
            }
            """));

        Assert.AreEqual(Path.Combine(fixture.Directory, "work"), config.Workspace);
        Assert.AreEqual(Path.Combine(fixture.Directory, "imports"), config.ImportRoots.Single());
        Assert.AreEqual(Path.Combine(fixture.Directory, "token.txt"), config.HttpTokenFile);
        Assert.AreEqual(Path.Combine(fixture.Directory, "plugins.sha256"), config.PluginAllowlist);
        Assert.AreEqual("docker", config.Sandbox);
        Assert.AreEqual(256, config.TaskMemoryMb);
        Assert.AreEqual(9123, config.HttpPort);
        Assert.AreEqual(30, config.HttpRateLimit);
        Assert.AreEqual("debug", config.LogLevel);
        Assert.AreEqual("json", config.LogFormat);
        Assert.IsTrue(config.AllowExecution);
        Assert.IsFalse(config.ReadOnly);
        CollectionAssert.AreEqual(new[] { "Mark" }, config.AllowedCommands.ToArray());
        CollectionAssert.AreEqual(new[] { "ListNodes" }, config.AllowedTools.ToArray());
        CollectionAssert.AreEqual(new[] { "DeleteNode" }, config.DeniedTools.ToArray());
    }

    [TestMethod]
    public void RuntimeOptionsApplyConfigThenCommandLineOverrides()
    {
        using var fixture = new ConfigFixture();
        fixture.CreateWorkspace("work");
        var other = fixture.CreateWorkspace("other");
        var configPath = fixture.Write("""
            {
              "workspace": "work",
              "sandbox": "docker",
              "dockerImage": "image",
              "taskMemoryMb": 256,
              "maxTaskWorkers": 2,
              "importRoots": ["imports"],
              "allowExecution": true,
              "allowedCommands": ["Mark"],
              "allowedTools": ["ListNodes"],
              "deniedTools": ["DeleteNode"],
              "metrics": true,
              "http": true,
              "httpPort": 9123,
              "httpTokenFile": "token.txt",
              "logLevel": "debug",
              "logFormat": "json",
            }
            """);

        var options = TaskRuntimeOptions.Parse([
            "--config", configPath,
            "--workspace", other,
            "--http-port", "9999",
            "--task-memory-mb", "512",
            "--read-only",
        ]);

        Assert.AreEqual(Path.GetFullPath(other), options.Workspace);
        Assert.AreEqual(9999, options.HostOptions.HttpPort);
        Assert.AreEqual(512, options.Settings.Worker.Limits.MemoryMb);
        Assert.IsTrue(options.HostOptions.ReadOnly);
        Assert.IsTrue(options.HostOptions.AllowExecution);
        Assert.AreEqual("image", options.Settings.Worker.DockerImage);
        Assert.AreEqual(SandboxKind.Docker, options.Settings.Worker.Sandbox);
        Assert.AreEqual(2, options.Settings.Worker.MaxWorkers);
        Assert.AreEqual(1, options.Settings.ImportRoots.Count);
        Assert.AreEqual(Path.Combine(fixture.Directory, "imports"), options.Settings.ImportRoots[0]);
        Assert.IsTrue(options.HostOptions.Http);
        Assert.AreEqual("debug", options.HostOptions.LogLevel.ToString().ToLowerInvariant());
        Assert.IsTrue(options.HostOptions.LogJson);
        CollectionAssert.Contains(options.Settings.Worker.WorkerHostArguments.ToArray(), "--allow-execution");
        CollectionAssert.Contains(options.Settings.Worker.WorkerHostArguments.ToArray(), "--read-only");
        CollectionAssert.Contains(options.Settings.Worker.WorkerHostArguments.ToArray(), "--metrics");
    }

    [TestMethod]
    public void UnknownOrMistypedKeysAreRefusedByName()
    {
        using var fixture = new ConfigFixture();
        Assert.ThrowsExactly<CliUsageException>(() =>
            HostConfig.Load(fixture.Write("""{ "archive": "graph.json" }""")));
        Assert.ThrowsExactly<CliUsageException>(() =>
            HostConfig.Load(fixture.Write("""{ "httpPort": "not-a-number" }""")));
        Assert.ThrowsExactly<CliUsageException>(() =>
            HostConfig.Load(fixture.Write("""{ "allowedTools": "ListNodes" }""")));
        Assert.ThrowsExactly<CliUsageException>(() =>
            HostConfig.Load(fixture.Write("""{ "httpToken": "inline-secret" }""")));
    }

    [TestMethod]
    public void InlineConfigFormWorksAndMissingFileIsRefused()
    {
        using var fixture = new ConfigFixture();
        fixture.CreateWorkspace("work");
        var configPath = fixture.Write("""{ "workspace": "work" }""");

        var options = TaskRuntimeOptions.Parse(["--config=" + configPath]);
        Assert.AreEqual(Path.Combine(fixture.Directory, "work"), options.Workspace);

        Assert.ThrowsExactly<CliUsageException>(() =>
            TaskRuntimeOptions.Parse(["--config", Path.Combine(fixture.Directory, "missing.json")]));
    }

    private sealed class ConfigFixture : IDisposable
    {
        public ConfigFixture()
        {
            Directory = Path.Combine(TestPaths.Temp, "veloxdev-hostconfig-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(Path.Combine(Directory, "token.txt"), "test-token\n");
        }

        public string Directory { get; }

        public string CreateWorkspace(string name)
        {
            var path = Path.Combine(Directory, name);
            System.IO.Directory.CreateDirectory(path);
            return path;
        }

        public string Write(string json)
        {
            var path = Path.Combine(Directory, "host.json");
            File.WriteAllText(path, json);
            return path;
        }

        public void Dispose()
        {
            try { System.IO.Directory.Delete(Directory, recursive: true); } catch { }
        }
    }
}
