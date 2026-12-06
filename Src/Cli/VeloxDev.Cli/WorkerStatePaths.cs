namespace VeloxDev.Cli;

// stateFile 会被 LoadArchive 采纳；带 --workspace 时必须落回沙箱内，否则父进程自己会拒绝它。
internal static class WorkerStatePaths
{
    // 状态文件只用于「采纳一次」；更早的文件不再被引用，留着只会让目录无限增长。
    internal const int RetainedStateFiles = 20;

    public static string Directory(string? workspace)
    {
        var root = ResolveDirectory(workspace);
        System.IO.Directory.CreateDirectory(root);
        // 调用方紧接着会写一份新文件；先留出一个名额，写完正好不超过 RetainedStateFiles。
        Prune(root, RetainedStateFiles - 1);
        return root;
    }

    public static string NewStateFile(string? workspace)
        => Path.Combine(Directory(workspace), $"{Guid.NewGuid():N}.state.json");

    // 只回答路径，不创建目录：诊断/报告是只读调用，不该在磁盘上留下副作用。
    internal static string ResolveDirectory(string? workspace)
    {
        return string.IsNullOrWhiteSpace(workspace)
            ? Path.Combine(Path.GetTempPath(), "veloxdev-worker")
            : Path.Combine(Path.GetFullPath(workspace), ".veloxdev", "worker");
    }

    // 只清理本工具命名的状态文件；其它文件一律不碰。删除是 best-effort：别的进程可能正打开它。
    private static void Prune(string directory, int keep)
    {
        if (keep < 0) keep = 0;

        string[] files;
        try { files = System.IO.Directory.GetFiles(directory, "*", SearchOption.TopDirectoryOnly); }
        catch { return; }

        var candidates = new List<FileInfo>();
        foreach (var path in files)
        {
            var name = Path.GetFileName(path);
            if (!name.EndsWith(".state.json", StringComparison.OrdinalIgnoreCase) &&
                !name.EndsWith(".node-state.json", StringComparison.OrdinalIgnoreCase))
                continue;

            try { candidates.Add(new FileInfo(path)); }
            catch { /* a vanished file is already pruned */ }
        }

        if (candidates.Count <= keep) return;

        // 新的在最前；时间相同用文件名兜底，保证排序稳定。
        candidates.Sort((left, right) =>
        {
            var byTime = right.LastWriteTimeUtc.CompareTo(left.LastWriteTimeUtc);
            return byTime != 0 ? byTime : string.CompareOrdinal(right.Name, left.Name);
        });

        for (var index = keep; index < candidates.Count; index++)
        {
            try { candidates[index].Delete(); }
            catch { /* another process may still hold it; the next run retries */ }
        }
    }
}
