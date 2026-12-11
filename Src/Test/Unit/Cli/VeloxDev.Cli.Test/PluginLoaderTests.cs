using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

[TestClass]
public class PluginLoaderTests
{
    [TestMethod]
    public void PrepareCopyWritesAnOwnedCopyAndLeavesTheSourceUnlocked()
    {
        var sourceRoot = Path.Combine(TestPaths.Temp, $"veloxdev-loader-source-{Guid.NewGuid():N}");
        var stagingRoot = Path.Combine(TestPaths.Temp, $"veloxdev-loader-staging-{Guid.NewGuid():N}");
        Directory.CreateDirectory(sourceRoot);

        var assemblySource = Path.Combine(AppContext.BaseDirectory, "VeloxDev.Cli.Test.Copy.dll");
        Assert.IsTrue(File.Exists(assemblySource), assemblySource);

        var source = Path.Combine(sourceRoot, Path.GetFileName(assemblySource));
        File.Copy(assemblySource, source);

        try
        {
            var loader = new PluginLoader(stagingRoot);
            var staged = loader.PrepareCopy(source);

            Assert.IsTrue(File.Exists(staged), staged);
            Assert.IsNotNull(loader.StagingDirectory);
            Assert.IsTrue(
                Path.GetFullPath(staged).StartsWith(Path.GetFullPath(stagingRoot), StringComparison.OrdinalIgnoreCase),
                staged);
            Assert.AreEqual(Path.GetFileName(source), Path.GetFileName(staged));

            // No load handle was opened on the source; a rebuild can replace it immediately.
            File.Delete(source);
            Assert.IsFalse(File.Exists(source));
        }
        finally
        {
            try { Directory.Delete(sourceRoot, recursive: true); }
            catch { /* the staging copy stays for this process */ }
        }
    }

    [TestMethod]
    public void PrepareCopyCanBeDisabled()
    {
        var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "VeloxDev.Cli.Test.Copy.dll"));
        var loader = new PluginLoader(Path.Combine(TestPaths.Temp, $"veloxdev-loader-staging-{Guid.NewGuid():N}"))
        {
            CopyAssemblies = false,
        };

        Assert.AreEqual(source, loader.PrepareCopy(source));
        Assert.IsNull(loader.StagingDirectory);
    }

    [TestMethod]
    public void AnAllowlistedHashLoadsTheAssembly()
    {
        var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "VeloxDev.Cli.Test.Copy.dll"));
        var allowlist = WriteAllowlist(PluginTrustTests.Sha256Of(source));
        try
        {
            var loader = CreateLoader(allowlist);
            var assembly = loader.Load(source);

            Assert.IsNotNull(assembly);
            CollectionAssert.Contains(new List<string>(loader.LoadedPaths), source);
        }
        finally
        {
            File.Delete(allowlist);
        }
    }

    [TestMethod]
    public void AnUnlistedHashIsRefusedBeforeLoading()
    {
        var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "VeloxDev.Cli.Test.Copy.dll"));
        var allowlist = WriteAllowlist(new string('0', 64));
        try
        {
            var loader = CreateLoader(allowlist);
            var error = Assert.ThrowsExactly<PluginTrustException>(() => loader.Load(source));

            StringAssert.Contains(error.Message, source);
            StringAssert.Contains(error.Message, allowlist);
            StringAssert.Contains(error.Message, PluginTrustTests.Sha256Of(source));
            Assert.IsEmpty(loader.LoadedPaths);
        }
        finally
        {
            File.Delete(allowlist);
        }
    }

    [TestMethod]
    public void AResidentAssemblyIsStillVerified()
    {
        var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "VeloxDev.Cli.Test.Copy.dll"));

        // Load it once without a policy so the simple name is resident in the default context.
        var warm = CreateLoader(allowlist: null);
        warm.Load(source);

        var allowlist = WriteAllowlist(new string('0', 64));
        try
        {
            var guarded = CreateLoader(allowlist);
            var error = Assert.ThrowsExactly<PluginTrustException>(() => guarded.Load(source));

            StringAssert.Contains(error.Message, "not listed");
        }
        finally
        {
            File.Delete(allowlist);
        }
    }

    private static PluginLoader CreateLoader(string? allowlist)
    {
        var loader = new PluginLoader(Path.Combine(TestPaths.Temp, $"veloxdev-loader-staging-{Guid.NewGuid():N}"))
        {
            CopyAssemblies = false,
        };
        loader.TrustPolicy = PluginTrustPolicy.Create(allowlist, [], workspace: null);
        return loader;
    }

    private static string WriteAllowlist(string hash)
    {
        var path = Path.Combine(TestPaths.Temp, $"veloxdev-allow-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, hash + "  VeloxDev.Cli.Test.Copy.dll" + Environment.NewLine);
        return path;
    }
}
