using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Serialization;

namespace VeloxDev.Extensions.Test.Serialization;

/// <summary>A type the archive activates through its only public constructor.</summary>
[Archivable]
public sealed class ConstructedOnly
{
    public ConstructedOnly(string name, int count)
    {
        Name = name;
        Count = count;
    }

    public string Name { get; }
    public int Count { get; }
    public bool Flag { get; set; }
}

/// <summary>A member whose setter reads a constructor-initialized member.</summary>
[Archivable]
public sealed class OrderSensitive
{
    private string? observed;

    public OrderSensitive(string? name, int count)
    {
        Name = name;
        Count = count;
    }

    public string? Name { get; }
    public int Count { get; set; }

    public string? Observed
    {
        get => observed;
        set => observed = $"{Count}:{value}";
    }
}

/// <summary>
/// The minimal activation path: a type without a public parameterless constructor is constructed with its
/// constructor parameters' default values, then the writable members are assigned. Members the constructor
/// initialized are assigned first so a dependent setter sees the restored value.
/// </summary>
[TestClass]
public sealed class ArchiveActivationTests
{
    [TestMethod]
    public void AConstructedType_LoadsWithDefaultsAndWritableMembers()
    {
        var original = new ConstructedOnly("source", 3) { Flag = true };

        var restored = VeloxJsonSerializer.Deserialize<ConstructedOnly>(VeloxJsonSerializer.Serialize(original));

        Assert.IsNotNull(restored);
        Assert.IsTrue(restored!.Flag, "the writable member is restored");
        Assert.IsNull(restored.Name, "a constructor-only get-only member stays at its default");
        Assert.AreEqual(0, restored.Count, "a constructor-only get-only member stays at its default");
    }

    /// <summary>
    /// The document deliberately puts the dependent member before the one the constructor initialized. Reading
    /// in document order would run the setter with <c>Count == 0</c>; the two-phase reader assigns <c>Count</c>
    /// first because the constructor initialized it.
    /// </summary>
    [TestMethod]
    public void AConstructorInitializedMember_IsAssignedBeforeTheOthers()
    {
        const string json = """{ "$id": "1", "Observed": "x", "Count": 5 }""";

        var restored = VeloxJsonSerializer.Deserialize<OrderSensitive>(json);

        Assert.IsNotNull(restored);
        Assert.AreEqual("5:x", restored!.Observed);
        Assert.AreEqual(5, restored.Count);
    }
}
