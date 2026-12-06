# 已知坑

## Worker 输出读取必须显式传 CancellationToken.None

`WorkerRunner.ExecuteAsync` 与 `WorkerControlClient.EnsureConnectedAsync` 里的 `ReadToEndAsync` 传 `CancellationToken.None`，不能传 `ct`：取消或超时后仍要读回已产生的 stderr，传 `ct` 会让取消分支的 `await stderr` 抛 `OperationCanceledException` 并丢掉输出。
