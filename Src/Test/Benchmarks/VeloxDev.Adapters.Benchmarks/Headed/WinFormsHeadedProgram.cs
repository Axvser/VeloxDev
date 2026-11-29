using System.Windows.Forms;

namespace VeloxDev.Adapters.Benchmarks.Headed;

// WinForms 的入口：消息泵起来之后（Shown）在同一个 UI 线程上跑基准，再关窗退出。
internal static class WinFormsHeadedProgram
{
    public static int Run(HeadedOptions options)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var exitCode = 0;
        var host = new WinFormsHeadedHost(options);
        host.Form.Shown += (_, _) =>
        {
            try
            {
                // 宿主所有方法同步完成，await 不会真正让出；GetResult 不会死锁。
                HeadedBenchmarkCore.ExecuteAsync(options, host).GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception);
                exitCode = 1;
            }
            finally
            {
                host.Dispose();
                host.Form.Close();
            }
        };

        Application.Run(host.Form);
        return exitCode;
    }
}
