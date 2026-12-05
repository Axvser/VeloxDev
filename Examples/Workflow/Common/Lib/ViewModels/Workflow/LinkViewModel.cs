using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace Demo.ViewModels;

[WorkflowBuilder.Link]
public partial class LinkViewModel
{
    public LinkViewModel() => InitializeWorkflow();

    [VeloxProperty] private bool usePolyline = true;
}
