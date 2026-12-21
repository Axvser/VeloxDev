using System;

namespace VeloxDev.Serialization;

/// <summary>
/// Marks a closed generic type whose serializer was generated in the declaring assembly.
/// </summary>
/// <remarks>
/// A consumer assembly can name a closed generic declared elsewhere; when the declaring assembly already
/// emitted its serializer, the generated marker lets the consumer skip emitting a narrower duplicate.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly, Inherited = false, AllowMultiple = true)]
public sealed class VeloxJsonGeneratedTypeAttribute(Type type) : Attribute
{
    /// <summary>The closed generic type the declaring assembly generated a serializer for.</summary>
    public Type Type { get; } = type ?? throw new ArgumentNullException(nameof(type));
}
