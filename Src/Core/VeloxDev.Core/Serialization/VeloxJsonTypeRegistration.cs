using System;

namespace VeloxDev.Serialization;

/// <summary>One generated type registration handed to <see cref="VeloxJsonRegistry.Register"/>.</summary>
public readonly struct VeloxJsonTypeRegistration
{
    /// <summary>Creates one type registration.</summary>
    /// <param name="type">The serializable type.</param>
    /// <param name="writer">Its writer.</param>
    /// <param name="reader">Its reader.</param>
    /// <param name="writtenName">The assembly-qualified name written to <c>$type</c>.</param>
    /// <param name="declaresType">Whether the registering assembly declares <paramref name="type"/>.</param>
    public VeloxJsonTypeRegistration(
        Type type,
        IVeloxJsonWriter writer,
        IVeloxJsonReader reader,
        string writtenName,
        bool declaresType)
    {
        Type = type ?? throw new ArgumentNullException(nameof(type));
        Writer = writer ?? throw new ArgumentNullException(nameof(writer));
        Reader = reader ?? throw new ArgumentNullException(nameof(reader));
        WrittenName = writtenName ?? throw new ArgumentNullException(nameof(writtenName));
        DeclaresType = declaresType;
    }

    /// <summary>The serializable type.</summary>
    public Type Type { get; }

    /// <summary>The type's writer.</summary>
    public IVeloxJsonWriter Writer { get; }

    /// <summary>The type's reader.</summary>
    public IVeloxJsonReader Reader { get; }

    /// <summary>The assembly-qualified name written to <c>$type</c>.</summary>
    public string WrittenName { get; }

    /// <summary>Whether the registering assembly declares <see cref="Type"/>.</summary>
    public bool DeclaresType { get; }
}
