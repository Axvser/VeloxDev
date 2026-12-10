using System;

namespace VeloxDev.Cli.Protocol;

/// <summary>Registers the services a plugin contributes to one workflow service scope.</summary>
/// <remarks>
/// <para>
/// Service types are plain <see cref="Type"/> values, so this contract does not reference VeloxDev Core or any
/// GUI framework. A plugin that wants to register, for example, a helper locator passes the locator interface
/// it already references from its own assembly.
/// </para>
/// <para>
/// A service type may be registered once per service root. A second registration from any plugin is rejected
/// instead of silently replacing the first, because a locator or a runtime policy that quietly loses half its
/// registrations is harder to diagnose than a startup error. <c>IHelperLocator</c> is the exception: the CLI
/// composes every plugin's locator into one service.
/// </para>
/// <para>
/// <c>AddMany</c> is the explicit opt-in for collection services: observers, validators and similar
/// contracts that are resolved as a sequence. It does not weaken the one-registration rule for <c>Add</c>.
/// </para>
/// </remarks>
public interface ICliServiceRegistry
{
    /// <summary>Registers an existing instance.</summary>
    /// <param name="scope">The workflow scope that owns the service.</param>
    /// <param name="serviceType">The service contract type.</param>
    /// <param name="instance">The implementation; it must be assignable to <paramref name="serviceType"/>.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="instance"/> is not assignable to <paramref name="serviceType"/>.</exception>
    /// <exception cref="InvalidOperationException">The service type is already registered.</exception>
    void Add(CliServiceScope scope, Type serviceType, object instance);

    /// <summary>Registers a factory.</summary>
    /// <param name="scope">The workflow scope that owns the service.</param>
    /// <param name="lifetime">How the container creates and reuses the instance.</param>
    /// <param name="serviceType">The service contract type.</param>
    /// <param name="factory">Creates one instance. It receives no container; capture dependencies in the plugin.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The service type is already registered.</exception>
    void Add(CliServiceScope scope, CliServiceLifetime lifetime, Type serviceType, Func<object> factory);

    /// <summary>Adds an existing instance to a collection service.</summary>
    /// <param name="scope">The workflow scope that owns the service.</param>
    /// <param name="serviceType">The service contract type, resolved as part of its <c>IEnumerable&lt;T&gt;</c>.</param>
    /// <param name="instance">The implementation; it must be assignable to <paramref name="serviceType"/>.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="instance"/> is not assignable to <paramref name="serviceType"/>, or the type is an open generic.</exception>
    void AddMany(CliServiceScope scope, Type serviceType, object instance);

    /// <summary>Adds a factory to a collection service.</summary>
    /// <param name="scope">The workflow scope that owns the service.</param>
    /// <param name="lifetime">How the container creates and reuses the instance.</param>
    /// <param name="serviceType">The service contract type, resolved as part of its <c>IEnumerable&lt;T&gt;</c>.</param>
    /// <param name="factory">Creates one instance. It receives no container; capture dependencies in the plugin.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The service type is an open generic, or is <c>IHelperLocator</c>.</exception>
    void AddMany(CliServiceScope scope, CliServiceLifetime lifetime, Type serviceType, Func<object> factory);
}
