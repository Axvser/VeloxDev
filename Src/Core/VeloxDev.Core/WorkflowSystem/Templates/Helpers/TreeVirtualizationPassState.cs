namespace VeloxDev.WorkflowSystem;

// 一次安装代际的虚拟化回投状态：每代一个对象，旧代回调只持有旧对象，版本检查据此丢弃。
internal sealed class TreeVirtualizationPassState(int installVersion)
{
    public int InstallVersion { get; } = installVersion;
}
