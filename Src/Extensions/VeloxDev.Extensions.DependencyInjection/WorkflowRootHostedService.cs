using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection;

// Host 型宿主的自动挂接点：AddVeloxDev 注册它，StartAsync 时把宿主 provider 接到 WorkflowServices。
// 已经显式 Attach / UseVeloxDev 时不再覆盖，StopAsync 只摘自己挂上的 root。
internal sealed class WorkflowRootHostedService : IHostedService
{
    private readonly IServiceProvider provider;
    private readonly WorkflowServiceKindMap kinds;
    private IWorkflowServiceRoot? attached;

    public WorkflowRootHostedService(IServiceProvider provider, WorkflowServiceKindMap kinds)
    {
        this.provider = provider;
        this.kinds = kinds;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (WorkflowServices.Root is null)
        {
            // 优先挂 DI 里的 IWorkflowServiceRoot 单例，让注入方拿到的就是被挂接的实例。
            attached = provider.GetService(typeof(IWorkflowServiceRoot)) as IWorkflowServiceRoot
                ?? new MicrosoftWorkflowServiceRoot(provider, kinds);
            WorkflowServices.Attach(attached);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (attached is not null && ReferenceEquals(WorkflowServices.Root, attached))
            WorkflowServices.Detach();

        attached = null;
        return Task.CompletedTask;
    }
}
