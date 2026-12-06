namespace VeloxDev.Cli.Test;

[TestClass]
public class CliOptionsTests
{
    [TestMethod]
    public void ParsesTheRunCommand()
    {
        var options = CliOptions.Parse(
            ["run", "--archive", "graph.json", "--start", "3", "--seed", "{}", "--timeout-ms", "1500"]);

        Assert.AreEqual("run", options.Mode);
        Assert.AreEqual("graph.json", options.Archive);
        Assert.AreEqual(3, options.StartNode);
        Assert.AreEqual("{}", options.Seed);
        Assert.AreEqual(1500, options.TimeoutMs);
        Assert.IsFalse(options.AllowExecution);
    }

    [TestMethod]
    public void ParsesRepeatedAndSemicolonSeparatedAssemblies()
    {
        var options = CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--assembly", "one.dll", "--assemblies", "two.dll;three.dll"]);

        CollectionAssert.AreEqual(new[] { "one.dll", "two.dll", "three.dll" }, options.Assemblies);
    }

    [TestMethod]
    public void ParsesTheStrictPluginVersionFlag()
    {
        var strict = CliOptions.Parse(["mcp", "--archive", "a.json", "--strict-plugin-versions"]);
        var permissive = CliOptions.Parse(["mcp", "--archive", "a.json"]);

        Assert.IsTrue(strict.StrictPluginVersions);
        Assert.IsFalse(permissive.StrictPluginVersions);
    }

    [TestMethod]
    public void ParsesTheSingleArchiveFlag()
    {
        var single = CliOptions.Parse(["mcp", "--archive", "a.json", "--single-archive"]);
        var multi = CliOptions.Parse(["mcp", "--archive", "a.json"]);

        Assert.IsTrue(single.SingleArchive);
        Assert.IsFalse(multi.SingleArchive);
    }

    [TestMethod]
    public void ParsesTheAssemblyCopyOptOut()
    {
        var copies = CliOptions.Parse(["mcp", "--archive", "a.json"]);
        var noCopy = CliOptions.Parse(["mcp", "--archive", "a.json", "--no-assembly-copy"]);

        Assert.IsFalse(copies.NoAssemblyCopy);
        Assert.IsTrue(noCopy.NoAssemblyCopy);
    }

    [TestMethod]
    public void ParsesTheExecutionAndRecoveryOptions()
    {
        var options = CliOptions.Parse([
            "run", "--archive", "a.json", "--start", "2", "--node-result",
            "--in-process-execution", "--redirect-on-error", "1", "--checkpoint-file", "state.json",
            "--log-file", "run.log", "--max-concurrent-runs", "4", "--worker-kill-grace-ms", "50",
            "--output-tree", "post-run.json", "--workspace", "C:\\work",
        ]);

        Assert.IsTrue(options.NodeResult);
        Assert.IsTrue(options.InProcessExecution);
        Assert.AreEqual(1, options.RedirectOnError);
        Assert.AreEqual("state.json", options.CheckpointFile);
        Assert.AreEqual("run.log", options.LogFile);
        Assert.AreEqual(4, options.MaxConcurrentRuns);
        Assert.AreEqual(50, options.WorkerKillGraceMs);
        Assert.AreEqual("post-run.json", options.OutputTree);
        Assert.AreEqual("C:\\work", options.Workspace);
    }

    [TestMethod]
    public void ParsesInitAndHttpOptions()
    {
        var init = CliOptions.Parse(["init", "--archive", "a.json", "--force"]);
        Assert.AreEqual("init", init.Mode);
        Assert.IsTrue(init.Force);

        var http = CliOptions.Parse([
            "mcp", "--archive", "a.json", "--http", "--http-port", "5199", "--http-token", "secret",
        ]);
        Assert.IsTrue(http.Http);
        Assert.AreEqual(5199, http.HttpPort);
        Assert.AreEqual("secret", http.HttpToken);
    }

    [TestMethod]
    public void HttpRequiresAToken()
    {
        var previous = Environment.GetEnvironmentVariable("VELOXDEV_MCP_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("VELOXDEV_MCP_TOKEN", null);
            Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(["mcp", "--archive", "a.json", "--http"]));
            Environment.SetEnvironmentVariable("VELOXDEV_MCP_TOKEN", "from-env");
            var fromEnvironment = CliOptions.Parse(["mcp", "--archive", "a.json", "--http"]);
            Assert.AreEqual("from-env", fromEnvironment.HttpToken);
            Assert.AreEqual(HttpTokenSource.Environment, fromEnvironment.HttpTokenSource);
        }
        finally
        {
            Environment.SetEnvironmentVariable("VELOXDEV_MCP_TOKEN", previous);
        }
    }

    [TestMethod]
    public void ParsesTheHttpHardeningOptions()
    {
        var options = CliOptions.Parse([
            "mcp", "--archive", "a.json", "--http", "--http-host", "0.0.0.0", "--http-port", "9443",
            "--http-max-body-bytes", "1024", "--http-rate-limit", "30",
            "--http-cert-pem", "server.pem", "--http-key-pem", "server.key", "--http-token", "secret",
        ]);

        Assert.AreEqual("0.0.0.0", options.HttpHost);
        Assert.AreEqual(1024, options.HttpMaxBodyBytes);
        Assert.AreEqual(30, options.HttpRateLimit);
        Assert.AreEqual("server.pem", options.HttpCertPem);
        Assert.AreEqual("server.key", options.HttpKeyPem);
        Assert.IsTrue(options.HttpUsesHttps);
        Assert.AreEqual(HttpTokenSource.Argument, options.HttpTokenSource);
    }

    [TestMethod]
    public void HttpTokenFileWinsOverTheEnvironment()
    {
        var path = Path.GetTempFileName();
        var previous = Environment.GetEnvironmentVariable("VELOXDEV_MCP_TOKEN");
        try
        {
            File.WriteAllText(path, Environment.NewLine + "  from-file  " + Environment.NewLine + "second");
            Environment.SetEnvironmentVariable("VELOXDEV_MCP_TOKEN", "from-env");

            var options = CliOptions.Parse([
                "mcp", "--archive", "a.json", "--http", "--http-token-file", path, "--http-token", "from-arg",
            ]);

            Assert.AreEqual("from-file", options.HttpToken);
            Assert.AreEqual(HttpTokenSource.File, options.HttpTokenSource);
            Assert.IsTrue(options.HttpTokenArgumentSupplied,
                "the argument is still visible in the process list even when the file wins");
        }
        finally
        {
            Environment.SetEnvironmentVariable("VELOXDEV_MCP_TOKEN", previous);
            File.Delete(path);
        }
    }

    [TestMethod]
    public void HttpNumbersAreValidated()
    {
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--http", "--http-max-body-bytes", "0", "--http-token", "t"]));
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--http", "--http-rate-limit", "-1", "--http-token", "t"]));
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--http", "--http-host", "", "--http-token", "t"]));
    }

    [TestMethod]
    public void HttpCertificateOptionsMustAgree()
    {
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--http", "--http-cert", "s.pfx", "--http-cert-pem", "s.pem", "--http-key-pem", "s.key"]));
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--http", "--http-cert-pem", "s.pem"]));
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--http", "--http-key-pem", "s.key"]));
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--http", "--http-cert-password", "pwd"]));
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--http-cert", "s.pfx"]));
    }

    [TestMethod]
    public void ParsesRestoreAndSources()
    {
        var options = CliOptions.Parse([
            "mcp", "--archive", "a.json", "--restore", "--verify-package-signatures",
            "--restore-source", "https://feed.example/v3/index.json",
        ]);

        Assert.IsTrue(options.Restore);
        Assert.IsTrue(options.VerifyPackageSignatures);
        CollectionAssert.AreEqual(new[] { "https://feed.example/v3/index.json" }, options.RestoreSources);
    }

    [TestMethod]
    public void SignatureVerificationRequiresRestore()
    {
        Assert.ThrowsExactly<CliUsageException>(() =>
            CliOptions.Parse(["mcp", "--archive", "a.json", "--verify-package-signatures"]));
    }

    [TestMethod]
    public void InitCannotRestorePackages()
    {
        Assert.ThrowsExactly<CliUsageException>(() =>
            CliOptions.Parse(["init", "--archive", "a.json", "--restore"]));
    }

    [TestMethod]
    public void ParsesTheRootType()
    {
        var options = CliOptions.Parse(["mcp", "--archive", "a.json", "--root-type", "Demo.ViewModels.TreeViewModel"]);

        Assert.AreEqual("Demo.ViewModels.TreeViewModel", options.RootType);
    }

    [TestMethod]
    public void AcceptsTheInlineValueForm()
    {
        var options = CliOptions.Parse(["mcp", "--archive=a.json", "--allow-execution"]);

        Assert.AreEqual("a.json", options.Archive);
        Assert.IsTrue(options.AllowExecution);
    }

    [TestMethod]
    public void RunRequiresAStartNode()
    {
        var error = Assert.ThrowsExactly<CliUsageException>(
            () => CliOptions.Parse(["run", "--archive", "a.json"]));

        StringAssert.Contains(error.Message, "--start");
    }

    [TestMethod]
    public void ArchiveIsAlwaysRequired()
    {
        var error = Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(["mcp"]));

        StringAssert.Contains(error.Message, "--archive");
    }

    [TestMethod]
    public void UnknownOptionsAreRefused()
    {
        var error = Assert.ThrowsExactly<CliUsageException>(
            () => CliOptions.Parse(["mcp", "--archive", "a.json", "--wat"]));

        StringAssert.Contains(error.Message, "--wat");
    }

    [TestMethod]
    public void NoArgumentsShowsHelp()
        => Assert.IsTrue(CliOptions.Parse([]).ShowHelp);

    [TestMethod]
    public void ParsesTheToolPolicyOptions()
    {
        var options = CliOptions.Parse([
            "mcp", "--archive", "a.json", "--read-only",
            "--allow-tool", "ListNodes", "--allow-tool=ArchiveInfo",
            "--deny-tool", "CreateNode",
        ]);

        Assert.IsTrue(options.ReadOnly);
        CollectionAssert.AreEqual(new[] { "ListNodes", "ArchiveInfo" }, options.AllowedTools);
        CollectionAssert.AreEqual(new[] { "CreateNode" }, options.DeniedTools);
    }

    [TestMethod]
    public void ToolPolicyIsOnlyValidForTheMcpCommand()
    {
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["run", "--archive", "a.json", "--start", "0", "--read-only"]));
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["init", "--archive", "a.json", "--deny-tool", "ListNodes"]));
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--allow-tool", " "]));
    }

    [TestMethod]
    public void ParsesTheObservabilityOptions()
    {
        var options = CliOptions.Parse([
            "mcp", "--archive", "a.json", "--log-level", "debug", "--log-format", "json",
            "--metrics", "--audit-file", "audit.jsonl",
        ]);

        Assert.AreEqual(CliLogLevel.Debug, options.LogLevel);
        Assert.IsTrue(options.LogJson);
        Assert.IsTrue(options.Metrics);
        Assert.IsTrue(options.MetricsEnabled);
        Assert.AreEqual("audit.jsonl", options.AuditFile);

        Assert.AreEqual(CliLogLevel.Warn, CliOptions.Parse(["mcp", "--archive", "a.json"]).LogLevel);
    }

    [TestMethod]
    public void ObservabilityOptionsAreValidated()
    {
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--log-level", "verbose"]));
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--log-format", "xml"]));
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["run", "--archive", "a.json", "--start", "0", "--metrics"]));
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["init", "--archive", "a.json", "--audit-file", "audit.jsonl"]));
    }

    [TestMethod]
    public void DoctorDoesNotRequireAnArchive()
    {
        var options = CliOptions.Parse(["doctor", "--json", "--workspace", "C:\\work"]);
        Assert.AreEqual("doctor", options.Mode);
        Assert.IsTrue(options.Json);
        Assert.IsNull(options.Archive);

        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(["mcp", "--archive", "a.json", "--json"]));
    }

    [TestMethod]
    public void StrictSecurityIsOptInAndImpliesVerification()
    {
        var defaults = CliOptions.Parse(["mcp", "--archive", "a.json", "--restore"]);
        Assert.IsFalse(defaults.StrictSecurity);
        Assert.IsFalse(defaults.VerifyPackageSignatures);

        var strict = CliOptions.Parse(["mcp", "--archive", "a.json", "--restore", "--strict-security"]);
        Assert.IsTrue(strict.StrictSecurity);
        Assert.IsTrue(strict.VerifyPackageSignatures, "strict security verifies restored packages");

        var noRestore = CliOptions.Parse(["mcp", "--archive", "a.json", "--strict-security"]);
        Assert.IsTrue(noRestore.StrictSecurity);
        Assert.IsFalse(noRestore.VerifyPackageSignatures, "nothing is fetched without --restore");
    }

    [TestMethod]
    public void StrictSecurityRefusesACommandLineTokenAndPlaintextRemoteBinding()
    {
        var previous = Environment.GetEnvironmentVariable("VELOXDEV_MCP_TOKEN");
        var tokenFile = Path.GetTempFileName();
        try
        {
            Environment.SetEnvironmentVariable("VELOXDEV_MCP_TOKEN", null);
            File.WriteAllText(tokenFile, "from-file");

            Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse([
                "mcp", "--archive", "a.json", "--http", "--http-token", "secret", "--strict-security",
            ]));

            // Even when the file wins precedence, a token on argv is still exposed in the process list.
            Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse([
                "mcp", "--archive", "a.json", "--http", "--http-token-file", tokenFile,
                "--http-token", "secret", "--strict-security",
            ]));

            Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse([
                "mcp", "--archive", "a.json", "--http", "--http-token-file", tokenFile,
                "--http-host", "0.0.0.0", "--strict-security",
            ]));

            var loopback = CliOptions.Parse([
                "mcp", "--archive", "a.json", "--http", "--http-token-file", tokenFile, "--strict-security",
            ]);
            Assert.AreEqual(HttpTokenSource.File, loopback.HttpTokenSource);
        }
        finally
        {
            Environment.SetEnvironmentVariable("VELOXDEV_MCP_TOKEN", previous);
            File.Delete(tokenFile);
        }
    }

    [TestMethod]
    public void ParsesThePluginTrustOptions()
    {
        var first = string.Concat(Enumerable.Repeat("AB", 20));
        var second = string.Concat(Enumerable.Repeat("CD", 20));
        var options = CliOptions.Parse([
            "mcp", "--archive", "a.json", "--plugin-allowlist", "allow.txt",
            "--plugin-signer", string.Join(" ", Enumerable.Repeat("ab", 20)),
            "--plugin-signer", string.Join(":", Enumerable.Repeat("cd", 20)),
            "--plugin-signer", first, // duplicate after normalization is ignored
        ]);

        Assert.AreEqual("allow.txt", options.PluginAllowlist);
        CollectionAssert.AreEqual(new[] { first, second }, options.PluginSigners);
    }

    [TestMethod]
    public void PluginTrustOptionsAreValidated()
    {
        Assert.ThrowsExactly<CliUsageException>(() =>
            CliOptions.Parse(["mcp", "--archive", "a.json", "--plugin-allowlist", " "]));
        Assert.ThrowsExactly<CliUsageException>(() =>
            CliOptions.Parse(["mcp", "--archive", "a.json", "--plugin-signer", "too-short"]));
        Assert.ThrowsExactly<CliUsageException>(() =>
            CliOptions.Parse(["mcp", "--archive", "a.json", "--plugin-signer", ""]));
    }

    [TestMethod]
    public void CreateWorkerCarriesThePluginTrustPolicy()
    {
        var signer = new string('A', 40);
        var options = CliOptions.CreateWorker(
            "snapshot.json", ["plugin.dll"], null, null, null, null,
            pluginAllowlist: "allow.txt", pluginSigners: [signer]);

        Assert.AreEqual("worker", options.Mode);
        Assert.AreEqual("allow.txt", options.PluginAllowlist);
        CollectionAssert.AreEqual(new[] { signer }, options.PluginSigners);
    }

    [TestMethod]
    public void ParsesTheVersionCommandWithoutAnArchive()
    {
        foreach (var args in new[] { new[] { "--version" }, ["-v"], ["version"], ["mcp", "--version"] })
        {
            var options = CliOptions.Parse(args);
            Assert.IsTrue(options.ShowVersion, string.Join(" ", args));
            Assert.IsFalse(options.ShowHelp);
        }
    }
}
