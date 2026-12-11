using System;
using System.IO;

namespace VeloxDev.Testing;

// 受限令牌下测试进程写不进 %TEMP%/%LOCALAPPDATA%，所以临时文件放在测试程序集旁边。
// 每个测试工程各编译一份，互不共享；目录按需创建。
internal static class TestPaths
{
    // 本次测试进程的临时根目录。每次访问都确保目录存在。
    internal static string Temp
    {
        get
        {
            var path = Path.Combine(AppContext.BaseDirectory, "test-temp");
            Directory.CreateDirectory(path);
            return path;
        }
    }

    // 在 Temp 下创建一个 GUID 命名的子目录。
    internal static string CreateDirectory(string prefix)
    {
        var path = Path.Combine(Temp, prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    // 在 Temp 下创建一个 GUID 命名的空文件；extension 可带或不带前导点。
    internal static string CreateFile(string prefix, string extension)
    {
        if (!string.IsNullOrEmpty(extension) && extension[0] != '.')
        {
            extension = "." + extension;
        }

        var path = Path.Combine(Temp, prefix + "-" + Guid.NewGuid().ToString("N") + extension);
        using (File.Create(path))
        {
        }

        return path;
    }
}
