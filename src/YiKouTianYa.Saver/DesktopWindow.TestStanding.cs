using System;
using System.Windows.Threading;

namespace YiKouTianYa.Saver
{
    // 测试动作：鼠标沿屏幕边框顺时针划过 / 在屏幕上画叉 命中后，
    // 角色临时进入站立注视并跟随鼠标约 5 秒；结束后由 LeaveInteraction 接回托腮动作/待机。
    internal sealed partial class DesktopWindow
    {
        private const int TestStandingDurationMs = 5000;
        private bool _testStandingActive;
        private int _testStandingStartTick;
        private string _testStandingLastDirection = "\u0000";
        private DispatcherTimer? _testStandingTimer;

        /// <summary>当前是否处于手势触发的临时站立注视状态（到时自动结束）。</summary>
        public bool TestStandingActive
        {
            get
            {
                if (!_testStandingActive) return false;
                if (unchecked(Environment.TickCount - _testStandingStartTick) >= TestStandingDurationMs)
                {
                    EndTestStanding();
                    return false;
                }
                return true;
            }
        }

        /// <summary>手势命中：立即切站立注视并按当前鼠标方向选站立注视图，开始约 5 秒倒计时。</summary>
        public void TriggerTestStandingGaze(string gestureLabel, string direction, int x, int y)
        {
            if (_disposed || _debugActive || !_config.InteractEnabled) return;
            if (!IsGazeDirection(direction)) direction = "";
            ClearCrossScreenWatch();
            CancelThinkCircleFollow(false);
            PrepareCrossScreenImmediate();
            _testStandingActive = true;
            _testStandingStartTick = Environment.TickCount;
            _testStandingLastDirection = direction;
            Log.Info(ScreenTag() + " 测试动作命中：" + gestureLabel + "→站立注视跟随鼠标约" + (TestStandingDurationMs / 1000) + "秒 at=" + x + "," + y);
            _gaze.Schedule(GazeMode.Standing, direction);
            CommitGaze(direction);
            if (_testStandingTimer == null)
            {
                _testStandingTimer = new DispatcherTimer();
                _testStandingTimer.Tick += TestStandingTimer_Tick;
            }
            _testStandingTimer.Stop();
            _testStandingTimer.Interval = TimeSpan.FromMilliseconds(TestStandingDurationMs);
            _testStandingTimer.Start();
        }

        /// <summary>测试站立注视期间由鼠标移动调用：按鼠标极坐标方向实时切换站立注视图。</summary>
        public void UpdateTestStandingGaze(string direction)
        {
            if (_disposed || _debugActive || !_config.InteractEnabled) return;
            if (!TestStandingActive) return;
            if (!IsGazeDirection(direction)) direction = "";
            if (string.Equals(direction, _testStandingLastDirection, StringComparison.Ordinal)
                && (_activeKind == MediaKind.GazeReaction
                    || (_loadingLayer >= 0 && _loadingKind == MediaKind.GazeReaction)))
                return;
            _testStandingLastDirection = direction;
            _gaze.Schedule(GazeMode.Standing, direction);
            CommitGaze(direction);
        }

        /// <summary>取消临时站立注视（被跨屏注视、点击、拖拽、离开桌面等交互接管时调用）。</summary>
        private void CancelTestStanding()
        {
            if (_testStandingTimer != null) _testStandingTimer.Stop();
            _testStandingActive = false;
            _testStandingLastDirection = "\u0000";
        }

        private void TestStandingTimer_Tick(object? sender, EventArgs e)
        {
            _testStandingTimer?.Stop();
            EndTestStanding();
        }

        private void EndTestStanding()
        {
            if (!_testStandingActive) return;
            _testStandingActive = false;
            if (_testStandingTimer != null) _testStandingTimer.Stop();
            _testStandingLastDirection = "\u0000";
            Log.Info(ScreenTag() + " 测试动作站立注视结束（约" + (TestStandingDurationMs / 1000) + "秒）");
            LeaveInteraction();
        }
    }
}
