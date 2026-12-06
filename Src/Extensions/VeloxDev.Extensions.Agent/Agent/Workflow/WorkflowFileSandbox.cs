using System;
using System.IO;
using System.Runtime.InteropServices;

namespace VeloxDev.AI.Workflow;

// 模型只给相对路径；这个类把路径锁在宿主指定的目录里。net8 下解析已有分量的链接，netstandard2.0 只做前缀检查。
internal static class WorkflowFileSandbox
{
    public static string NormalizeRoot(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("A workflow directory is required.", nameof(directory));

        var full = Path.GetFullPath(directory);
        if (!Directory.Exists(full))
            throw new DirectoryNotFoundException($"The workflow directory does not exist: {full}");

#if NET8_0_OR_GREATER
        full = ResolveRealPath(full);
#endif
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static string Resolve(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new ArgumentException("A relative file path is required.", nameof(relativePath));
        if (Path.IsPathRooted(relativePath))
            throw new ArgumentException(
                "Use a path relative to the configured workflow directory, not an absolute path.",
                nameof(relativePath));

        var full = Path.GetFullPath(Path.Combine(root, relativePath));
#if NET8_0_OR_GREATER
        full = ResolveRealPath(full);
#endif

        var basePath = Path.GetFullPath(root).TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var prefix = basePath + Path.DirectorySeparatorChar;
        var comparison = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!full.StartsWith(prefix, comparison))
            throw new InvalidOperationException(
                $"'{relativePath}' is outside the configured workflow directory.");

        return full;
    }

#if NET8_0_OR_GREATER
    // 逐段解析已有分量的链接：只解析末段会漏掉中间目录是 junction 的情况。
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
            return info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
        }
        catch
        {
            // 无权限读重解析点时保留原路径；越界仍由前缀比较拒绝，不把 IO 失败当成越界。
            return path;
        }
    }
#endif
}
