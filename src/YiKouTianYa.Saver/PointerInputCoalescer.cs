using System;
using System.Windows.Threading;

namespace YiKouTianYa.Saver
{
    /// <summary>鼠标采样合并器：钩子回调只记录最新坐标，由 UI 定时器约 33ms 消费一次，避免 UI 线程事件堆积。</summary>
    internal sealed class PointerInputCoalescer
    {
        public const int DefaultIntervalMs = 33;
        private const int MinIntervalMs = 10;

        private readonly DispatcherTimer _timer = new DispatcherTimer();
        private readonly Action<int, int, int> _dispatch;
        private int _x, _y, _evt = -1;
        private bool _running;
        private int _intervalMs;

        public PointerInputCoalescer(Action<int, int, int> dispatch, int intervalMs = DefaultIntervalMs)
        {
            _dispatch = dispatch;
            _intervalMs = Math.Max(MinIntervalMs, intervalMs);
            _timer.Interval = TimeSpan.FromMilliseconds(_intervalMs);
            _timer.Tick += (s, e) => Flush();
        }

        /// <summary>动态调整派发间隔（环视跟随期间调小以降低切帧滞后）；当前计时不打断，下一次启动生效。</summary>
        public void SetIntervalMs(int intervalMs)
        {
            intervalMs = Math.Max(MinIntervalMs, intervalMs);
            if (_intervalMs == intervalMs) return;
            _intervalMs = intervalMs;
            _timer.Interval = TimeSpan.FromMilliseconds(intervalMs);
        }

        public void PostMove(int x, int y)
        {
            _x = x;
            _y = y;
            _evt = 0;
            if (_running) return;
            _running = true;
            _timer.Start();
        }

        private void Flush()
        {
            _timer.Stop();
            _running = false;
            int evt = _evt;
            if (evt < 0) return;
            _evt = -1;
            _dispatch(_x, _y, evt);
        }

        public void Stop()
        {
            try { _timer.Stop(); } catch { }
            _evt = -1;
            _running = false;
        }
    }
}
