using System.Reflection;
using VeloxDev.DynamicTheme;

namespace VeloxDev.Core.Test.DynamicTheme;

/// <summary>
/// The static theme cache is process-wide: one entry per type, shared by every consumer. A dictionary handed out
/// by <see cref="ThemeCache.GetStaticForType"/> is the consumer's own to inspect, not its own to rewrite — mutating
/// it must not reach the cache every other consumer reads.
/// </summary>
[TestClass]
public class ThemeCacheIsolationTests
{
    private sealed class Probe
    {
        public string Value { get; set; } = string.Empty;
    }

    [TestMethod]
    public void GetStaticForType_ReturnsADetachedCopyOfTheSharedValues()
    {
        var type = typeof(Probe);
        var property = type.GetProperty(nameof(Probe.Value))!;
        var shared = new Dictionary<Type, object?> { [typeof(Dark)] = "dark" };

        ThemeCache.RegisterType(
            type,
            new Dictionary<string, (PropertyInfo Property, Dictionary<Type, object?> Values)>
            {
                [nameof(Probe.Value)] = (property, shared),
            });

        var first = ThemeCache.GetStaticForType(type);
        first[nameof(Probe.Value)][property][typeof(Dark)] = "MUTATED";
        first[nameof(Probe.Value)][property][typeof(Light)] = "added";

        var second = ThemeCache.GetStaticForType(type);

        Assert.AreEqual("dark", second[nameof(Probe.Value)][property][typeof(Dark)],
            "a caller must not be able to rewrite the process-wide cache through the returned dictionary");
        Assert.IsFalse(second[nameof(Probe.Value)][property].ContainsKey(typeof(Light)),
            "and must not be able to add entries to it either");
    }
}
