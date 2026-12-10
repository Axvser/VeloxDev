using System.ComponentModel;
using System.Diagnostics;

namespace VeloxDev.Cli;

internal interface IDotnetNewRunner
{
    Task<DotnetNewResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

internal sealed record DotnetNewResult(int ExitCode, string StandardOutput, string StandardError)
{
    public bool Succeeded => ExitCode == 0;
}

// 模板引擎是唯一的安装器；这里只负责启动、收集输出和传播退出码。
internal sealed class DotnetNewRunner : IDotnetNewRunner
{
    public async Task<DotnetNewResult> RunAsync(
        IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["DOTNET_NOLOGO"] = "1";
        // 输出只用来看错误；固定英文让解析不受机器语言影响。
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            throw new TemplatesException("io", $"cannot start dotnet: {ex.Message}");
        }

        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return new DotnetNewResult(
                process.ExitCode,
                await stdout.ConfigureAwait(false),
                await stderr.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
    }
}

internal sealed class TemplatesException(string kind, string message, int? exitCode = null) : Exception(message)
{
    public string Kind { get; } = kind;

    public int? ExitCode { get; } = exitCode;
}
