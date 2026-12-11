using System.Security.Cryptography;
using System.Text.Json;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

[TestClass]
public class PluginTrustTests
{
    private static string PluginPath => Path.Combine(AppContext.BaseDirectory, "VeloxDev.Cli.Test.Copy.dll");

    [TestMethod]
    public void CommentsBlankLinesAndBothHashFormatsParse()
    {
        var path = Path.Combine(TestPaths.Temp, $"veloxdev-allow-{Guid.NewGuid():N}.txt");
        var first = new string('A', 64);
        var second = new string('B', 64);
        try
        {
            File.WriteAllLines(path,
            [
                "# hashes we trust",
                string.Empty,
                $"{first}  lib/One.dll",
                $"{first}  lib/One.Copy.dll", // duplicate hash is harmless
                "Algorithm       Hash                                                           Path",
                "---------       ----                                                           ----",
                $"SHA256          {second}       C:\\lib\\Two.dll",
            ]);

            var hashes = PluginTrustPolicy.ParseAllowlistFile(path);

            Assert.AreEqual(2, hashes.Count);
            Assert.IsTrue(hashes.Contains(first));
            Assert.IsTrue(hashes.Contains(second));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void ALineWithoutASha256IsRefused()
    {
        var path = Path.Combine(TestPaths.Temp, $"veloxdev-allow-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(path, "# ok\nnot-a-hash lib/One.dll\n");
            var error = Assert.ThrowsExactly<InvalidDataException>(() => PluginTrustPolicy.ParseAllowlistFile(path));
            StringAssert.Contains(error.Message, "line 2");
            StringAssert.Contains(error.Message, "not-a-hash");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void AMissingAllowlistIsRefused()
    {
        var missing = Path.Combine(TestPaths.Temp, $"veloxdev-allow-{Guid.NewGuid():N}.txt");
        var error = Assert.ThrowsExactly<FileNotFoundException>(
            () => PluginTrustPolicy.Create(missing, [], workspace: null));

        StringAssert.Contains(error.Message, missing);
    }

    [TestMethod]
    public void AnAllowlistOutsideTheWorkspaceIsRefused()
    {
        var root = Path.Combine(TestPaths.Temp, $"veloxdev-workspace-{Guid.NewGuid():N}");
        var outside = Path.Combine(TestPaths.Temp, $"veloxdev-outside-{Guid.NewGuid():N}.txt");
        Directory.CreateDirectory(root);
        File.WriteAllText(outside, new string('A', 64));
        try
        {
            var error = Assert.ThrowsExactly<InvalidOperationException>(
                () => PluginTrustPolicy.Create(outside, [], root));

            StringAssert.Contains(error.Message, "outside the workspace");
        }
        finally
        {
            File.Delete(outside);
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void ADisabledPolicyAcceptsEveryPath()
    {
        var policy = PluginTrustPolicy.Create(null, [], workspace: null);

        Assert.IsFalse(policy.Enabled);
        Assert.AreEqual("none", policy.Describe().Mode);
        policy.Enforce(Path.Combine(TestPaths.Temp, "does-not-matter.dll"));
    }

    [TestMethod]
    public void ANormalizedSignerThumbprintIsAccepted()
    {
        // Spaces and colons are display separators, not part of the thumbprint.
        Assert.AreEqual(
            string.Concat(Enumerable.Repeat("AB", 20)),
            PluginTrustPolicy.NormalizeThumbprint(string.Join(" ", Enumerable.Repeat("ab", 20))));
        Assert.AreEqual(
            new string('A', 40),
            PluginTrustPolicy.NormalizeThumbprint(string.Join(":", Enumerable.Repeat("aa", 20))));
        Assert.ThrowsExactly<CliUsageException>(() => PluginTrustPolicy.NormalizeThumbprint("not-a-thumbprint"));
    }

    [TestMethod]
    public void AnUnsignedManagedDllIsRefusedWhenASignerIsRequired()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Authenticode verification only runs on Windows.");

        var policy = PluginTrustPolicy.Create(null, [new string('A', 40)], workspace: null);
        Assert.IsTrue(policy.Enabled);
        Assert.AreEqual("signature", policy.Describe().Mode);

        var error = Assert.ThrowsExactly<PluginTrustException>(() => policy.Enforce(PluginPath));
        StringAssert.Contains(error.Message, "Authenticode verification failed");
        StringAssert.Contains(error.Message, PluginPath);
    }

    [TestMethod]
    public void ASignerOptionIsOnlyAcceptedOnWindows()
    {
        if (OperatingSystem.IsWindows())
            Assert.Inconclusive("This check exercises the non-Windows startup refusal.");

        var error = Assert.ThrowsExactly<InvalidOperationException>(
            () => PluginTrustPolicy.Create(null, [new string('A', 40)], workspace: null));
        StringAssert.Contains(error.Message, "--plugin-allowlist");
    }

    [TestMethod]
    public void ASignedPackageAssemblyVerifiesAndMatchesItsSigner()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Authenticode verification only runs on Windows.");

        // Microsoft.Extensions.AI ships Authenticode-signed and chains to a root the Windows host trusts.
        var path = Path.Combine(AppContext.BaseDirectory, "Microsoft.Extensions.AI.dll");
        if (!File.Exists(path))
            Assert.Inconclusive("the signed package assembly is not present in this test output.");

        var signature = AuthenticodeVerifier.Verify(path);

        Assert.IsTrue(signature.Verified, signature.Error);
        Assert.IsFalse(string.IsNullOrWhiteSpace(signature.Thumbprint));

        var policy = PluginTrustPolicy.Create(null, [signature.Thumbprint!], workspace: null);
        Assert.AreEqual("signature", policy.Describe().Mode);
        policy.Enforce(path);
    }

    [TestMethod]
    public void ASignedOsBinaryVerifiesWhenOneIsAvailable()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Authenticode verification only runs on Windows.");

        // Catalog-signed system files may report no embedded signature; try a few embedded-signed images.
        var candidates = new[]
        {
            Path.Combine(Environment.SystemDirectory, "notepad.exe"),
            Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            Path.Combine(Environment.SystemDirectory, "cmd.exe"),
        };

        foreach (var candidate in candidates.Where(File.Exists))
        {
            var result = AuthenticodeVerifier.Verify(candidate);
            if (!result.Verified) continue;

            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Thumbprint));
            return;
        }

        Assert.Inconclusive("No candidate OS binary had a verifiable embedded Authenticode signature.");
    }

    [TestMethod]
    public async Task DiagnosticsReportTheHashPolicy()
    {
        using var fixture = new TestArchive();
        var archive = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));
        var allowlist = Path.Combine(fixture.Directory, "allow.txt");
        File.WriteAllText(allowlist, "# no hashes yet; every plugin file is refused\n");

        var options = CliOptions.Parse(["mcp", "--archive", archive, "--plugin-allowlist", allowlist]);

        await using var session = WorkflowSession.Create(options);
        using (var described = JsonDocument.Parse(session.Describe()))
            AssertTrust(described.RootElement, allowlist);
        using (var host = JsonDocument.Parse(session.DescribeHost()))
            AssertTrust(host.RootElement, allowlist);

        await using var sessionHost = WorkflowSessionHost.Create(options);
        using var capabilities = JsonDocument.Parse(sessionHost.Current.DescribeCapabilities(sessionHost));
        AssertTrust(capabilities.RootElement, allowlist);
    }

    private static void AssertTrust(JsonElement root, string allowlist)
    {
        var trust = root.GetProperty("pluginTrust");
        Assert.AreEqual("hash", trust.GetProperty("mode").GetString());
        Assert.IsTrue(trust.GetProperty("enforced").GetBoolean());
        Assert.AreEqual(0, trust.GetProperty("signerCount").GetInt32());
        Assert.AreEqual(Path.GetFullPath(allowlist), trust.GetProperty("allowlist").GetString());
    }

    internal static string Sha256Of(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
