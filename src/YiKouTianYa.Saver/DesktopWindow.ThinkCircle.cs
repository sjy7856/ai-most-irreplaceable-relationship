#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Threading;

namespace YiKouTianYa.Saver
{
    // DesktopWindow 的「鼠标绕头部画圆 → 托腮环视」动作部分：
    // 触发后进入跟随模式，按鼠标相对头部的实时角度切换对应角度帧；鼠标停止/离开后恢复注视。
    internal sealed partial class DesktopWindow
    {
        public const string ThinkCircleActionName = "托腮环视";
        private const int ThinkCircleWindowCooldownMs = 1500;
        private const int ThinkCircleFollowEndMs = 450;
        // 帧边界滞回角：鼠标需越过当前帧扇区边界约 4° 才切到相邻帧，避免边界附近轻抖来回闪帧
        private const double ThinkCircleFrameHysteresisDeg = 4.0;

        private readonly List<string> _thinkCircleFrames = new List<string>();
        private readonly List<double> _thinkCircleAngles = new List<double>();
        // 拖拽图标注视 + 托腮环视合并后的统一方向帧表（按角度排序的唯一角度并集）
        private readonly List<double> _unifiedFollowAngles = new List<double>();
        private readonly List<string> _unifiedFollowPaths = new List<string>();
        private bool _unifiedFollowTableLoaded;
        private readonly DispatcherTimer _thinkCircleFollowEndTimer = new DispatcherTimer();
        private bool _thinkCircleFollowTimerHooked;
        private bool _thinkCircleActive;
        private bool _thinkCirclePendingMove;
        private string _thinkCirclePendingDirection = "";
        private int _thinkCircleLastMoveTick;
        private int _lastThinkCircleTriggerTick;
        private int _thinkCircleFrameIndex = -1;
        private int _thinkCirclePendingFrameIndex = -1;

        /// <summary>当前是否处于托腮环视跟随模式。</summary>
        public bool ThinkCircleActive => _thinkCircleActive;

        /// <summary>鼠标绕角色头部画圆触发托腮环视跟随（direction: +1 顺时针 / -1 逆时针；hitAngleDegrees 为命中时鼠标相对头部角度）。</summary>
        public bool TriggerThinkCircle(int direction, double hitAngleDegrees = 0.0)
        {
            if (_disposed || _debugActive || !_config.InteractEnabled) return false;
            if (_listenActive) return false;
            if (IsRestActionInProgress) return false;
            ClearCrossScreenWatch();
            if (_thinkCircleActive || _iconHover || IsDragChainActive || _gazeTransitionActive) return false;
            if (_pendingStartupWave || _pendingIdleAction) return false;
            if (_activeKind == MediaKind.ClickReaction) return false;
            if (_activeKind != MediaKind.Idle && _activeKind != MediaKind.GazeReaction) return false;
            int now = Environment.TickCount;
            if (_lastThinkCircleTriggerTick != 0
                && unchecked(now - _lastThinkCircleTriggerTick) < ThinkCircleWindowCooldownMs) return false;
            int idx = _idleActionDefs.FindIndex(d => string.Equals(d.Name, ThinkCircleActionName, StringComparison.Ordinal));
            if (idx < 0 || idx >= _idleActionSequences.Count) return false;
            var sourceFrames = _idleActionSequences[idx];
            if (sourceFrames.Count < ThinkCircleDetector.MinSamples) return false;
            EnsureUnifiedFollowTable();
            List<string> followFrames;
            List<double> followAngles;
            if (_unifiedFollowPaths.Count >= ThinkCircleDetector.MinSamples)
            {
                followFrames = _unifiedFollowPaths;
                followAngles = _unifiedFollowAngles;
            }
            else
            {
                followFrames = sourceFrames;
                followAngles = new List<double>();
                double step = 360.0 / Math.Max(1, sourceFrames.Count);
                for (int i = 0; i < sourceFrames.Count; i++) followAngles.Add(i * step);
            }
            _lastThinkCircleTriggerTick = now;
            _thinkCircleActive = true;
            _thinkCirclePendingMove = false;
            _thinkCirclePendingDirection = "";
            _thinkCircleLastMoveTick = now;
            _thinkCircleFrames.Clear();
            _thinkCircleFrames.AddRange(followFrames);
            _thinkCircleAngles.Clear();
            _thinkCircleAngles.AddRange(followAngles);
            _thinkCirclePendingFrameIndex = -1;
            _gazeIdleTimer.Stop();
            _gazeTimer.Stop();
            _gazeDwellTimer.Stop();
            _gaze.ClearPending();
            CancelGazeTransitionIfActive();
            CancelRestState();
            _stretchJitterDebt = 0;
            _actionDueTick = 0;
            _pendingIdleAction = false;
            _idleActionIndex = -1;
            _gazeReturnIndex = -1;
            _imageTimer.Stop();
            _idleSwitchTimer.Stop();
            // 正在加载注视/待机帧时直接丢弃旧加载，保证环视跟随立即起播
            if (_loadingLayer >= 0)
            {
                int staleLayer = _loadingLayer;
                _loadingLayer = -1;
                ResetLayer(_layers[staleLayer]);
            }
            EnsureThinkCircleFollowTimer();
            RestartThinkCircleFollowEndTimer();
            int n = _thinkCircleFrames.Count;
            double normalized = ((hitAngleDegrees % 360.0) + 360.0) % 360.0;
            int startIndex = MapThinkCircleFrameIndex(hitAngleDegrees, n, -1);
            _thinkCircleFrameIndex = startIndex;
            Log.Info(ScreenTag() + " 鼠标绕头部画圆，进入托腮环视跟随 dir=" + (direction < 0 ? "逆时针" : "顺时针")
                + " 起点角度=" + normalized.ToString("0") + "° 帧数=" + n);
            // 从起播帧起按顺序预取全部环视帧，避免首圈逐帧冷解码导致快速画圈滞后
            for (int i = 0; i < n; i++)
            {
                string frame = _thinkCircleFrames[(startIndex + i) % n];
                if (!IsVideoFile(frame)) ImageCache.Prefetch(frame);
            }
            StartItem(_thinkCircleFrames[startIndex], MediaKind.Idle);
            return true;
        }

        /// <summary>环视跟随期间由鼠标移动调用：按鼠标相对头部角度切换最接近的环视帧，并续期停止计时。</summary>
        public void UpdateThinkCircleFollow(double angleDegrees, double distance, int screenHeight)
        {
            if (_disposed || !_thinkCircleActive) return;
            double maxR = Math.Max(140.0, screenHeight * 0.85);
            if (distance > maxR)
            {
                CancelThinkCircleFollow(false);
                return;
            }
            _thinkCircleLastMoveTick = Environment.TickCount;
            RestartThinkCircleFollowEndTimer();
            int n = _thinkCircleFrames.Count;
            if (n == 0) return;
            int idx = MapThinkCircleFrameIndex(angleDegrees, n, _thinkCircleFrameIndex);
            _thinkCirclePendingFrameIndex = idx;
            TryStartPendingThinkCircleFrame();
        }

        /// <summary>角度→最近环视帧索引；合并帧表为不等距角度，按最近角度+滞回切帧。</summary>
        private int MapThinkCircleFrameIndex(double angleDegrees, int frameCount, int currentIndex)
        {
            if (_thinkCircleAngles.Count == frameCount && frameCount > 0)
                return ResolveUnifiedFollowIndex(angleDegrees, currentIndex, _thinkCircleAngles);
            double normalized = ((angleDegrees % 360.0) + 360.0) % 360.0;
            double step = 360.0 / frameCount;
            int idx = ((int)Math.Round(normalized / step)) % frameCount;
            if (currentIndex >= 0 && idx != currentIndex)
            {
                double curCenter = currentIndex * step;
                double diff = Math.Abs(((normalized - curCenter + 180.0) % 360.0 + 360.0) % 360.0 - 180.0);
                if (diff <= step * 0.5 + ThinkCircleFrameHysteresisDeg)
                    idx = currentIndex;
            }
            return idx;
        }

        private void InvalidateUnifiedFollowTable()
        {
            _unifiedFollowTableLoaded = false;
            _unifiedFollowAngles.Clear();
            _unifiedFollowPaths.Clear();
        }

        /// <summary>
        /// 构建「托腮环视 16 帧 @22.5°」与「拖拽图标注视 12 帧 @30°」的统一方向并集（24 个唯一角度）。
        /// 两动作此后共用同一方向帧表：无论画圆进入环视，还是拖拽图标进入拖拽注视，都在同一套帧上按角度切图。
        /// 重合角度（0/90/180/270）优先用托腮环视帧。
        /// </summary>
        private void EnsureUnifiedFollowTable()
        {
            if (_unifiedFollowTableLoaded) return;
            _unifiedFollowTableLoaded = true;
            _unifiedFollowAngles.Clear();
            _unifiedFollowPaths.Clear();
            var merged = new List<KeyValuePair<double, string>>();
            string mediaDir = ResolveMediaDir();
            try
            {
                string thinkDir = Path.Combine(mediaDir, "think_circle_seq");
                if (Directory.Exists(thinkDir))
                {
                    var files = Directory.GetFiles(thinkDir, "托腮环视_*.png", SearchOption.TopDirectoryOnly)
                        .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    int n = files.Count;
                    for (int i = 0; i < n; i++)
                    {
                        if (!IsPlanAllowedPath(files[i])) continue;
                        merged.Add(new KeyValuePair<double, string>(i * 360.0 / n, files[i]));
                    }
                }
                string dragDir = Path.Combine(mediaDir, "gaze_drag");
                if (_actions.IsInteractionEnabled(ActionManifest.InteractionDragGaze) && Directory.Exists(dragDir))
                {
                    foreach (string file in Directory.GetFiles(dragDir, "drag_*.png", SearchOption.TopDirectoryOnly))
                    {
                        if (!IsPlanAllowedPath(file)) continue;
                        string stem = Path.GetFileNameWithoutExtension(file);
                        if (stem.Length < 3) continue;
                        if (!int.TryParse(stem.Substring(stem.Length - 3), out int deg)) continue;
                        double angle = ((deg % 360) + 360) % 360;
                        bool exists = false;
                        foreach (var pair in merged)
                        {
                            if (Math.Abs(pair.Key - angle) < 0.01) { exists = true; break; }
                        }
                        if (!exists) merged.Add(new KeyValuePair<double, string>(angle, file));
                    }
                }
            }
            catch { }
            foreach (var pair in merged.OrderBy(p => p.Key))
            {
                _unifiedFollowAngles.Add(pair.Key);
                _unifiedFollowPaths.Add(pair.Value);
            }
            foreach (string path in _unifiedFollowPaths)
            {
                try { ImageCache.Prefetch(path); } catch { }
            }
        }

        /// <summary>按角度在给定有序角度表里找最近索引；currentIndex 有效时带 2° 滞回避免边界抖动。</summary>
        private static int ResolveUnifiedFollowIndex(double angleDegrees, int currentIndex, IList<double> angles)
        {
            int n = angles.Count;
            if (n == 0) return -1;
            double a = ((angleDegrees % 360.0) + 360.0) % 360.0;
            int best = 0;
            double bestDist = double.MaxValue;
            for (int i = 0; i < n; i++)
            {
                double d = Math.Abs(((a - angles[i] + 180.0) % 360.0 + 360.0) % 360.0 - 180.0);
                if (d < bestDist) { bestDist = d; best = i; }
            }
            if (currentIndex >= 0 && currentIndex < n && currentIndex != best)
            {
                double curDist = Math.Abs(((a - angles[currentIndex] + 180.0) % 360.0 + 360.0) % 360.0 - 180.0);
                if (curDist <= bestDist + 2.0) return currentIndex;
            }
            return best;
        }

        /// <summary>结束环视跟随；resumeGaze 为 true 时按最近鼠标方向恢复注视/静态画面，false 由调用方后续流程接管。</summary>
        public void CancelThinkCircleFollow(bool resumeGaze)
        {
            FinishThinkCircleFollow(resumeGaze);
        }

        /// <summary>环视帧加载完成时由 ActivateLayer 调用，继续切换跟随期间累积的最新目标帧。</summary>
        private void OnThinkCircleFrameActivated()
        {
            if (!_thinkCircleActive) return;
            if (_thinkCirclePendingFrameIndex == _thinkCircleFrameIndex)
                _thinkCirclePendingFrameIndex = -1;
            TryStartPendingThinkCircleFrame();
        }

        private void TryStartPendingThinkCircleFrame()
        {
            if (_disposed || !_thinkCircleActive || _loadingLayer >= 0) return;
            int idx = _thinkCirclePendingFrameIndex;
            if (idx < 0 || idx == _thinkCircleFrameIndex || idx >= _thinkCircleFrames.Count) return;
            _thinkCirclePendingFrameIndex = -1;
            _thinkCircleFrameIndex = idx;
            StartItem(_thinkCircleFrames[idx], MediaKind.Idle);
        }

        private void EnsureThinkCircleFollowTimer()
        {
            if (_thinkCircleFollowTimerHooked) return;
            _thinkCircleFollowTimerHooked = true;
            _thinkCircleFollowEndTimer.Tick += (s, e) =>
            {
                _thinkCircleFollowEndTimer.Stop();
                if (_disposed || !_thinkCircleActive) return;
                FinishThinkCircleFollow(true);
            };
        }

        private void RestartThinkCircleFollowEndTimer()
        {
            _thinkCircleFollowEndTimer.Stop();
            _thinkCircleFollowEndTimer.Interval = TimeSpan.FromMilliseconds(ThinkCircleFollowEndMs);
            _thinkCircleFollowEndTimer.Start();
        }

        /// <summary>环视跟随期间记录鼠标最新方向，供结束时恢复注视。</summary>
        private void StorePendingMoveForThinkCircle(string direction)
        {
            _thinkCirclePendingMove = true;
            _thinkCirclePendingDirection = direction;
            _thinkCircleLastMoveTick = Environment.TickCount;
        }

        private void FinishThinkCircleFollow(bool resumeGaze)
        {
            if (!_thinkCircleActive) return;
            _thinkCircleActive = false;
            _thinkCircleFollowEndTimer.Stop();
            bool hasPending = _thinkCirclePendingMove;
            string pendingDir = _thinkCirclePendingDirection;
            int lastMove = _thinkCircleLastMoveTick;
            _thinkCirclePendingMove = false;
            _thinkCirclePendingDirection = "";
            _thinkCirclePendingFrameIndex = -1;
            _thinkCircleFrameIndex = -1;
            _currentIdleDef = null;
            // 取消尚未完成的环视帧加载，避免结束后旧帧又覆盖回来
            if (_loadingLayer >= 0 && _thinkCircleFrames.Contains(_loadingClipPath))
            {
                int staleLayer = _loadingLayer;
                _loadingLayer = -1;
                ResetLayer(_layers[staleLayer]);
            }
            _thinkCircleFrames.Clear();
            _thinkCircleAngles.Clear();
            Log.Info(ScreenTag() + " 托腮环视跟随结束");
            if (!resumeGaze) return;
            bool recentMove = hasPending && unchecked(Environment.TickCount - lastMove) < 800;
            if (recentMove)
            {
                if (_iconHover) SetGaze(pendingDir);
                else SetThinkGaze(pendingDir);
                return;
            }
            ResetGazeState();
            if (_thinkStaticPath.Length > 0) StartItem(_thinkStaticPath, MediaKind.Idle);
            else PlayNextIdle();
        }
    }
}
