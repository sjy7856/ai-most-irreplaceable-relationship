#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Threading;

namespace YiKouTianYa.Saver
{
    // 听歌动作分为两个独立动作：
    // 1) 单人听歌：随机待机动作，与托腮、待机组合、伸懒腰一起随机轮播。拿出耳机→戴双耳→双耳听歌（播放整首完整双声道音乐，
    //    用户只听到常规「听歌音量」的 20% 轻微漏音；等待期间在 05 正面与 3 张闭眼变体之间轮换）→整首播完后睁眼→回待机。
    // 2) 一起听歌：休息动作结束落到待机主画面后直接进入（不再判断主屏鼠标活动）：摘下右耳耳机→递出右耳耳机
    //    （从递出帧起播放 listen_right_only.wav：左声道静音、右声道为原曲右声道，按常规「听歌音量」正常播放）→放下右手→
    //    只戴左耳听歌直到整首播完（等待期间在 05 正面与 3 张闭眼变体之间轮换）→收起左耳耳机→回待机。
    //    只戴左耳等待期间鼠标在角色所在屏移动/拖拽图标时，按鼠标方向切换 7 张听歌注视帧
    //    （左上/正左/左下/正上/右上/正右/右下，其余方向回当前听歌等待帧/变体），音乐与等待流程不中断。
    internal sealed partial class DesktopWindow
    {
        /// <summary>单人听歌阶段用户听到的轻微漏音比例（相对常规设置的听歌音量）；完整双声道。</summary>
        private const double ListenLeakFactor = 0.20;
        private const string ListenMusicFullFile = "listen_full.wav";
        private const string ListenMusicRightOnlyFile = "listen_right_only.wav";
        /// <summary>听歌等待帧期间表情变体的轮换间隔（毫秒）。</summary>
        private const int ListenVariantIntervalMs = 2600;
        // 0-3 拿出/依次戴左右耳；4 双耳听歌（起播整首双声道并保持到播完）；5 睁眼后结束
        private static readonly int[] SoloListenFrameHoldMs = { 520, 460, 560, 560, 0, 520 };
        private const int SoloListenMusicStartIndex = 4; // 单人听歌_05_双耳听歌
        private const int SoloListenWaitMusicIndex = 4;  // 保持双耳听歌直到整首播完

        // 0 摘下右耳；1 递出右耳耳机；2 右手向前递出耳机（此帧起播右声道正常音量）；3 递出后放下右手；4 只戴左耳听歌（保持到整首播完）；5 收起耳机
        private static readonly int[] TogetherListenFrameHoldMs = { 600, 680, 800, 600, 0, 640 };
        private const int TogetherListenMusicStartIndex = 2; // 一起听歌_03_右手递出耳机
        private const int TogetherListenWaitMusicIndex = 4;  // 一起听歌_05_只戴左耳听歌

        private enum ListenMode
        {
            None = 0,
            Solo = 1,
            Together = 2
        }

        private DispatcherTimer? _listenTimer;
        private bool _listenActive;
        private ListenMode _listenMode = ListenMode.None;
        private bool _listenMusicStarted;
        private bool _listenMusicEnded;
        private bool _listenEnding;
        private int _listenFrameIndex = -1;
        private int _listenSessionToken;
        private string[] _listenFramePaths = Array.Empty<string>();
        private int[] _listenFrameHolds = Array.Empty<int>();
        private int _listenMusicStartIndex = -1;
        private int _listenWaitMusicIndex = -1;
        private double _listenMusicDurationSec;
        private MediaPlayer? _listenPlayer;
        private DispatcherTimer? _listenFallbackTimer;
        /// <summary>当前一起听歌注视方向键（空=当前听歌等待帧/变体）。</summary>
        private string _listenGazeKey = "";
        private string[] _listenVariantPaths = Array.Empty<string>();
        private int _listenVariantStep;
        private DispatcherTimer? _listenVariantTimer;

        public bool ListenActive => _listenActive;

        private double GetListenUserVolume()
        {
            int pct = Math.Max(ConfigLimits.MusicUserVolumeMin, Math.Min(ConfigLimits.MusicUserVolumeMax, _config.MusicUserVolumePercent));
            return pct / 100.0;
        }

        private double GetListenLeakVolume() => GetListenUserVolume() * ListenLeakFactor;

        private string ListenModeName => _listenMode == ListenMode.Solo ? ActionNames.SoloListen : (_listenMode == ListenMode.Together ? ActionNames.TogetherListen : "听歌");

        private bool TryResolveListenFrames(string mediaDir, string[] relFiles, out string[] frames)
        {
            frames = new string[relFiles.Length];
            for (int i = 0; i < relFiles.Length; i++)
            {
                string full = Path.Combine(mediaDir, relFiles[i].Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(full))
                {
                    Log.Info(ScreenTag() + " 听歌动作跳过：缺少动作帧 " + relFiles[i]);
                    frames = Array.Empty<string>();
                    return false;
                }
                frames[i] = full;
            }
            return true;
        }

        /// <summary>可选听歌变体帧：缺失或当前套餐不允许时跳过，不影响听歌动作本体。</summary>
        private string[] ResolveOptionalListenVariantFrames(string mediaDir, string[] relFiles)
        {
            var list = new List<string>();
            foreach (string rel in relFiles)
            {
                string full = Path.Combine(mediaDir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(full) && IsPlanAllowedPath(full)) list.Add(full);
            }
            return list.ToArray();
        }

        /// <summary>休息动作播完落到待机主画面时调用：直接进入「一起听歌」分支（不再判断主屏鼠标活动）。
        /// 素材或音乐缺失时记录日志并返回 false，由调用方继续原有跨屏/待机流程。</summary>
        private bool TryStartTogetherListenAfterRest()
        {
            if (_disposed || _listenActive) return false;
            string mediaDir = ResolveMediaDir();
            string rightOnlyPath = Path.Combine(mediaDir, "audio", ListenMusicRightOnlyFile);
            if (!File.Exists(rightOnlyPath))
            {
                Log.Info(ScreenTag() + " 一起听歌动作跳过：缺少音乐素材 " + ListenMusicRightOnlyFile);
                return false;
            }
            string[] frames;
            if (!TryResolveListenFrames(mediaDir, ListenAssets.TogetherFrames, out frames)) return false;
            int pct = Math.Max(ConfigLimits.MusicUserVolumeMin, Math.Min(ConfigLimits.MusicUserVolumeMax, _config.MusicUserVolumePercent));
            Log.Info(ScreenTag() + " 休息完成，直接进入「一起听歌」：递出右耳耳机后仅右声道按用户设定正常音量播放（"
                + pct + "%，左声道静音），整首播完一遍后收起耳机回待机");
            StartListenSession(ListenMode.Together, frames, TogetherListenFrameHoldMs, rightOnlyPath,
                GetListenUserVolume(), TogetherListenMusicStartIndex, TogetherListenWaitMusicIndex);
            return true;
        }

        /// <summary>随机待机动作选中「单人听歌」时调用：按完整整首音乐播放（双声道轻微漏音），播完后睁眼回待机。</summary>
        private bool TryStartSoloListenFromRandomAction()
        {
            if (_disposed || _listenActive) return false;
            string mediaDir = ResolveMediaDir();
            string fullPath = Path.Combine(mediaDir, "audio", ListenMusicFullFile);
            if (!File.Exists(fullPath))
            {
                Log.Info(ScreenTag() + " 单人听歌动作跳过：缺少音乐素材 " + ListenMusicFullFile);
                return false;
            }
            string[] frames;
            if (!TryResolveListenFrames(mediaDir, ListenAssets.SoloFrames, out frames)) return false;
            int pct = Math.Max(ConfigLimits.MusicUserVolumeMin, Math.Min(ConfigLimits.MusicUserVolumeMax, _config.MusicUserVolumePercent));
            double leak = GetListenLeakVolume();
            Log.Info(ScreenTag() + " 随机待机动作选中「单人听歌」：戴双耳后完整播放整首双声道音乐，用户仅听到轻微漏音（"
                + pct + "%×" + (int)(ListenLeakFactor * 100) + "%，实际输出=" + (leak * 100).ToString("0.#") + "%）");
            StartListenSession(ListenMode.Solo, frames, SoloListenFrameHoldMs, fullPath,
                leak, SoloListenMusicStartIndex, SoloListenWaitMusicIndex);
            return true;
        }

        private void StartListenSession(ListenMode mode, string[] framePaths, int[] frameHolds, string musicPath,
            double initialVolume, int musicStartIndex, int waitMusicIndex)
        {
            _listenActive = true;
            _listenMode = mode;
            _listenEnding = false;
            _listenMusicStarted = false;
            _listenMusicEnded = false;
            _listenFrameIndex = -1;
            _listenGazeKey = "";
            StopListenVariantTimer();
            _listenVariantStep = 0;
            _listenVariantPaths = ResolveOptionalListenVariantFrames(ResolveMediaDir(),
                mode == ListenMode.Solo ? ListenAssets.SoloVariants : ListenAssets.TogetherVariants);
            _listenFramePaths = framePaths;
            _listenFrameHolds = frameHolds;
            _listenMusicStartIndex = musicStartIndex;
            _listenWaitMusicIndex = waitMusicIndex;
            int session = ++_listenSessionToken;

            ClearCrossScreenWatch();
            CancelRestState();
            StopIdleActivityForListen();
            InitializeListenMusic(musicPath, initialVolume);
            ShowListenFrame(session, 0);
        }

        /// <summary>停止待机/注视计时与动作状态，避免听歌期间被随机切换、注视或跨屏闭环覆盖。</summary>
        private void StopIdleActivityForListen()
        {
            _imageTimer.Stop();
            _gazeTimer.Stop();
            _gazeIdleTimer.Stop();
            _gazeDwellTimer.Stop();
            _idleSwitchTimer.Stop();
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
            _clickSequence.Clear();
            _clickSequenceIndex = -1;
            _clickMainPath = "";
            ResetGazeState();
            if (_loadingLayer >= 0)
            {
                try { ResetLayer(_layers[_loadingLayer]); } catch { }
                _loadingLayer = -1;
            }
        }

        private void ShowListenFrame(int session, int index)
        {
            if (_disposed || !_listenActive || session != _listenSessionToken) return;
            if (index < 0 || index >= _listenFramePaths.Length) return;
            _listenFrameIndex = index;
            _listenGazeKey = "";
            string path = _listenFramePaths[index];
            try { _listenTimer?.Stop(); } catch { }
            StartItem(path, MediaKind.Idle);
            Log.Info(ScreenTag() + " " + ListenModeName + "动作帧 " + (index + 1) + "/" + _listenFramePaths.Length
                + " file=" + Path.GetFileName(path)
                + (index == _listenWaitMusicIndex ? "（保持等待整首播完）" : ""));
            if (index == _listenWaitMusicIndex && _listenMusicEnded) BeginListenWrapUp(session);
        }

        private void EnsureListenTimer()
        {
            if (_listenTimer != null) return;
            _listenTimer = new DispatcherTimer();
            _listenTimer.Tick += (s, e) =>
            {
                try { _listenTimer?.Stop(); } catch { }
                OnListenTimerTick();
            };
        }

        private void OnListenTimerTick()
        {
            if (_disposed || !_listenActive) return;
            int next = _listenFrameIndex + 1;
            if (next >= _listenFramePaths.Length)
            {
                FinishListenAction();
                return;
            }
            ShowListenFrame(_listenSessionToken, next);
        }

        /// <summary>一起听歌等待帧（05 只戴左耳听歌/听歌变体）期间按鼠标方向切换 7 张听歌注视帧；
        /// 方向不在 7 档内（或素材缺失）时回退当前听歌等待帧/变体。只切换画面，不改音乐播放与整首播完收尾流程。</summary>
        private void UpdateListenGazeByDirection(string direction)
        {
            if (_disposed || !_listenActive || _listenMode != ListenMode.Together || _listenEnding) return;
            if (_listenFrameIndex != _listenWaitMusicIndex) return;
            string key = MapTogetherListenGazeKey(direction);
            string relative = TogetherListenGazeRelativeFile(key);
            string path = CurrentListenWaitDisplayPath();
            if (relative.Length > 0)
            {
                string candidate = Path.Combine(ResolveMediaDir(), relative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(candidate) && IsPlanAllowedPath(candidate)) path = candidate;
                else key = "";
            }
            if (string.Equals(key, _listenGazeKey, StringComparison.OrdinalIgnoreCase)) return;
            _listenGazeKey = key;
            if (key.Length == 0) path = CurrentListenWaitDisplayPath();
            Log.Info(ScreenTag() + " 一起听歌注视 方向=" + TogetherListenGazeLabel(key) + " file=" + Path.GetFileName(path));
            StartItem(path, MediaKind.Idle);
        }

        /// <summary>鼠标方向角度键量化到 7 个听歌注视方向（a11 左上/a09 正左/a07 左下/a13 正上/a15 右上/a01 正右/a03 右下），正下附近回退当前听歌等待帧。</summary>
        private static string MapTogetherListenGazeKey(string direction)
        {
            if (string.IsNullOrEmpty(direction)) return "";
            double angle = GazeMap.AngleOfKey(direction);
            if (angle < 0) return "";
            angle %= 360.0;
            if (angle >= 337.5 || angle < 22.5) return "a01";
            if (angle >= 22.5 && angle < 67.5) return "a03";
            if (angle >= 112.5 && angle < 157.5) return "a07";
            if (angle >= 157.5 && angle < 202.5) return "a09";
            if (angle >= 202.5 && angle < 247.5) return "a11";
            if (angle >= 247.5 && angle < 292.5) return "a13";
            if (angle >= 292.5 && angle < 337.5) return "a15";
            return "";
        }

        private static string TogetherListenGazeRelativeFile(string key)
        {
            switch (key)
            {
                case "a11": return ListenAssets.GazeFiles[0];
                case "a09": return ListenAssets.GazeFiles[1];
                case "a07": return ListenAssets.GazeFiles[2];
                case "a13": return ListenAssets.GazeFiles[3];
                case "a15": return ListenAssets.GazeFiles[4];
                case "a01": return ListenAssets.GazeFiles[5];
                case "a03": return ListenAssets.GazeFiles[6];
                default: return "";
            }
        }

        private static string TogetherListenGazeLabel(string key)
        {
            switch (key)
            {
                case "a11": return "左上";
                case "a09": return "正左";
                case "a07": return "左下";
                case "a13": return "正上";
                case "a15": return "右上";
                case "a01": return "正右";
                case "a03": return "右下";
                default: return "正面";
            }
        }

        /// <summary>进入听歌等待帧后启动变体轮换：05 正面 → 05a → 05b → 05c → 05 正面循环；一起听歌有注视方向时优先显示注视帧。</summary>
        private void StartListenVariantTimer(int session)
        {
            StopListenVariantTimer();
            if (_listenVariantPaths.Length == 0) return;
            _listenVariantStep = 0;
            try
            {
                _listenVariantTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ListenVariantIntervalMs) };
                _listenVariantTimer.Tick += (s, e) =>
                {
                    if (_disposed || !_listenActive || session != _listenSessionToken || _listenEnding
                        || _listenFrameIndex != _listenWaitMusicIndex)
                    {
                        StopListenVariantTimer();
                        return;
                    }
                    _listenVariantStep = (_listenVariantStep + 1) % (_listenVariantPaths.Length + 1);
                    if (_listenMode == ListenMode.Together && _listenGazeKey.Length > 0) return;
                    ShowListenWaitDisplay();
                };
                _listenVariantTimer.Start();
            }
            catch { }
        }

        private void StopListenVariantTimer()
        {
            try { _listenVariantTimer?.Stop(); } catch { }
            _listenVariantTimer = null;
        }

        private string CurrentListenWaitDisplayPath()
        {
            if (_listenVariantStep > 0 && _listenVariantStep <= _listenVariantPaths.Length)
                return _listenVariantPaths[_listenVariantStep - 1];
            return _listenFramePaths[_listenWaitMusicIndex];
        }

        private void ShowListenWaitDisplay()
        {
            if (_disposed || !_listenActive || _listenEnding || _listenFrameIndex != _listenWaitMusicIndex) return;
            string path = CurrentListenWaitDisplayPath();
            StartItem(path, MediaKind.Idle);
            Log.Info(ScreenTag() + " " + ListenModeName + "听歌变体 显示=" + Path.GetFileName(path));
        }

        /// <summary>动作帧实际落到画面时调用（ActivateLayer）：按配置起播音乐并在等待帧保持，保证声画同步。</summary>
        private void OnListenFrameActivated(string clipPath)
        {
            if (!_listenActive) return;
            int idx = -1;
            for (int i = 0; i < _listenFramePaths.Length; i++)
            {
                if (string.Equals(_listenFramePaths[i], clipPath, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            }
            if (idx < 0) return;
            if (idx == _listenMusicStartIndex) StartListenMusic();
            if (idx == _listenWaitMusicIndex)
            {
                try { _listenTimer?.Stop(); } catch { }
                if (!_listenMusicEnded && _listenVariantPaths.Length > 0) StartListenVariantTimer(_listenSessionToken);
                if (_listenMusicEnded) BeginListenWrapUp(_listenSessionToken);
                return;
            }
            // 画面真正激活后再开始计停留时长，避免解码耗时导致帧被跳过
            int hold = idx < _listenFrameHolds.Length ? _listenFrameHolds[idx] : 600;
            if (hold <= 0) hold = 600;
            EnsureListenTimer();
            try
            {
                _listenTimer!.Stop();
                _listenTimer.Interval = TimeSpan.FromMilliseconds(hold);
                _listenTimer.Start();
            }
            catch { }
        }

        private void InitializeListenMusic(string musicPath, double initialVolume)
        {
            StopListenMusic();
            try
            {
                _listenMusicDurationSec = ReadWavDurationSeconds(musicPath);
                var player = new MediaPlayer
                {
                    Volume = Math.Max(0.0, Math.Min(1.0, initialVolume))
                };
                player.MediaEnded += OnListenMusicEnded;
                player.MediaFailed += OnListenMusicFailed;
                player.Open(new Uri(musicPath, UriKind.Absolute));
                _listenPlayer = player;
            }
            catch (Exception ex)
            {
                Log.Error(ScreenTag() + " 初始化" + ListenModeName + "音乐失败", ex);
                HandleListenMusicFailure("初始化异常");
            }
        }

        private void StartListenMusic()
        {
            if (!_listenActive || _listenMusicStarted) return;
            if (_listenPlayer == null)
            {
                HandleListenMusicFailure("播放器未初始化");
                return;
            }
            try
            {
                _listenMusicStarted = true;
                _listenPlayer.Position = TimeSpan.Zero;
                _listenPlayer.Play();
                StartListenFallbackTimer();
                int pct = Math.Max(ConfigLimits.MusicUserVolumeMin, Math.Min(ConfigLimits.MusicUserVolumeMax, _config.MusicUserVolumePercent));
                if (_listenMode == ListenMode.Solo)
                {
                    double leak = GetListenLeakVolume();
                    Log.Info(ScreenTag() + " 开始播放单人听歌音乐：完整双声道轻微漏音，用户设定音量=" + pct
                        + "% 实际输出=" + (leak * 100).ToString("0.#") + "%");
                }
                else
                {
                    double userVol = GetListenUserVolume();
                    Log.Info(ScreenTag() + " 开始播放一起听歌音乐：仅右声道按用户设定正常音量=" + (userVol * 100).ToString("0.#")
                        + "%（左声道静音）");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ScreenTag() + " 播放" + ListenModeName + "音乐失败", ex);
                HandleListenMusicFailure("起播异常");
            }
        }

        private void StartListenFallbackTimer()
        {
            StopListenFallbackTimer();
            if (_listenMusicDurationSec <= 0) return;
            try
            {
                _listenFallbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_listenMusicDurationSec + 1.5) };
                _listenFallbackTimer.Tick += (s, e) =>
                {
                    StopListenFallbackTimer();
                    if (_disposed || !_listenActive || _listenMusicEnded) return;
                    Log.Info(ScreenTag() + ListenModeName + "音乐兜底计时到点（MediaEnded 未触发）");
                    _listenMusicEnded = true;
                    if (_listenFrameIndex >= _listenWaitMusicIndex) BeginListenWrapUp(_listenSessionToken);
                };
                _listenFallbackTimer.Start();
            }
            catch { }
        }

        private void StopListenFallbackTimer()
        {
            try { _listenFallbackTimer?.Stop(); } catch { }
            _listenFallbackTimer = null;
        }

        private void OnListenMusicEnded(object? sender, EventArgs e)
        {
            if (_disposed || !_listenActive || _listenMusicEnded) return;
            _listenMusicEnded = true;
            StopListenFallbackTimer();
            Log.Info(ScreenTag() + ListenModeName + "音乐整首播放完毕");
            if (_listenFrameIndex >= _listenWaitMusicIndex) BeginListenWrapUp(_listenSessionToken);
        }

        private void OnListenMusicFailed(object? sender, ExceptionEventArgs e)
        {
            HandleListenMusicFailure(e.ErrorException?.Message ?? "MediaFailed");
        }

        private void HandleListenMusicFailure(string reason)
        {
            if (_disposed || !_listenActive || _listenMusicEnded) return;
            _listenMusicEnded = true;
            Log.Error(ScreenTag() + ListenModeName + "音乐播放失败：" + reason);
            if (_listenFrameIndex >= _listenWaitMusicIndex) BeginListenWrapUp(_listenSessionToken);
        }

        /// <summary>整首播完（或音乐失败）：从等待帧进入收尾帧（单人听歌→睁眼；一起听歌→摘下左耳耳机），随后回待机主画面。</summary>
        private void BeginListenWrapUp(int session)
        {
            if (_disposed || !_listenActive || session != _listenSessionToken || _listenEnding) return;
            _listenEnding = true;
            try { _listenTimer?.Stop(); } catch { }
            StopListenVariantTimer();
            StopListenMusic();
            int next = _listenWaitMusicIndex + 1;
            if (next >= _listenFramePaths.Length)
            {
                FinishListenAction();
                return;
            }
            Log.Info(ScreenTag() + " " + ListenModeName + "整首播完，进入收尾帧");
            ShowListenFrame(session, next);
        }

        private void FinishListenAction()
        {
            if (!_listenActive) return;
            string modeName = ListenModeName;
            _listenActive = false;
            _listenMode = ListenMode.None;
            _listenEnding = false;
            _listenSessionToken++;
            try { _listenTimer?.Stop(); } catch { }
            StopListenVariantTimer();
            _listenVariantStep = 0;
            _listenVariantPaths = Array.Empty<string>();
            StopListenMusic();
            Log.Info(ScreenTag() + " " + modeName + "动作结束，恢复待机");
            _idleSwitchTimer.Stop();
            if (_thinkStaticPath.Length > 0) StartItem(_thinkStaticPath, MediaKind.Idle);
            else PlayNextIdle();
        }

        private void AbortListenAction(string reason)
        {
            if (!_listenActive) return;
            string modeName = ListenModeName;
            _listenActive = false;
            _listenEnding = false;
            _listenMusicStarted = false;
            _listenMode = ListenMode.None;
            _listenSessionToken++;
            try { _listenTimer?.Stop(); } catch { }
            StopListenVariantTimer();
            _listenVariantStep = 0;
            _listenVariantPaths = Array.Empty<string>();
            StopListenMusic();
            Log.Info(ScreenTag() + " " + modeName + "动作中断：" + reason);
        }

        private void StopListenMusic()
        {
            StopListenFallbackTimer();
            try { _listenPlayer?.Stop(); _listenPlayer?.Close(); } catch { }
            _listenPlayer = null;
        }

        /// <summary>读取 WAV 头计算音频时长（秒），用于 MediaPlayer.MediaEnded 未触发时的兜底计时。</summary>
        private static double ReadWavDurationSeconds(string path)
        {
            try
            {
                using (var fs = File.OpenRead(path))
                using (var br = new BinaryReader(fs))
                {
                    if (fs.Length < 44) return 0;
                    br.ReadBytes(4); // RIFF
                    br.ReadInt32();  // size
                    br.ReadBytes(4); // WAVE
                    int byteRate = 0;
                    while (fs.Position + 8 <= fs.Length)
                    {
                        string id = System.Text.Encoding.ASCII.GetString(br.ReadBytes(4));
                        int size = br.ReadInt32();
                        long dataStart = fs.Position;
                        long next = dataStart + size + (size & 1);
                        if (id == "fmt " && size >= 16)
                        {
                            br.ReadInt16(); // format
                            br.ReadInt16(); // channels
                            br.ReadInt32(); // sampleRate
                            byteRate = br.ReadInt32();
                        }
                        else if (id == "data" && byteRate > 0)
                        {
                            return size / (double)byteRate;
                        }
                        if (next <= dataStart || next > fs.Length) break;
                        fs.Position = next;
                    }
                }
            }
            catch { }
            return 0;
        }

        private void DisposeListen()
        {
            _listenActive = false;
            _listenEnding = false;
            _listenMode = ListenMode.None;
            _listenGazeKey = "";
            _listenSessionToken++;
            try { _listenTimer?.Stop(); } catch { }
            StopListenVariantTimer();
            _listenVariantStep = 0;
            _listenVariantPaths = Array.Empty<string>();
            StopListenMusic();
        }
    }
}
