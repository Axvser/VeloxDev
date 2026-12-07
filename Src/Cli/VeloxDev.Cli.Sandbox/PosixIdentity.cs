using System.Runtime.InteropServices;

namespace VeloxDev.Cli.Sandbox;

/// <summary>The current POSIX user, used to make Docker bind-mount writes match the host owner.</summary>
public static class PosixIdentity
{
    /// <summary>The numeric user id, or <c>null</c> on Windows or when the call fails.</summary>
    public static uint? UserId => OperatingSystem.IsWindows() ? null : TryGet(getuid);

    /// <summary>The numeric group id, or <c>null</c> on Windows or when the call fails.</summary>
    public static uint? GroupId => OperatingSystem.IsWindows() ? null : TryGet(getgid);

    private static uint? TryGet(Func<uint> read)
    {
        try { return read(); }
        catch { return null; }
    }

    [DllImport("libc")]
    private static extern uint getuid();

    [DllImport("libc")]
    private static extern uint getgid();
}
