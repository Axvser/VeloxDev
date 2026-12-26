using System.Collections.ObjectModel;
using System.ComponentModel;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{
    // 实现 Core 工作流组件契约的无宿主代理模型，供 Core 几何/数学服务读写 TypeScript 对象模型的数据。

    internal abstract class WebWorkflowComponent : IWorkflowComponent
    {
        private IVeloxCommand? _closeCommand;

        public event PropertyChangingEventHandler? PropertyChanging;
        public event PropertyChangedEventHandler? PropertyChanged;

        public IVeloxCommand CloseCommand => _closeCommand ??= new VeloxCommand((_, _) =>
        {
            CloseCore();
            return Task.CompletedTask;
        });

        protected virtual void CloseCore() { }

        public void InitializeWorkflow() => InitializeWorkflowCore();

        protected virtual void InitializeWorkflowCore() { }

        public void OnPropertyChanging(string propertyName)
            => PropertyChanging?.Invoke(this, new PropertyChangingEventArgs(propertyName));

        public void OnPropertyChanged(string propertyName)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
