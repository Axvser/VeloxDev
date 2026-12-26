using System.Diagnostics;
using VeloxDev.Timing;

namespace VeloxDev.WebAssembly
{

    // 浏览器页面的时间源：底层仍是机器钟，只是页面隐藏期间把时间冻住并停喂（SetHostFeeding(false)），
    // 恢复后从冻住的位置接着走，后台标签页那段时长不会被算进任何动画。
    internal sealed class BrowserFrameTimeSource : TimeSourceCore
    {
        private readonly BrowserFrameClock _clock;

        internal BrowserFrameTimeSource(BrowserFrameClock clock)
            : base(clock.Stamp, TimeConversion.DefaultTicksPerSecond)
        {
            _clock = clock;
            clock.Track(this);
        }

        internal void SetFeeding(bool feeding) => SetHostFeeding(feeding);
    }
}
