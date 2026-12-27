#nullable enable
using System;
using System.Windows.Threading;

namespace YiKouTianYa.Saver
{
    // 休息动作：定时播放 actions.json 中的「休息」动作组（击掌 5 帧 → 咳嗽 5 帧 → 伸懒腰 14 帧）。
    // 普通待机与跨屏注视期间都会按时触发；休息动作进行期间屏蔽注视/跨屏/拖拽等交互打断，
    // 懒腰最后一帧播完后直接进入「一起听歌」（不显示静态待机主画面，也不经过待机组合）。
    internal sealed partial class DesktopWindow
    {
        private const int RestRetryDelayMs = 1000;

        private DispatcherTimer? _restTimer;
        private bool _restActionFromCrossScreen;
        /// <summary>本次休息动作正在进行（触发后到懒腰播完进入一起听歌前）：用于屏蔽交互打断并在懒腰后接一起听歌。</summary>
        private bool _restActionInProgress;
        /// <summary>休息动作（击掌→咳嗽→伸懒腰）正在进行中；注视/跨屏/拖拽/点击/环视等交互入口统一按此属性屏蔽打断。</summary>
        private bool IsRestActionInProgress => _restActionInProgress;

        /// <summary>按配置初始化休息动作定时器：关闭时不启动；动作组缺失时仅记录日志。</summary>
        private void SetupRestTimer()
        {
            if (_disposed) return;
            if (!_config.RestEnabled)
            {
                Log.Info(ScreenTag() + " 休息动作已关闭");
                return;
            }
            var def = FindIdleDef(ActionNames.Rest);
            if (def == null || def.Frames.Count == 0)
            {
                Log.Info(ScreenTag() + " 休息动作未找到动作组 name=" + ActionNames.Rest + "（检查 actions.json / 套餐素材）");
                return;
            }
            if (_restTimer == null)
            {
                _restTimer = new DispatcherTimer();
                _restTimer.Tick += (s, e) =>
                {
                    _restTimer?.Stop();
                    OnRestTimerTick();
                };
            }
            int delayMs = GetRestIntervalMs();
            _restTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
            _restTimer.Start();
            Log.Info(ScreenTag() + " 休息动作已启用：每 " + _config.RestIntervalMinutes + " 分钟播放「休息」（击掌→咳嗽→伸懒腰→待机）");
        }

        private IdleActionDef? FindIdleDef(string name)
        {
            for (int i = 0; i < _idleActionDefs.Count; i++)
            {
                if (string.Equals(_idleActionDefs[i].Name, name, StringComparison.Ordinal)) return _idleActionDefs[i];
            }
            return null;
        }

        private int GetRestIntervalMs()
        {
            int minutes = Math.Max(ConfigLimits.RestIntervalMinutesMin, Math.Min(ConfigLimits.RestIntervalMinutesMax, _config.RestIntervalMinutes));
            return minutes * 60_000;
        }

        private void ScheduleRestTimer(int delayMs)
        {
            if (_disposed || _restTimer == null) return;
            _restTimer.Stop();
            _restTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(100, delayMs));
            _restTimer.Start();
        }

        private void OnRestTimerTick()
        {
            if (_disposed || !_config.RestEnabled) return;
            if (_debugActive)
            {
                ScheduleRestTimer(RestRetryDelayMs);
                return;
            }
            if (_listenActive)
            {
                // 休息后正在听歌/共享听歌期间不重复触发休息动作
                ScheduleRestTimer(RestRetryDelayMs);
                return;
            }
            // 环视/拖拽/皱眉/加载中/启动摆手期间稍后再试，避免打断当前交互
            if (_thinkCircleActive || _iconDragActive || IsDragChainActive || _restFrownActive
                || _loadingLayer >= 0 || _pendingStartupWave)
            {
                ScheduleRestTimer(RestRetryDelayMs);
                return;
            }
            bool fromCrossScreen = _crossScreenWatching;
            if (fromCrossScreen)
            {
                // 跨屏注视：注视阶段或跨屏待机循环阶段都允许到时间直接转为休息动作
                if (_activeKind != MediaKind.Idle && _activeKind != MediaKind.GazeReaction && _activeKind != MediaKind.GazeTransition)
                {
                    ScheduleRestTimer(RestRetryDelayMs);
                    return;
                }
            }
            else
            {
                // 普通待机：只在待机画面且没有注视、图标悬浮、点击等互动时触发
                if (_activeKind != MediaKind.Idle || _gazeMode != GazeMode.None || _gaze.HasPending
                    || IsGazeDirection(_gazeState) || _gazeTransitionActive || _iconHover)
                {
                    ScheduleRestTimer(RestRetryDelayMs);
                    return;
                }
            }
            CancelRestState();
            if (fromCrossScreen) PrepareRestFromCrossScreen();
            _idleSwitchTimer.Stop();
            _restActionFromCrossScreen = fromCrossScreen;
            _restActionInProgress = true;
            if (!TriggerNamedIdleAction(ActionNames.Rest))
            {
                CancelRestState();
                Log.Info(ScreenTag() + " 休息动作触发失败：动作组不存在 name=" + ActionNames.Rest);
                ScheduleRestTimer(GetRestIntervalMs());
                return;
            }
            Log.Info(ScreenTag() + " 休息动作触发：" + ActionNames.Rest
                + (fromCrossScreen ? "（跨屏注视中到时间）" : "（待机中到时间）"));
            ScheduleRestTimer(GetRestIntervalMs());
        }

        /// <summary>取消休息动作状态（被用户注视/拖拽/环视/跨屏切换等打断时调用），避免后续静态主画面误接回跨屏注视。</summary>
        private void CancelRestState()
        {
            _restActionFromCrossScreen = false;
            _restActionInProgress = false;
        }

        /// <summary>跨屏注视→休息：清理当前跨屏注视/托腮注视/待机状态，把跨屏阶段切到待机循环，避免休息动作帧被跨屏注视覆盖。</summary>
        private void PrepareRestFromCrossScreen()
        {
            _crossScreenPhase = CrossScreenPhase.IdleCycle;
            _gazeTimer.Stop();
            _gazeIdleTimer.Stop();
            _gazeDwellTimer.Stop();
            _imageTimer.Stop();
            _idleSwitchTimer.Stop();
            ResetGazeState();
            _iconHover = false;
            _pendingStartupWave = false;
            _startupWaveIndex = -1;
            _startupWavePlaying = false;
            _pendingIdleAction = false;
            _idleActionIndex = -1;
            _currentIdleDef = null;
            _gazeReturnIndex = -1;
            _actionDueTick = 0;
            _stretchJitterDebt = 0;
            if (_loadingLayer >= 0)
            {
                try { ResetLayer(_layers[_loadingLayer]); } catch { }
                _loadingLayer = -1;
            }
            // 兜底：动作期间由 IsIdleActionInProgress 延迟跨屏闭环，正常播完会立即接回跨屏注视
            StartCrossScreenPhaseTimer(CrossScreenIdleCycleMs + 30000);
        }

        /// <summary>休息动作播完落到静态待机主画面时调用：
        /// 1) 若本次确实刚完成休息动作，直接进入「一起听歌」动作（摘下右耳→递出右耳→只戴左耳听歌，整首播完收起耳机回待机）；
        /// 2) 否则若本次来自跨屏注视则立即接回跨屏注视闭环。</summary>
        private void HandleRestActionFinishedOnStaticMain()
        {
            bool fromCross = _restActionFromCrossScreen;
            bool restFinished = _restActionInProgress;
            _restActionFromCrossScreen = false;
            _restActionInProgress = false;
            if (_disposed) return;
            if (restFinished && TryStartTogetherListenAfterRest()) return;
            if (!fromCross || !_crossScreenWatching) return;
            _idleSwitchTimer.Stop();
            Log.Info(ScreenTag() + " 休息动作完成，接回跨屏注视");
            _source.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed || !_crossScreenWatching || _crossScreenPhase != CrossScreenPhase.IdleCycle) return;
                ReenterCrossScreenGaze();
            }), DispatcherPriority.Background);
        }
    }
}
