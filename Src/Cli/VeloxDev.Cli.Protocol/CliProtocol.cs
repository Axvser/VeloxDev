namespace VeloxDev.Cli.Protocol;

/// <summary>The version of the host/plugin contract defined by this package.</summary>
/// <remarks>
/// <para>
/// Increment <see cref="Version"/> when a plugin built against an older contract would misbehave, not for every
/// additive member. A plugin declares the contract it was built against through
/// <see cref="CliPluginAttribute.ProtocolVersion"/>; the CLI refuses a plugin that asks for a newer contract
/// before it creates an instance.
/// </para>
/// <para>
/// The package version and this number answer different questions: the package version follows the release,
/// while this number is the compatibility gate the host can enforce without loading plugin code.
/// </para>
/// </remarks>
public static class CliProtocol
{
    /// <summary>The current contract version.</summary>
    public const int Version = 1;
}
