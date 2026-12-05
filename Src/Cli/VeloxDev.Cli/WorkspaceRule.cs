namespace VeloxDev.Cli;

/// <summary>
/// The optional path sandbox. When the host names a workspace, every file this process reads or writes must be
/// below it — the archive, the manifest, dependency assemblies, checkpoints, logs and <c>SaveArchive</c> targets.
/// <para>
/// It is deliberately opt-in: the default host has no notion of a project root, and imposing one would break the
/// legitimate "run an archive from anywhere" use. A host that launches the server for one project should set it.
/// </para>
/// </summary>
internal static class WorkspaceRule
{
    /// <summary>Normalizes and validates the workspace root itself.</summary>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        var full = Path.GetFullPath(path);
        if (!Directory.Exists(full))
            throw new DirectoryNotFoundException($"The workspace directory does not exist: {full}");

        // 工作区本身也可能是 junction/symlink；先落到真实路径，后续比较才不会被两种写法绕过。
        var resolved = ResolveRealPath(full);
        return resolved.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    /// <summary>Refuses a path outside the workspace.</summary>
    /// <exception cref="InvalidOperationException">The path escapes the workspace.</exception>
    public static void Ensure(string? workspace, string? path, string what)
    {
        if (workspace is null || string.IsNullOrWhiteSpace(path)) return;

        // 只解析已存在的路径分量：尚不存在的写入目标无法被链接带出沙箱，按字符串拼接处理。
        var full = ResolveRealPath(Path.GetFullPath(path));
        var root = ResolveRealPath(Path.GetFullPath(workspace));
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                     + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, comparison))
            throw new InvalidOperationException(
                $"{what} '{full}' is outside the workspace '{root}'. Start the process without --workspace to lift this restriction.");
    }

    // 逐段解析链接：中间目录是 junction 时，仅对末段调用 ResolveLinkTarget 会漏掉，所以从根开始一段段走。
    private static string ResolveRealPath(string full)
    {
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root)) return full;

        var remainder = full[root.Length..];
        var parts = remainder.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        var current = root;
        var unresolved = false;
        foreach (var part in parts)
        {
            if (unresolved)
            {
                current = Path.Combine(current, part);
                continue;
            }

            var candidate = Path.Combine(current, part);
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                current = candidate;
                unresolved = true;
                continue;
            }

            current = ResolveComponent(candidate);
        }

        return Path.GetFullPath(current);
    }

    private static string ResolveComponent(string path)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            return target?.FullName ?? path;
        }
        catch
        {
            // 无权限读取重解析点时保持原路径：拒绝由前缀比较负责，不把 IO 失败当成越界。
            return path;
        }
    }
}
