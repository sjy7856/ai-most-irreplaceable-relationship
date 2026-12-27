#nullable enable
using System;
using System.Windows.Threading;

namespace YiKouTianYa.Saver
{
    // 跨屏互动：鼠标切到另一块屏后，本屏角色先在约 6 秒内按「角色→鼠标」真实方向做跨屏九视角注视，
    // 随后转入托腮注视 → 待机动作轮播（含托腮/懒腰/待机组合），约 15 秒后再接回跨屏注视形成闭环；
    // 鼠标回到本屏、离开桌面或触发其他互动时结束。
    internal sealed partial class DesktopWindow
    {
        private enum CrossScreenPhase { None, Gaze, IdleCycle }

        private const int CrossScreenGazeHoldMs = 6000;
        private const int CrossScreenIdleCycleMs = 15000;

        private bool _crossScreenWatching;
        private string _crossScreenGazeKey = "";
        private CrossScreenPhase _crossScreenPhase = CrossScreenPhase.None;
        private DispatcherTimer? _crossScreenPhaseTimer;

        public bool CrossScreenWatching => _crossScreenWatching;

        /// <summary>由 DesktopSession 在鼠标位于其他屏幕时调用：viewKey 为按真实方向换算的托腮角度键（空=正面）；
        /// justLeft=true 表示鼠标刚从本屏切走，立即打断当前待机/动作/过渡并进入跨屏注视。</summary>
        public void SetCrossScreenWatch(string viewKey, bool justLeft)
        {
            if (_disposed || _debugActive) return;
            if (_listenActive)
            {
                // 听歌/共享听歌期间不进入跨屏注视；鼠标切离角色屏时一起听歌回到当前听歌等待帧/变体，音乐继续
                UpdateListenGazeByDirection("");
                return;
            }
            if (IsRestActionInProgress) return; // 休息动作（击掌→咳嗽→懒腰）进行中不被跨屏注视打断
            if (_restFrownActive) return; // 图标停在角色头部期间保持皱眉，不进入跨屏注视
            CancelTestStanding();
            if (!_config.InteractEnabled || !_actions.IsInteractionEnabled(ActionManifest.InteractionCrossGaze))
            {
                if (_crossScreenWatching) ClearCrossScreenWatch();
                if (!_config.InteractEnabled) LeaveInteractionForOtherScreen(false);
                return;
            }
            if (!IsGazeDirection(viewKey)) viewKey = "";
            bool entering = !_crossScreenWatching;
            _crossScreenWatching = true;
            _crossScreenGazeKey = viewKey;
            if (entering || justLeft)
            {
                PrepareCrossScreenImmediate();
                _crossScreenPhase = CrossScreenPhase.Gaze;
                StartCrossScreenPhaseTimer(CrossScreenGazeHoldMs);
                if (justLeft) Log.Info(ScreenTag() + " 鼠标离开本屏（切到另一块屏），立即进入跨屏九视角注视（保持 "
                    + (CrossScreenGazeHoldMs / 1000) + " 秒后转入托腮/待机循环）");
                TryApplyCrossScreenGaze(true);
                return;
            }
            // 跨屏注视阶段：鼠标移动实时更新视角；托腮/待机循环阶段只记录最新视角，待循环结束再接回跨屏注视
            if (_crossScreenPhase == CrossScreenPhase.Gaze) TryApplyCrossScreenGaze(false);
        }

        /// <summary>清除跨屏注视状态（不主动改画面；由调用方继续走正常注视或待机流程）。</summary>
        private void ClearCrossScreenWatch()
        {
            _crossScreenWatching = false;
            _crossScreenGazeKey = "";
            _crossScreenPhase = CrossScreenPhase.None;
            StopCrossScreenPhaseTimer();
        }

        private void StartCrossScreenPhaseTimer(int intervalMs)
        {
            if (_crossScreenPhaseTimer == null)
            {
                _crossScreenPhaseTimer = new DispatcherTimer();
                _crossScreenPhaseTimer.Tick += (s, e) =>
                {
                    _crossScreenPhaseTimer?.Stop();
                    OnCrossScreenPhaseTick();
                };
            }
            _crossScreenPhaseTimer.Stop();
            _crossScreenPhaseTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(200, intervalMs));
            _crossScreenPhaseTimer.Start();
        }

        private void StopCrossScreenPhaseTimer()
        {
            _crossScreenPhaseTimer?.Stop();
        }

        /// <summary>跨屏闭环计时：跨屏注视保持到期 → 转入托腮注视；托腮+待机循环到期 → 接回跨屏注视。</summary>
        private void OnCrossScreenPhaseTick()
        {
            if (_disposed || _debugActive || !_crossScreenWatching || !_config.InteractEnabled) return;
            if (_listenActive) return;
            if (IsRestActionInProgress)
            {
                StartCrossScreenPhaseTimer(1000);
                return;
            }
            if (_thinkCircleActive || _iconDragActive || IsDragChainActive || IsIdleActionInProgress)
            {
                // 本屏正在环视/拖拽图标/休息动作（击掌→托腮）序列中，稍后再推进闭环节奏
                StartCrossScreenPhaseTimer(1000);
                return;
            }
            if (_crossScreenPhase == CrossScreenPhase.Gaze)
                EnterCrossScreenThinkGaze();
            else if (_crossScreenPhase == CrossScreenPhase.IdleCycle)
                ReenterCrossScreenGaze();
        }

        /// <summary>跨屏注视保持结束：接托腮注视（沿用当前九视角键），静止超时后由现有逻辑转静态主画面并启动待机动作轮播；
        /// 约 GazeIdleTimeoutMs + 15 秒后接回跨屏注视。</summary>
        private void EnterCrossScreenThinkGaze()
        {
            _crossScreenPhase = CrossScreenPhase.IdleCycle;
            _gazeTimer.Stop();
            _gazeDwellTimer.Stop();
            _imageTimer.Stop();
            _idleSwitchTimer.Stop();
            _pendingIdleAction = false;
            _idleActionIndex = -1;
            _gazeReturnIndex = -1;
            _currentIdleDef = null;
            string key = _crossScreenGazeKey ?? "";
            string clip = ResolveThinkGazeClip(key);
            if (clip.Length == 0) clip = _thinkStaticPath;
            _gaze.Schedule(GazeMode.Thinking, key);
            _gaze.CommitPending(out _, out _);
            int gazeTimeoutMs = Math.Max(500, _config.GazeIdleTimeoutMs);
            _gazeIdleTimer.Stop();
            _gazeIdleTimer.Interval = TimeSpan.FromMilliseconds(gazeTimeoutMs);
            _gazeIdleTimer.Start();
            Log.Info(ScreenTag() + " 跨屏注视保持结束，转入托腮注视 角度键=" + GazeMap.LogLabel(key)
                + "（" + (gazeTimeoutMs / 1000.0).ToString("0.#") + " 秒后恢复待机动作轮播）");
            if (clip.Length > 0)
            {
                SetBackdrop("");
                StartItem(clip, MediaKind.GazeReaction);
            }
            StartCrossScreenPhaseTimer(gazeTimeoutMs + CrossScreenIdleCycleMs);
        }

        /// <summary>托腮+待机循环结束：用期间记录的最新视角键重新接回跨屏九视角注视，并重新开始保持计时。</summary>
        private void ReenterCrossScreenGaze()
        {
            _crossScreenPhase = CrossScreenPhase.Gaze;
            PrepareCrossScreenImmediate();
            Log.Info(ScreenTag() + " 跨屏待机循环结束，接回跨屏九视角注视 视角=" + GazeMap.CrossScreenViewLabel(_crossScreenGazeKey ?? ""));
            TryApplyCrossScreenGaze(true);
            StartCrossScreenPhaseTimer(CrossScreenGazeHoldMs);
        }

        /// <summary>切屏首帧：清掉当前注视/环视/待机动作/点击动作/过渡，确保跨屏注视可以立即落画。</summary>
        private void PrepareCrossScreenImmediate()
        {
            CancelRestState();
            CancelThinkCircleFollow(false);
            ResetGazeState();
            _iconHover = false;
            _gazeTimer.Stop();
            _gazeIdleTimer.Stop();
            _gazeDwellTimer.Stop();
            _imageTimer.Stop();
            _idleSwitchTimer.Stop();
            _pendingStartupWave = false;
            _startupWaveIndex = -1;
            _startupWavePlaying = false;
            _pendingIdleAction = false;
            _idleActionIndex = -1;
            _currentIdleDef = null;
            _gazeReturnIndex = -1;
            _clickSequence.Clear();
            _clickSequenceIndex = -1;
            _clickMainPath = "";
            if (_loadingLayer >= 0)
            {
                try { ResetLayer(_layers[_loadingLayer]); } catch { }
                _loadingLayer = -1;
            }
        }

        /// <summary>把当前九视角键落到画面：正面用托腮主画面，其余走托腮注视解析（含套餐回退）；视线切换复用注视状态机与交叉淡化。</summary>
        private void TryApplyCrossScreenGaze(bool immediate = false)
        {
            if (!_crossScreenWatching || _disposed || _debugActive || !_config.InteractEnabled) return;
            if (_listenActive) return;
            if (_crossScreenPhase != CrossScreenPhase.Gaze) return;
            if (_thinkCircleActive || _gazeTransitionActive || IsDragChainActive) return;
            if (!immediate && (_pendingIdleAction || _pendingStartupWave || _loadingLayer >= 0)) return;
            if (_activeKind == MediaKind.ClickReaction && !immediate) return;
            if (_activeKind == MediaKind.Debug) return;
            string key = _crossScreenGazeKey ?? "";
            string clip = ResolveCrossScreenGazeClip(key);
            if (clip.Length == 0) clip = _thinkStaticPath;
            if (clip.Length == 0) return;
            if (string.Equals(_activeClipPath, clip, StringComparison.OrdinalIgnoreCase) && _activeKind == MediaKind.GazeReaction) return;
            _imageTimer.Stop();
            _idleSwitchTimer.Stop();
            _pendingIdleAction = false;
            _idleActionIndex = -1;
            _currentIdleDef = null;
            _gazeReturnIndex = -1;
            SetBackdrop("");
            _gaze.Schedule(GazeMode.Thinking, key);
            _gaze.CommitPending(out _, out _);
            Log.Info(ScreenTag() + " 跨屏九视角注视 视角=" + GazeMap.CrossScreenViewLabel(key)
                + " 角度键=" + GazeMap.LogLabel(key));
            StartItem(clip, MediaKind.GazeReaction);
        }
    }
}
