#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace YiKouTianYa.Saver
{
    // DesktopWindow 的注视/点击动作部分：区域防抖、角度素材查找与降级、点击随机动作
    internal sealed partial class DesktopWindow
    {

        /// <summary>鼠标不在桌面图标上（或离开当前屏）时：停止站立/托腮注视，恢复托腮与待机动作循环；
        /// 若该屏正在播放托腮/待机动作则不受影响继续播放。</summary>
        public void LeaveInteraction()
        {
            if (_disposed || _debugActive) return;
            if (_listenActive)
            {
                UpdateListenGazeByDirection("");
                return;
            }
            if (IsRestActionInProgress) return; // 休息动作进行中不打断
            _iconDragActive = false;
            _dragFrownActive = false;
            _restFrownActive = false;
            CancelTestStanding();
            bool wasCircle = _thinkCircleActive;
            bool wasCross = _crossScreenWatching;
            ClearCrossScreenWatch();
            CancelThinkCircleFollow(false);
            bool wasThinking = _gazeMode == GazeMode.Thinking;
            bool hadInteraction = wasCircle || wasCross || _iconHover || _gaze.HasGaze || _gaze.HasPending
                || _activeKind == MediaKind.GazeReaction || _activeKind == MediaKind.GazeTransition
                || _activeKind == MediaKind.DragFrown;
            ResetGazeState();
            _iconHover = false;
            _gazeTimer.Stop();
            _gazeIdleTimer.Stop();
            _gazeDwellTimer.Stop();
            if (!hadInteraction) return;
            if (wasCircle && _activeKind == MediaKind.Idle)
            {
                Log.Info(ScreenTag() + " 离开时结束托腮环视跟随，回到静态托腮主画面");
                _pendingIdleAction = false;
                _idleActionIndex = -1;
                _gazeReturnIndex = -1;
                _currentIdleDef = null;
                if (_thinkStaticPath.Length > 0)
                {
                    StartItem(_thinkStaticPath, MediaKind.Idle);
                    return;
                }
                PlayNextIdle();
                return;
            }
            if (_activeKind == MediaKind.GazeReaction || _activeKind == MediaKind.GazeTransition || _activeKind == MediaKind.DragFrown)
            {
                Log.Info(ScreenTag() + (wasThinking ? " 停止托腮注视并播放托腮动作" : " 离开桌面图标，停止站立注视并播放托腮动作"));
                if (TriggerNamedIdleAction(ActionNames.Think)) return;
                PlayNextIdle();
            }
            else if (_activeKind == MediaKind.Idle)
            {
                Log.Info(ScreenTag() + (wasThinking ? " 停止托腮注视，保持当前待机/托腮动作" : " 离开桌面图标，保持当前待机/托腮动作"));
                if (!IsIdleActionInProgress) ScheduleIdleActionLoop();
            }
        }

        /// <summary>非鼠标所在屏幕：结束该屏注视并回到静态托腮主画面，不播放「托腮」动作组，
        /// 避免鼠标悬浮另一屏桌面图标时旁观屏幕出现托腮动作动画。
        /// justLeft=true 表示鼠标刚从该屏切到另一块屏（主↔副）：在结束注视后触发「伸懒腰」动作组，
        /// 伸懒腰经 actions.json 的 next 接「托腮」动作组，播完恢复待机动作轮播（托腮动作轮播）。</summary>
        public void LeaveInteractionForOtherScreen(bool justLeft = false)
        {
            if (_disposed || _debugActive) return;
            if (_listenActive)
            {
                UpdateListenGazeByDirection("");
                return;
            }
            if (IsRestActionInProgress) return; // 休息动作进行中不打断
            if (_restFrownActive) return; // 图标停在角色头部期间保持皱眉，不被其他屏互动清理
            _iconDragActive = false;
            _dragFrownActive = false;
            CancelTestStanding();
            bool wasCircle = _thinkCircleActive;
            ClearCrossScreenWatch();
            CancelThinkCircleFollow(false);
            bool activeGaze = _activeKind == MediaKind.GazeReaction || _activeKind == MediaKind.GazeTransition
                || _activeKind == MediaKind.DragFrown;
            bool hadGaze = wasCircle || _iconHover || _gaze.HasGaze || _gaze.HasPending || activeGaze;
            ResetGazeState();
            _iconHover = false;
            _gazeTimer.Stop();
            _gazeIdleTimer.Stop();
            _gazeDwellTimer.Stop();
            if (justLeft)
            {
                // 丢弃在途加载帧，确保伸懒腰第一帧能立即开始（否则 PlayNextIdle 会因加载中而跳过）
                if (_loadingLayer >= 0)
                {
                    try { ResetLayer(_layers[_loadingLayer]); } catch { }
                    _loadingLayer = -1;
                }
                if (TriggerNamedIdleAction(ActionNames.Stretch))
                {
                    Log.Info(ScreenTag() + " 鼠标离开本屏（切到另一块屏），触发伸懒腰并恢复托腮动作轮播");
                    return;
                }
            }
            if (!hadGaze || (!activeGaze && !wasCircle)) return;
            Log.Info(ScreenTag() + (wasCircle ? " 其他屏幕接管互动，结束托腮环视跟随并回到静态主画面" : " 其他屏幕接管互动，结束注视并回到静态主画面"));
            _pendingIdleAction = false;
            _idleActionIndex = -1;
            _gazeReturnIndex = -1;
            _currentIdleDef = null;
            SetBackdrop("");
            if (_thinkStaticPath.Length > 0) StartItem(_thinkStaticPath, MediaKind.Idle);
            else PlayNextIdle();
        }

        private string FindStandingFrontClip()
        {
            string path = GazeAssetResolver.FindStandingFront(ResolveMediaDir());
            return path.Length > 0 && IsPlanAllowedPath(path) ? path : "";
        }

        /// <summary>是否为待机正面素材（站立定妆 / 托腮主画面）：用于正面与侧向注视切换时的交叉淡化判断。</summary>
        private bool IsFrontCharacterClip(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (_thinkStaticPath.Length > 0 && string.Equals(path, _thinkStaticPath, StringComparison.OrdinalIgnoreCase)) return true;
            string standingFront = FindStandingFrontClip();
            return standingFront.Length > 0 && string.Equals(path, standingFront, StringComparison.OrdinalIgnoreCase);
        }

        private void StartGazeTransition(GazeMode targetMode)
        {
            var frames = _gazeTransitionLibrary.FramesFor(targetMode);
            if (frames.Count == 0)
            {
                ApplyGaze();
                return;
            }
            _gaze.StartTransition(targetMode, frames);
            _gazeTimer.Stop();
            _gazeIdleTimer.Stop();
            _gazeDwellTimer.Stop();
            _imageTimer.Stop();
            string targetName = targetMode == GazeMode.Standing ? "站立注视" : "托腮注视";
            Log.Info(ScreenTag() + " 注视过渡开始→" + targetName + " frames=" + frames.Count + " target=" + GazeMap.LogLabel(_gazeState));
            StartItem(frames[0], MediaKind.GazeTransition);
        }

        private void PlayNextGazeTransition()
        {
            if (_disposed) return;
            if (!_gazeTransitionActive || _gazeMode == GazeMode.None)
            {
                _gaze.CancelTransition();
                return;
            }
            string? nextFrame = _gaze.AdvanceTransition(out bool finished);
            if (!finished && !string.IsNullOrEmpty(nextFrame))
            {
                StartItem(nextFrame!, MediaKind.GazeTransition);
                return;
            }
            string targetName = _gazeMode == GazeMode.Standing ? "站立注视" : "托腮注视";
            Log.Info(ScreenTag() + " 注视过渡结束→" + targetName + " target=" + GazeMap.LogLabel(_gazeState));
            if (!(_gazeMode == GazeMode.Standing && (_iconHover || _testStandingActive)))
            {
                _gazeIdleTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(500, _config.GazeIdleTimeoutMs));
                _gazeIdleTimer.Start();
            }
            ApplyGaze();
        }

        private void CancelGazeTransitionIfActive()
        {
            if (!_gazeTransitionActive) return;
            _gaze.CancelTransition();
        }

        private void ResetGazeState()
        {
            _gaze.Reset();
        }

        /// <summary>托腮注视素材：委托 GazeClipResolver 处理，正面格用托腮主画面。</summary>
        private string ResolveThinkGazeClip(string direction)
            => _gazeClipResolver.ResolveThinkGazeClip(direction, _thinkStaticPath);

        /// <summary>拖拽图标注视：与托腮环视共用统一方向帧表（16@22.5° + 12@30° 角度并集）；
        /// 停用或无法解析角度时回退标准托腮注视。</summary>
        private string ResolveDragGazeClip(string direction)
        {
            if (!_actions.IsInteractionEnabled(ActionManifest.InteractionDragGaze)) return ResolveThinkGazeClip(direction);
            double angle = GazeMap.AngleOfKey(direction);
            if (angle >= 0)
            {
                EnsureUnifiedFollowTable();
                int idx = ResolveUnifiedFollowIndex(angle, -1, _unifiedFollowAngles);
                if (idx >= 0 && idx < _unifiedFollowPaths.Count) return _unifiedFollowPaths[idx];
            }
            return _gazeClipResolver.ResolveDragGazeClip(direction, _thinkStaticPath);
        }

        /// <summary>拖拽皱眉：按原注视方向选「向用户半转+轻微皱眉」素材，缺图回退正面轻微皱眉图；该交互停用时返回空（保持普通注视）。</summary>
        private string ResolveDragFrownClip(string direction)
        {
            if (!_actions.IsInteractionEnabled(ActionManifest.InteractionDragFrown)) return "";
            string fallback = !string.IsNullOrEmpty(_frownMildClipPath) && File.Exists(_frownMildClipPath)
                ? _frownMildClipPath : _frownClipPath;
            return _gazeClipResolver.ResolveDragFrownClip(direction, fallback);
        }

        private string ResolveCrossScreenGazeClip(string direction)
            => _actions.IsInteractionEnabled(ActionManifest.InteractionCrossGaze)
                ? _gazeClipResolver.ResolveCrossScreenGazeClip(direction, _thinkStaticPath)
                : ResolveThinkGazeClip(direction);

        private void CancelIdleActionForHover()
        {
            if (IsRestActionInProgress) return;
            CancelRestState();
            _pendingIdleAction = false;
            _idleActionIndex = -1;
            _currentIdleDef = null;
            _pendingStartupWave = false;
            _startupWaveIndex = -1;
            _startupWavePlaying = false;
            _gazeReturnIndex = -1;
            _imageTimer.Stop();
            _idleSwitchTimer.Stop();
            _actionDueTick = 0;
            _stretchJitterDebt = 0;
            Log.Info(ScreenTag() + (_gazeMode == GazeMode.Thinking ? " 托腮注视打断待机动作，切托腮注视" : " 悬浮桌面图标打断待机动作，切站立注视"));
        }

        private string? FindGazeClip(string direction)
            => _gazeClipResolver.FindGazeClip(direction);

        /// <summary>从候选点击素材中随机选一张，并避免连续重复上一张点击动作或当前正在显示的图。</summary>
        private string PickClickFromPool(List<string> pool)
        {
            if (pool.Count == 0) return "";
            var candidates = new List<string>();
            foreach (string p in pool)
            {
                if (string.Equals(p, _activeClipPath, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(p, _lastClickClip, StringComparison.OrdinalIgnoreCase)) continue;
                candidates.Add(p);
            }
            if (candidates.Count == 0) candidates = pool;
            string pick = candidates[RandomInt(0, candidates.Count)];
            _lastClickClip = pick;
            return pick;
        }

        private string? PickClickClip()
        {
            // actions.json 指定了点击池时优先使用（排除看左右与托腮静态）
            if (_clickPoolResolved.Count > 0)
            {
                return PickClickFromPool(_clickPoolResolved);
            }
            if (_reactionClips.Count == 0) return null;
            // 点击动作使用除左右看以外的全部互动素材；左右看由光标位置专门触发
            var clickable = new List<string>();
            foreach (string p in _reactionClips)
            {
                string name = Path.GetFileNameWithoutExtension(p).ToLowerInvariant();
                if (name.Contains("left") || name.Contains("right") || name.Contains("左") || name.Contains("右"))
                    continue;
                clickable.Add(p);
            }
            var pool = clickable.Count > 0 ? clickable : _reactionClips;
            return PickClickFromPool(pool);
        }

        /// <summary>鼠标所在屏幕区域对应的站立注视角度；停留一小段时间后再生效，避免鼠标快速掠过时频繁切图闪烁。</summary>
        public void SetGaze(string direction)
        {
            if (_disposed || _debugActive || !_config.InteractEnabled) return;
            if (_listenActive)
            {
                UpdateListenGazeByDirection(direction);
                return;
            }
            if (IsRestActionInProgress) return; // 休息动作进行中不打断
            if (_iconDragActive) return;
            ClearCrossScreenWatch();
            if (!IsGazeDirection(direction)) direction = "";
            if (_thinkCircleActive)
            {
                StorePendingMoveForThinkCircle(direction);
                return;
            }
            _gazeIdleTimer.Stop();
            // 鼠标悬浮在桌面图标上时保持站立注视，不启动静止超时
            if (direction.Length > 0 && !_iconHover)
            {
                _gazeIdleTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(500, _config.GazeIdleTimeoutMs));
                _gazeIdleTimer.Start();
            }
            if (_pendingGaze == direction && _pendingGazeMode == GazeMode.Standing) return;
            ScheduleGazeCommit(GazeMode.Standing, direction);
        }

        /// <summary>非桌面图标区域的托腮注视角度（来自 16×9 格子角度键）；缺图时回退托腮/待机动作循环。</summary>
        public void SetThinkGaze(string direction)
        {
            if (_disposed || _debugActive || !_config.InteractEnabled) return;
            if (_listenActive)
            {
                UpdateListenGazeByDirection(direction);
                return;
            }
            if (IsRestActionInProgress) return; // 休息动作进行中不打断
            if (_iconDragActive) return;
            ClearCrossScreenWatch();
            if (!IsGazeDirection(direction)) direction = "";
            if (_thinkCircleActive)
            {
                StorePendingMoveForThinkCircle(direction);
                return;
            }
            _gazeIdleTimer.Stop();
            _gazeIdleTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(500, _config.GazeIdleTimeoutMs));
            _gazeIdleTimer.Start();
            if (_activeKind == MediaKind.Idle && !IsDragChainActive)
            {
                // 无桌面图标区域移动鼠标：无论是否同一角度键/是否有残留待提交状态，都直接打断托腮动作并由托腮注视接管
                _gaze.Schedule(GazeMode.Thinking, direction);
                CommitGaze(direction);
                return;
            }
            if (_pendingGaze == direction && _pendingGazeMode == GazeMode.Thinking) return;
            ScheduleGazeCommit(GazeMode.Thinking, direction);
        }

        /// <summary>安排注视提交：模式切换时至少等待 100ms 防抖，避免快速跨图标来回触发过渡。</summary>
        private void ScheduleGazeCommit(GazeMode mode, string direction)
        {
            _gaze.Schedule(mode, direction);
            _gazeTimer.Stop();
            int delay = Math.Max(10, _config.GazeDebounceMs);
            if (_gaze.Mode != GazeMode.None && _gaze.Mode != mode)
                delay = Math.Max(delay, GazeModeSwitchDebounceMs);
            _gazeTimer.Interval = TimeSpan.FromMilliseconds(delay);
            _gazeTimer.Start();
        }

        private void CommitGaze(string direction)
        {
            if (_disposed || !_config.InteractEnabled) return;
            if (!IsGazeDirection(direction)) direction = "";
            if (!_gaze.HasPending) return;
            GazeMode oldMode = _gaze.Mode;
            _gaze.CommitPending(out oldMode, out bool changed);
            GazeMode mode = _gaze.Mode;
            if (!changed && _activeKind == MediaKind.GazeReaction && !_gazeTransitionActive) return;
            bool hadGaze = oldMode != GazeMode.None;
            if (mode == GazeMode.Thinking)
                Log.Info(ScreenTag() + " 托腮注视区域=" + (direction.Length == 0 ? "面部格r2c11(正面)" : GazeMap.LogLabel(direction)));
            else
                Log.Info(ScreenTag() + " 注视区域=" + (direction.Length == 0 ? "面部格r2c11(待机正面)" : GazeMap.LogLabel(direction)));
            if (_gazeTransitionActive)
            {
                if (_gaze.TransitionTargetMode != mode)
                {
                    // 过渡中目标模式反转：截断当前方向，按最新目标重播正确过渡
                    Log.Info(ScreenTag() + " 注视过渡目标反转→" + (mode == GazeMode.Standing ? "站立注视" : "托腮注视"));
                    CancelGazeTransitionIfActive();
                    StartGazeTransition(mode);
                }
                // 过渡播放中角度变化只更新目标，播完按最新状态提交
                return;
            }
            if (hadGaze && oldMode != mode)
            {
                StartGazeTransition(mode);
                return;
            }
            ApplyGaze();
        }

        private void ApplyGaze()
        {
            if (_disposed || _loadingLayer >= 0) return;
            if (_debugActive) return;
            if (IsRestActionInProgress) return;
            if (_dragFrownActive) return;
            if (_thinkCircleActive) return;
            if (_gazeTransitionActive) return;
            if (_activeKind == MediaKind.ClickReaction) return;
            if (IsDragChainActive) return;
            string direction = _gazeState;
            string clip = "";
            if (_gazeMode == GazeMode.Thinking)
            {
                // 鼠标已悬浮桌面图标但站立注视提交尚在防抖/过渡中，不显示托腮注视图
                if (_iconHover) return;
                clip = _iconDragActive ? ResolveDragGazeClip(direction) : ResolveThinkGazeClip(direction);
                if (string.IsNullOrEmpty(clip))
                {
                    if (_activeKind == MediaKind.GazeReaction)
                    {
                        Log.Info(ScreenTag() + " 托腮注视缺图(" + GazeMap.LogLabel(direction) + ")，恢复托腮动作");
                        if (!TriggerNamedIdleAction(ActionNames.Think)) PlayNextIdle();
                    }
                    return;
                }
            }
            else if (_gazeMode == GazeMode.Standing)
            {
                // 站立注视：鼠标悬浮桌面图标，或测试动作手势命中后的临时站立注视
                if (!_iconHover && !_testStandingActive) return;
                clip = IsGazeDirection(direction) ? FindGazeClip(direction) ?? "" : FindStandingFrontClip();
                if (clip.Length == 0) return;
            }
            else return;
            if (_activeKind == MediaKind.GazeReaction)
            {
                if (string.Equals(_activeClipPath, clip, StringComparison.OrdinalIgnoreCase)) return;
                // 拖拽图标/测试站立注视时即时切换，不受驻留限制
                if (_iconDragActive || _testStandingActive) { }
                else
                {
                    // 注视图最小驻留：未满 GazeMinDwellMs 时延迟到驻留结束再切最新状态，避免快速跨图标逐格闪切
                    int elapsed = unchecked(Environment.TickCount - _gazeShownTick);
                    if (elapsed >= 0 && elapsed < GazeMinDwellMs)
                    {
                        _gazeDwellTimer.Stop();
                        _gazeDwellTimer.Interval = TimeSpan.FromMilliseconds(GazeMinDwellMs - elapsed);
                        _gazeDwellTimer.Start();
                        return;
                    }
                }
            }
            else if (_activeKind == MediaKind.Idle)
            {
                CancelIdleActionForHover();
            }
            StartItem(clip, MediaKind.GazeReaction);
        }

        /// <summary>点击桌面空白处触发微笑/招手等随机动作。</summary>
        public void TriggerClickReaction()
        {
            if (_disposed || _debugActive || !_config.InteractEnabled) return;
            if (_listenActive) return;
            if (IsRestActionInProgress) return;
            if (_restFrownActive || _iconDragActive) return; // 图标拖拽/停在角色头部期间不触发点击动作
            CancelTestStanding();
            ClearCrossScreenWatch();
            if (_loadingLayer >= 0 || _activeKind == MediaKind.ClickReaction || _thinkCircleActive) return;
            int now = Environment.TickCount;
            if (unchecked(now - _lastClickTick) < ClickCooldownMs) return;
            string? clip = PickClickClip();
            if (clip == null) return;
            _lastClickTick = now;
            Log.Info(ScreenTag() + " 点击动作 " + Path.GetFileName(clip));
            StartClickSequence(clip);
        }
    }
}
