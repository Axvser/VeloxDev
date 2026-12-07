namespace VeloxDev.Cli.Sandbox;

/// <summary>A best-effort cgroup v2 child used for hard memory, CPU and PID limits.</summary>
/// <remarks>
/// Hosts often do not delegate a writable cgroup subtree to an unprivileged process. Every step is therefore
/// optional: if any file cannot be written the group is removed and the caller falls back to rlimits plus
/// timeouts. Docker mode relies on the container's own cgroup instead.
/// </remarks>
internal sealed class LinuxCgroup : IDisposable
{
    private readonly string _path;
    private bool _disposed;

    private LinuxCgroup(string path) => _path = path;

    public static bool IsAvailable()
        => OperatingSystem.IsLinux() && File.Exists("/sys/fs/cgroup/cgroup.controllers");

    public static LinuxCgroup? TryCreate(ResourceLimits limits, int pid)
    {
        if (!IsAvailable()) return null;

        try
        {
            var current = CurrentCgroupPath();
            if (current is null) return null;

            var path = Path.Combine(current, $"veloxdev-{Guid.NewGuid():N}");
            Directory.CreateDirectory(path);

            try
            {
                if (limits.MemoryMb is { } memoryMb and > 0)
                {
                    File.WriteAllText(
                        Path.Combine(path, "memory.max"),
                        ((ulong)memoryMb * 1024 * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture));
                }

                if (limits.MaxProcesses is { } processes and > 0)
                    File.WriteAllText(Path.Combine(path, "pids.max"), processes.ToString(System.Globalization.CultureInfo.InvariantCulture));

                if (limits.CpuPercent is { } percent and > 0 and <= 100)
                {
                    // cpu.max is "quota period" in microseconds; 50% of one CPU is 50000/100000.
                    File.WriteAllText(Path.Combine(path, "cpu.max"),
                        $"{(long)percent * 1000} 100000");
                }

                File.WriteAllText(Path.Combine(path, "cgroup.procs"), pid.ToString(System.Globalization.CultureInfo.InvariantCulture));
                return new LinuxCgroup(path);
            }
            catch
            {
                try { Directory.Delete(path, recursive: true); } catch { /* best effort */ }
                return null;
            }
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            var kill = Path.Combine(_path, "cgroup.kill");
            if (File.Exists(kill)) File.WriteAllText(kill, "1");
        }
        catch { /* the process-tree kill remains */ }

        try { Directory.Delete(_path, recursive: true); }
        catch { /* populated or undelegated groups are cleaned by the next boot */ }
    }

    private static string? CurrentCgroupPath()
    {
        try
        {
            foreach (var line in File.ReadAllLines("/proc/self/cgroup"))
            {
                // cgroup v2 has exactly one hierarchy: "0::/user.slice/...".
                if (!line.StartsWith("0::", StringComparison.Ordinal)) continue;
                var relative = line[3..].TrimStart('/');
                return Path.Combine("/sys/fs/cgroup", relative.Replace('/', Path.DirectorySeparatorChar));
            }
        }
        catch
        {
            return null;
        }

        return null;
    }
}
