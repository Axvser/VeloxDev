using Microsoft.Maui.Dispatching;
using VeloxDev.Threading;

namespace VeloxDev.TransitionSystem
{
    public class UIThreadInspector() : TransitionHostBase<NonPriority>
    {
        // Sampling asks IsAlive once per property per frame. Reading Application.Current.Windows each time
        // is at best redundant and at worst a wrapper allocation per property; a per-frame memo answers
        // the loop from one read. The window set only changes on shutdown, so a one-frame lag is harmless.
        private const int AliveCacheMilliseconds = 16;

        private long _aliveCheckedAt = long.MinValue;
        private bool _aliveValue;

        /// <inheritdoc />
        public override bool IsAlive
        {
            get
            {
                var now = Environment.TickCount64;
                if (now - _aliveCheckedAt < AliveCacheMilliseconds)
                {
                    return _aliveValue;
                }

                _aliveCheckedAt = now;
                _aliveValue = Microsoft.Maui.Controls.Application.Current?.Windows?.Count > 0;
                return _aliveValue;
            }
        }

        /// <inheritdoc />
        public override ThreadRef ThreadFor(object target) => ThreadRef.From(DispatcherFor(target));

        internal static IDispatcher? ApplicationDispatcher
        {
            get
            {
                try
                {
                    return Microsoft.Maui.Controls.Application.Current?.Dispatcher;
                }
                catch (Exception)
                {
                    // 应用存在但它的 dispatcher 还没建起来。
                    return null;
                }
            }
        }

        private static IDispatcher? DispatcherFor(object target)
        {
            if (target is BindableObject bindableObject)
            {
                try
                {
                    if (bindableObject.Dispatcher is { } dispatcher) return dispatcher;
                }
                catch (Exception)
                {
                    // 还没挂到 handler 上。
                }
            }

            return ApplicationDispatcher;
        }

        /// <inheritdoc />
        protected override bool IsCurrentThread(ThreadRef thread)
            => thread.TryGet<IDispatcher>(out var dispatcher) && !dispatcher.IsDispatchRequired;

        /// <inheritdoc />
        protected override bool PostCore(object target, ThreadRef thread, Action action, NonPriority priority)
        {
            if (!thread.TryGet<IDispatcher>(out var dispatcher)) return false;

            // Dispatch 的返回值本身就是"有没有被接受"。
            return dispatcher.Dispatch(action);
        }
    }
}
