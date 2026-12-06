# 已知坑

## Worker 输出读取必须显式传 CancellationToken.None

`WorkerRunner.ExecuteAsync` 与 `WorkerControlClient.EnsureConnectedAsync` 里的 `ReadToEndAsync` 传 `CancellationToken.None`，不能传 `ct`：取消或超时后仍要读回已产生的 stderr，传 `ct` 会让取消分支的 `await stderr` 抛 `OperationCanceledException` 并丢掉输出。

## 节点执行成功但行为是 no-op

`[WorkflowBuilder.Node]` 生成 `ContainerNodeHelper`；它只在安装时从 `WorkflowServices.Root` / graph scope 找
`IHelperLocator`。CLI 的 `WorkflowSession.Create` 必须在 `VeloxJsonSerializer.Deserialize` **之前** attach 插件 root；
attach 晚于反序列化时，节点已经固化成默认 helper，`ReceiveAsync` 返回 null。`GetHostDiagnostics` 的 `nodes[].helper` 是观测面。

## 带 `--workspace` 的句柄式运行失败

`WorkerControlClient` 把 `--workspace` 传给长驻 worker，而 worker 的 snapshot 在 `%TEMP%/veloxdev-control`。
`CliOptions.CreateWorker` 必须置 `HostTransientArchive`，`WorkflowSession.Create` 据此跳过对 snapshot 的
`WorkspaceRule.Ensure`；用户路径（插件程序集、checkpoint、log）仍要校验。
