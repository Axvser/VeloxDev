using System;
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Telemetry;

/// <summary>Registers the telemetry bridge with the host's DI container.</summary>
public static class TelemetryServiceCollectionExtensions
{
    /// <summary>
    /// Registers a scoped <see cref="TelemetryConfigurator"/> that attaches the bridge to every
    /// <see cref="RuntimeContext"/> created through <see cref="WorkflowRunContext.Create"/>.
    /// </summary>
    public static IServiceCollection AddVeloxTelemetry(
        this IServiceCollection services,
        Action<TelemetryOptions>? configure = null)
    {
        if (services is null) throw new ArgumentNullException(nameof(services));

        var options = new TelemetryOptions();
        configure?.Invoke(options);
        options.Validate();

        services.AddSingleton(options);
        services.AddScoped<TelemetryConfigurator>();
        services.AddScoped<IRuntimeContextConfigurator>(sp => sp.GetRequiredService<TelemetryConfigurator>());
        return services;
    }
}

/// <summary>Scoped bridge owner; disposing the run scope disposes the telemetry attachment.</summary>
internal sealed class TelemetryConfigurator : IRuntimeContextConfigurator, IDisposable
{
    private readonly TelemetryOptions _options;
    private TelemetryAttachment? _attachment;

    public TelemetryConfigurator(TelemetryOptions options) => _options = options;

    public void Configure(RuntimeContext context)
        => _attachment ??= VeloxTelemetry.Attach(context, _options);

    public void Dispose()
    {
        _attachment?.Dispose();
        _attachment = null;
    }
}
