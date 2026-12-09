namespace VeloxDev.WorkflowSystem;


// 树把 root 存在自己身上时，用它通知 Helper 丢弃按旧 scope 解析的缓存并重绑子组件。
internal interface IWorkflowServiceRootSink
{
    void NotifyServicesChanged();
}
