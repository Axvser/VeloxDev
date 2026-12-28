namespace VeloxDev.Cli;

// 读随 CLI 程序集嵌入的 skills/；默认安装路径不依赖网络。
internal static class BundledSkills
{
    private const string Prefix = "VeloxDev.Cli.Skills/";

    public static Dictionary<string, byte[]> Load()
    {
        var assembly = typeof(BundledSkills).Assembly;
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(Prefix, StringComparison.Ordinal)) continue;
            var relative = name[Prefix.Length..].Replace('\\', '/');
            using var stream = assembly.GetManifestResourceStream(name)
                ?? throw new SkillsException("embedded", $"missing embedded resource '{name}'");
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            files[relative] = NormalizeLineEndings(buffer.ToArray());
        }

        if (files.Count == 0)
            throw new SkillsException("embedded", "this CLI build carries no bundled skills");
        return files;
    }

    // Windows 检出把文本变成 CRLF；归一成 LF 才与仓库内容及 GitHub 拉取逐字节一致。
    private static byte[] NormalizeLineEndings(byte[] data)
    {
        if (data.AsSpan().IndexOf((byte)'\r') < 0) return data;
        var output = new List<byte>(data.Length);
        for (var i = 0; i < data.Length; i++)
        {
            if (data[i] == (byte)'\r' && i + 1 < data.Length && data[i + 1] == (byte)'\n') continue;
            output.Add(data[i]);
        }
        return output.ToArray();
    }
}
