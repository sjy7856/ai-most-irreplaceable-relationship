#nullable enable
using System;
using System.IO;

namespace YiKouTianYa.Saver
{
    // 调试显示模式：设置页通过命名管道驱动指定屏幕显示预览帧，期间暂停正常待机/注视/点击
    internal sealed partial class DesktopWindow
    {
        private bool _debugActive;
        private string _debugClipPath = "";

        public bool IsDebugActive => _debugActive;

        /// <summary>显示调试图片：只切换图片并停在当前帧，不启动任何动作/注视/点击计时器。</summary>
        public void SetDebugImage(string path)
        {
            if (_disposed || string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            bool same = _debugActive && string.Equals(_activeClipPath, path, StringComparison.OrdinalIgnoreCase);
            _debugActive = true;
            _debugClipPath = path;
            if (same) return;
            StopNormalActivityForDebug();
            Log.Info(ScreenTag() + " 调试显示 file=" + Path.GetFileName(path));
            StartItem(path, MediaKind.Debug);
        }

        /// <summary>结束调试：清空调试状态并恢复正常待机流程。</summary>
        public void ClearDebugImage()
        {
            if (_disposed || !_debugActive) return;
            _debugActive = false;
            _debugClipPath = "";
            StopNormalActivityForDebug();
            Log.Info(ScreenTag() + " 调试模式结束，恢复正常待机");
            PlayNextIdle();
        }

        private void StopNormalActivityForDebug()
        {
            AbortListenAction("进入调试预览");
            try
            {
                _imageTimer.Stop();
                _gazeTimer.Stop();
                _gazeIdleTimer.Stop();
                _gazeDwellTimer.Stop();
                _idleSwitchTimer.Stop();
            }
            catch { }
            _pendingStartupWave = false;
            _startupWaveIndex = -1;
            _startupWavePlaying = false;
            _pendingIdleAction = false;
            _idleActionIndex = -1;
            _gazeReturnIndex = -1;
            _currentIdleDef = null;
            ResetGazeState();
            _clickSequence.Clear();
            _clickSequenceIndex = -1;
            _clickMainPath = "";
            _actionDueTick = 0;
            _stretchJitterDebt = 0;
        }
    }
}
