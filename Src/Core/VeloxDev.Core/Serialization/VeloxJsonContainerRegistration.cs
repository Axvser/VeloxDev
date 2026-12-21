using System;

namespace VeloxDev.Serialization;

/// <summary>One generated container factory registration handed to <see cref="VeloxJsonRegistry.Register"/>.</summary>
public readonly struct VeloxJsonContainerRegistration
{
    /// <summary>Creates one container registration.</summary>
    /// <param name="type">The container's declared type.</param>
    /// <param name="factory">Creates an empty instance of the container.</param>
    public VeloxJsonContainerRegistration(Type type, Func<object> factory)
    {
        Type = type ?? throw new ArgumentNullException(nameof(type));
        Factory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    /// <summary>The container's declared type.</summary>
    public Type Type { get; }

    /// <summary>Creates an empty instance of the container.</summary>
    public Func<object> Factory { get; }
}
