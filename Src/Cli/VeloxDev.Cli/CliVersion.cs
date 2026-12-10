using System.Reflection;

namespace VeloxDev.Cli;

// 包版本只从程序集信息读；+commit 是 SourceLink 的构建元数据，不参与版本比较。
internal static class CliVersion
{
    public static string Information { get; } = ReadInformation();

    public static string Numeric => Information.Split('+', 2)[0];

    internal static string ReadInformation(Assembly? assembly = null)
    {
        assembly ??= typeof(CliOptions).Assembly;
        return assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false)
            is [AssemblyInformationalVersionAttribute { InformationalVersion: { Length: > 0 } informational }, ..]
            ? informational
            : assembly.GetName().Version?.ToString() ?? "0.0.0";
    }
}
