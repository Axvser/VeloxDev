namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 执行器在驱动一个节点前放进会话的坐标：稳定的节点键、最内层区域路径与轮次。
// 驱动只据此写事务记录；检查点键仍是字符串，不出现引擎 id。
internal readonly struct DriveTransactionCoordinates
{
    public DriveTransactionCoordinates(string nodeKey, string regionPath, int iteration)
    {
        NodeKey = nodeKey;
        RegionPath = regionPath;
        Iteration = iteration;
    }

    public string NodeKey { get; }

    public string RegionPath { get; }

    public int Iteration { get; }
}

// 会话与分支门面都实现它；自定义 IRuntimeContext 不实现时，驱动退回「类型名#驱动序、空区域」的老办法。
internal interface IDriveTransactionCoordinatesHost
{
    DriveTransactionCoordinates? DriveTransactionCoordinates { get; set; }
}
