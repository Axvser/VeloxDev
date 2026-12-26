using System.Collections.ObjectModel;
using System.ComponentModel;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{
    internal abstract class WebWorkflowHelper : IWorkflowHelper
    {
        public virtual void Closing() { }
        public virtual Task CloseAsync() => Task.CompletedTask;
        public virtual void Closed() { }
    }
}
