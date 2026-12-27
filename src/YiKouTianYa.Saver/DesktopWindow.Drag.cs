#nullable enable
using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Drawing = System.Drawing;

namespace YiKouTianYa.Saver
{
    // 拖拽桌面图标到角色位置后的分区切换：起身 → 切换区域（角色平移到相邻分区）→ 坐下 → 托腮
    internal sealed partial class DesktopWindow
    {
        private double _roleAnchorX = GazeMap.AnchorX;
        private int _zoneMoveDirection = -1;
        private ScreenZone? _pendingDragTargetZone;
        private bool _dragChainActive;
        private bool _dragZoneMoveStarted;
        private bool _iconDragActive;
        private bool _dragFrownActive;
        private int _dragFaceMode; // 0=无表情，1=皱眉，2=抿嘴，3=半转轻皱眉
        private string _dragFaceClipPath = "";
        private string _dragLastThinkDirection = "";
        private bool _restFrownActive;
        // 表情命中区按画面中真实脸部位置计算（角色图像相对注视锚点偏左约 0.09、脸中心约 0.41 高度）
        private const double FaceCenterOffsetX = 0.09;
        private const double FaceCenterY = 0.41;
        private const double FaceHalfWidthNorm = 0.14;
        private const double FaceHalfHeightNorm = 0.18;
        private const double MouthCenterOffsetX = 0.085;
        private const double MouthCenterY = 0.49;
        private const double MouthHalfWidthNorm = 0.075;
        private const double MouthHalfHeightNorm = 0.055;
        // 头部/安全距离警戒区：覆盖头部轮廓但收紧范围（原 1.8 倍脸部警戒区过大，拖拽图标时几乎看不到托腮注视）
        private const double HeadGuardCenterY = 0.39;
        private const double HeadGuardHalfWidthNorm = 0.19;
        private const double HeadGuardHalfHeightNorm = 0.25;

        /// <summary>当前角色锚点（随分区切换更新），供鼠标注视角度与屏幕分区关系统一使用。</summary>
        public double CurrentAnchorX => Math.Max(0.02, Math.Min(0.98, _roleAnchorX));

        /// <summary>图标停放在角色头部/脸部导致的保持皱眉状态（直到图标被移走）。</summary>
        public bool IsRestFrownActive => _restFrownActive;

        /// <summary>拖拽连锁动作进行中时屏蔽站立注视打断。</summary>
        public bool IsDragChainActive => _dragChainActive;

        private void InitDragState()
        {
            _roleAnchorX = Math.Max(0.02, Math.Min(0.98, GazeMap.AnchorX + _actions.CharacterOffsetX));
        }

        /// <summary>判断屏幕坐标是否落在角色所在位置附近（用于拖拽图标到角色位置的命中）。</summary>
        public bool IsPointInRoleArea(int x, int y)
        {
            if (x < _bounds.Left || x >= _bounds.Right || y < _bounds.Top || y >= _bounds.Bottom) return false;
            if (_bounds.Width <= 0 || _bounds.Height <= 0) return false;
            double nx = (x - _bounds.Left) / (double)_bounds.Width;
            double anchor = CurrentAnchorX;
            return nx >= Math.Max(0.02, anchor - 0.24) && nx <= Math.Min(0.98, anchor + 0.20);
        }

        /// <summary>判断图标是否落到角色脸部区域（按实际立绘人脸中心与脸幅设定的椭圆）。</summary>
        public bool IsPointInFaceArea(int x, int y)
        {
            if (x < _bounds.Left || x >= _bounds.Right || y < _bounds.Top || y >= _bounds.Bottom) return false;
            if (_bounds.Width <= 0 || _bounds.Height <= 0) return false;
            double nx = (x - _bounds.Left) / (double)_bounds.Width;
            double ny = (y - _bounds.Top) / (double)_bounds.Height;
            double dx = (nx - (CurrentAnchorX - FaceCenterOffsetX)) / FaceHalfWidthNorm;
            double dy = (ny - FaceCenterY) / FaceHalfHeightNorm;
            return dx * dx + dy * dy <= 1.0;
        }

        /// <summary>判断图标是否落到角色嘴部区域（用于切换抿嘴表情）。</summary>
        public bool IsPointInMouthArea(int x, int y)
        {
            if (x < _bounds.Left || x >= _bounds.Right || y < _bounds.Top || y >= _bounds.Bottom) return false;
            if (_bounds.Width <= 0 || _bounds.Height <= 0) return false;
            double nx = (x - _bounds.Left) / (double)_bounds.Width;
            double ny = (y - _bounds.Top) / (double)_bounds.Height;
            double dx = (nx - (CurrentAnchorX - MouthCenterOffsetX)) / MouthHalfWidthNorm;
            double dy = (ny - MouthCenterY) / MouthHalfHeightNorm;
            return dx * dx + dy * dy <= 1.0;
        }

        /// <summary>判断图标是否进入头部/安全距离警戒区（覆盖头顶头发到下巴的整个头部，进入即轻微皱眉）。</summary>
        public bool IsPointInFaceGuardArea(int x, int y)
        {
            if (x < _bounds.Left || x >= _bounds.Right || y < _bounds.Top || y >= _bounds.Bottom) return false;
            if (_bounds.Width <= 0 || _bounds.Height <= 0) return false;
            double nx = (x - _bounds.Left) / (double)_bounds.Width;
            double ny = (y - _bounds.Top) / (double)_bounds.Height;
            double dx = (nx - (CurrentAnchorX - FaceCenterOffsetX)) / HeadGuardHalfWidthNorm;
            double dy = (ny - HeadGuardCenterY) / HeadGuardHalfHeightNorm;
            return dx * dx + dy * dy <= 1.0;
        }

        /// <summary>开始拖拽图标：清空当前注视/环视/跨屏/待机/点击状态，进入拖拽托腮注视模式。</summary>
        public void BeginIconDrag()
        {
            if (_disposed || _debugActive) return;
            if (_listenActive) return; // 听歌期间拖拽图标不打断听歌动作与音乐
            if (IsRestActionInProgress) return; // 休息动作进行中拖拽图标不打断击掌→咳嗽→懒腰
            CancelTestStanding();
            _iconDragActive = true;
            _dragFrownActive = false;
            _dragFaceMode = 0;
            _restFrownActive = false;
            _dragLastThinkDirection = "";
            PrepareIconDragImmediate();
            Log.Info(ScreenTag() + " 拖拽图标开始：切换为托腮注视");
        }

        /// <summary>拖拽图标过程中切换到托腮注视的指定方向（跳过防抖/驻留，立即切换）。</summary>
        public void SetIconDragThinkGaze(string direction)
        {
            if (_disposed || _debugActive || !_config.InteractEnabled) return;
            if (_listenActive)
            {
                UpdateListenGazeByDirection(direction);
                return;
            }
            if (IsRestActionInProgress) return;
            if (!IsGazeDirection(direction)) direction = "";
            bool wasFrown = _dragFrownActive || _dragFaceMode != 0 || _activeKind == MediaKind.DragFrown;
            _iconDragActive = true;
            _dragFrownActive = false;
            _dragFaceMode = 0;
            _dragLastThinkDirection = direction;
            if (!wasFrown && _gazeMode == GazeMode.Thinking
                && string.Equals(direction, _gazeState, StringComparison.OrdinalIgnoreCase)
                && (_activeKind == MediaKind.GazeReaction
                    || (_loadingLayer >= 0 && _loadingKind == MediaKind.GazeReaction)))
                return;
            PrepareIconDragImmediate();
            _gaze.Schedule(GazeMode.Thinking, direction);
            CommitGaze(direction);
        }

        /// <summary>拖拽图标表情分区：嘴部→抿嘴；脸部/脸部外扩 1.8 倍安全距离→在原动作方向上朝用户回转一半并轻微皱眉；离开后恢复托腮注视。</summary>
        public void SetIconDragFace(bool inFace, bool inMouth, bool inGuard, string direction)
        {
            if (_disposed || _debugActive || !_config.InteractEnabled) return;
            if (_listenActive)
            {
                UpdateListenGazeByDirection(direction);
                return;
            }
            if (IsRestActionInProgress) return;
            string clip = "";
            int mode = 0;
            if (inMouth && _actions.IsInteractionEnabled(ActionManifest.InteractionFrownExpressions)
                && !string.IsNullOrEmpty(_mouthPressClipPath) && File.Exists(_mouthPressClipPath))
            {
                clip = _mouthPressClipPath;
                mode = 2;
            }
            else if ((inGuard || inFace) && _actions.IsInteractionEnabled(ActionManifest.InteractionDragFrown))
            {
                string frownClip = ResolveDragFrownClip(direction);
                if (!string.IsNullOrEmpty(frownClip) && File.Exists(frownClip))
                {
                    clip = frownClip;
                    mode = 3;
                }
            }
            if (mode == 0)
            {
                if (_dragFrownActive || _dragFaceMode != 0 || _activeKind == MediaKind.DragFrown)
                {
                    _dragFrownActive = false;
                    _dragFaceMode = 0;
                    _dragFaceClipPath = "";
                    Log.Info(ScreenTag() + " 拖拽图标离开角色脸部/安全距离→恢复托腮注视");
                    SetIconDragThinkGaze(_dragLastThinkDirection);
                }
                return;
            }
            if (_dragFrownActive && _dragFaceMode == mode
                && string.Equals(_dragFaceClipPath, clip, StringComparison.OrdinalIgnoreCase)
                && (_activeKind == MediaKind.DragFrown
                    || (_loadingLayer >= 0 && _loadingKind == MediaKind.DragFrown)))
                return;
            _iconDragActive = true;
            _dragFrownActive = true;
            _dragFaceMode = mode;
            _dragFaceClipPath = clip;
            _dragLastThinkDirection = direction;
            PrepareIconDragImmediate();
            string tag = mode == 2 ? "抿嘴" : "半转轻微皱眉";
            string zone = mode == 2 ? "嘴部" : (inFace ? "角色脸部" : "头部/安全距离警戒区");
            Log.Info(ScreenTag() + " 拖拽图标进入" + zone + "→" + tag + " dir=" + direction + " file=" + Path.GetFileName(clip));
            StartItem(clip, MediaKind.DragFrown);
        }

        /// <summary>图标松手后停留在角色头部/脸部/嘴部：保持皱眉/抿嘴表情，不恢复注视、不启动待机，直到图标被移走。</summary>
        public void HoldRestFrown(bool inFace, bool inMouth, bool inGuard, string direction)
        {
            if (_disposed || _debugActive || !_config.InteractEnabled) return;
            if (_listenActive) return; // 听歌期间图标松手不进入皱眉保持
            if (IsRestActionInProgress) return;
            bool wasRest = _restFrownActive;
            SetIconDragFace(inFace, inMouth, inGuard, direction);
            bool holding = _dragFrownActive && _dragFaceMode != 0;
            _restFrownActive = holding;
            if (!holding) return;
            _iconDragActive = true;
            if (!wasRest)
                Log.Info(ScreenTag() + " 图标停留在角色头部→保持皱眉/抿嘴（不恢复注视）");
        }

        /// <summary>图标离开角色头部/脸部：结束保持的皱眉/抿嘴并恢复托腮注视。</summary>
        public void ReleaseRestFrown(string thinkDirection)
        {
            if (_listenActive) return;
            if (IsRestActionInProgress) return;
            if (!_restFrownActive) return;
            _restFrownActive = false;
            Log.Info(ScreenTag() + " 图标离开角色头部→结束保持皱眉，恢复托腮注视");
            EndIconDrag(thinkDirection);
        }

        /// <summary>拖拽结束：退出拖拽态并恢复到当前方向的托腮注视（不触发起身/换区链）。</summary>
        public void EndIconDrag(string thinkDirection)
        {
            if (_disposed) return;
            if (_listenActive)
            {
                UpdateListenGazeByDirection(thinkDirection);
                return;
            }
            if (IsRestActionInProgress) return;
            _restFrownActive = false;
            bool wasActive = _iconDragActive || _dragFrownActive || _dragFaceMode != 0 || _activeKind == MediaKind.DragFrown;
            if (_dragFrownActive || _dragFaceMode != 0)
            {
                string endTag = _dragFaceMode == 2 ? "抿嘴" : (_dragFaceMode == 3 ? "轻微皱眉" : "皱眉");
                _dragFrownActive = false;
                _dragFaceMode = 0;
                Log.Info(ScreenTag() + " 拖拽图标结束→结束" + endTag);
            }
            if (!wasActive)
            {
                _iconDragActive = false;
                return;
            }
            _dragFrownActive = false;
            _dragFaceMode = 0;
            if (!IsGazeDirection(thinkDirection)) thinkDirection = "";
            SetIconDragThinkGaze(thinkDirection);
            _iconDragActive = false;
            if (_gazeMode == GazeMode.Thinking)
            {
                _gazeIdleTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(500, _config.GazeIdleTimeoutMs));
                _gazeIdleTimer.Start();
            }
            Log.Info(ScreenTag() + " 拖拽图标结束，恢复托腮注视");
        }

        /// <summary>拖拽离开角色所在屏幕或异常取消：清掉拖拽/皱眉状态，不改当前画面。</summary>
        public void ClearIconDrag()
        {
            if (_listenActive) return; // 听歌期间清除拖拽不改变听歌画面与音乐
            if (IsRestActionInProgress) return;
            bool wasActive = _iconDragActive || _dragFrownActive || _dragFaceMode != 0 || _activeKind == MediaKind.DragFrown;
            _iconDragActive = false;
            _dragFrownActive = false;
            _dragFaceMode = 0;
            _restFrownActive = false;
            if (wasActive) Log.Info(ScreenTag() + " 拖拽图标离开角色屏，清除拖拽/表情状态");
        }

        /// <summary>拖拽即时切换用：清掉当前注视/环视/跨屏/待机/点击/在途加载，确保拖拽帧立刻落画。</summary>
        private void PrepareIconDragImmediate()
        {
            CancelThinkCircleFollow(false);
            CancelGazeTransitionIfActive();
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
            if (_activeKind == MediaKind.ClickReaction) _activeKind = MediaKind.Idle;
            if (_loadingLayer >= 0)
            {
                try { ResetLayer(_layers[_loadingLayer]); } catch { }
                _loadingLayer = -1;
            }
        }

        /// <summary>按屏幕 x 坐标判断所在分区。</summary>
        public ScreenZone ClassifyScreenX(int screenX)
        {
            double nx = _bounds.Width > 0 ? (screenX - _bounds.Left) / (double)_bounds.Width : 0;
            return ScreenInteraction.Classify(nx, _actions.ScreenLayout);
        }

        /// <summary>拖拽图标松手在角色位置时触发：起身 → 相邻分区移动 → 坐下 → 托腮。</summary>
        public void TriggerDragZoneSwitch(ScreenZone sourceZone)
        {
            if (_disposed || _debugActive) return;
            if (_listenActive) return;
            if (IsRestActionInProgress) return;
            if (!_actions.DragZoneSwitch)
            {
                Log.Info(ScreenTag() + " 左中右位置切换已关闭（dragZoneSwitch=false），忽略拖拽换区");
                return;
            }
            if (_activeKind == MediaKind.ClickReaction) return;
            if (_dragChainActive) return;
            ScreenZone current = ScreenInteraction.Classify(CurrentAnchorX, _actions.ScreenLayout);
            ScreenZone next = NextAdjacentZone(current);
            _pendingDragTargetZone = next;
            _dragChainActive = true;
            _dragZoneMoveStarted = false;
            _iconHover = false;
            ResetGazeState();
            _gazeTimer.Stop();
            _gazeIdleTimer.Stop();
            _gazeDwellTimer.Stop();
            _idleSwitchTimer.Stop();
            Log.Info(ScreenTag() + " 拖拽图标命中角色：源区=" + ScreenInteraction.ZoneName(sourceZone)
                + " 当前区=" + ScreenInteraction.ZoneName(current)
                + " 目标相邻区=" + ScreenInteraction.ZoneName(next));
            if (!TriggerNamedIdleAction("起身"))
            {
                Log.Info(ScreenTag() + " 未找到「起身」动作组，直接切换分区");
                StartZoneMoveAnimation(next, 800);
                _pendingDragTargetZone = null;
                _dragChainActive = false;
                if (!TriggerNamedIdleAction(ActionNames.Think)) PlayNextIdle();
            }
        }

        /// <summary>动作帧显示时推进拖拽连锁：进入「切换区域」首帧时启动角色水平平移动画，落到托腮主画面后解除抑制。</summary>
        private void HandleIdleFrameForDragChain(string clipPath)
        {
            if (_dragChainActive && IsIdleStaticFrame(clipPath))
            {
                _dragChainActive = false;
                _dragZoneMoveStarted = false;
            }
            if (!_pendingDragTargetZone.HasValue || _dragZoneMoveStarted) return;
            var def = _currentIdleDef;
            if (def == null || !string.Equals(def.Name, "切换区域", StringComparison.Ordinal)) return;
            if (!ContainsPath(def.Frames, clipPath)) return;
            ScreenZone target = _pendingDragTargetZone.Value;
            _dragZoneMoveStarted = true;
            int duration = def.DurationMs > 0 ? def.DurationMs : 2000;
            StartZoneMoveAnimation(target, duration);
            _pendingDragTargetZone = null;
        }

        private ScreenZone NextAdjacentZone(ScreenZone current)
        {
            bool threeZone = !string.Equals(_actions.ScreenLayout.Mode, "left-right", StringComparison.OrdinalIgnoreCase);
            if (!threeZone)
                return current == ScreenZone.Right ? ScreenZone.Left : ScreenZone.Right;
            if (_zoneMoveDirection < 0)
            {
                if (current == ScreenZone.Left) { _zoneMoveDirection = 1; return ScreenZone.Center; }
                if (current == ScreenZone.Center) return ScreenZone.Left;
                return ScreenZone.Center;
            }
            if (current == ScreenZone.Right) { _zoneMoveDirection = -1; return ScreenZone.Center; }
            if (current == ScreenZone.Center) return ScreenZone.Right;
            return ScreenZone.Center;
        }

        private double AnchorXForZone(ScreenZone zone)
        {
            double right = Math.Max(0.30, Math.Min(0.95, GazeMap.AnchorX + _actions.CharacterOffsetX));
            const double step = 0.23;
            if (zone == ScreenZone.Center) return Math.Max(0.20, right - step);
            if (zone == ScreenZone.Left) return Math.Max(0.18, right - step * 2);
            return right;
        }

        private void StartZoneMoveAnimation(ScreenZone targetZone, int durationMs)
        {
            double targetAnchor = AnchorXForZone(targetZone);
            double fromShift = (_roleAnchorX - GazeMap.AnchorX) * _bounds.Width;
            double toShift = (targetAnchor - GazeMap.AnchorX) * _bounds.Width;
            _characterShift.BeginAnimation(TranslateTransform.XProperty, null);
            _characterShift.X = fromShift;
            if (durationMs > 0 && Math.Abs(toShift - fromShift) > 0.5)
            {
                var anim = new DoubleAnimation(fromShift, toShift, TimeSpan.FromMilliseconds(durationMs))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
                };
                _characterShift.BeginAnimation(TranslateTransform.XProperty, anim);
            }
            else
            {
                _characterShift.X = toShift;
            }
            _roleAnchorX = targetAnchor;
            Log.Info(ScreenTag() + " 角色切换分区 → " + ScreenInteraction.ZoneName(targetZone)
                + " anchorX=" + targetAnchor.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                + " duration=" + durationMs + "ms");
        }
    }
}
