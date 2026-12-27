using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace YiKouTianYa.Saver
{
    /// <summary>
    /// 动态桌面会话：查找桌面壁纸层 WorkerW，为每个显示器挂载壁纸窗口；
    /// 全局鼠标钩子只用于桌面区域上的左右看/点击动作，不拦截系统输入；系统托盘常驻。
    /// </summary>
    internal sealed class DesktopSession : IDisposable
    {
        private readonly Dispatcher _dispatcher;
        private readonly Action _requestExit;
        private readonly List<DesktopWindow> _windows = new List<DesktopWindow>();

        private SaverConfig _config;
        private IntPtr _workerW;
        private NativeMethods.RECT _workerRect;
        private IntPtr _mouseHook;
        private NativeMethods.HookProc? _mouseProc;
        private int _lastMoveTick;
        private int _lastIgnoredClickLogTick;
        private readonly PointerInputCoalescer _pointerInput;
        private readonly ThinkCircleDetector _thinkCircleDetector = new ThinkCircleDetector();
        private readonly TestGestureDetector _testGestureDetector = new TestGestureDetector();
        // 环视跟随期间缩短鼠标派发间隔，降低快速画圈时的切帧滞后
        private const int ThinkCircleInputIntervalMs = 12;
        // 桌面图标拖拽状态：左键按下起点在图标上，移动超过阈值后判定为拖拽；松手落在角色区域触发起身→换区→坐下
        private bool _leftButtonDown;
        private bool _iconDragCandidate;
        private bool _iconDragging;
        // 松手进入保持皱眉的起始时刻：桌面图标实际位置由 Explorer 异步提交，短时间内不因旧矩形缓存提前解除
        private int _restFrownDropTick;
        private int _dragStartX, _dragStartY;
        private ScreenZone _dragSourceZone;
        private DesktopWindow? _dragHoverWindow;
        private int _dragFaceState; // 0=不在警戒区，1=皱眉区，2=抿嘴区，3=安全距离轻微皱眉区
        // 鼠标滑动统计（每 1 秒窗口）：累计路径距离、采样数、净位移与注视档切换次数
        private int _moveWindowStartTick;
        private bool _moveHasLast;
        private int _moveLastX, _moveLastY;
        private int _moveStartX, _moveStartY;
        private double _moveAccumPx;
        private int _moveSamples;
        private string _lastLoggedGazeSide = "";
        private int _gazeChangeCount;
        // 每个屏幕上次显示的极坐标角度键，用于档位边界滞回
        private readonly Dictionary<DesktopWindow, string> _lastPolarKeys = new Dictionary<DesktopWindow, string>();
        private static List<Drawing.Rectangle>? _enumScreens;
        private bool _interactPaused;
        private bool _disposed;
        private CharacterManifest _character = new CharacterManifest();
        private bool _lastIconHover;
        private DesktopWindow? _lastMouseScreen;
        private int _exiting;

        private WinForms.NotifyIcon? _trayIcon;
        private WinForms.ContextMenuStrip? _trayMenu;
        private WinForms.ToolStripMenuItem? _pauseItem;
        private DispatcherTimer? _watchdog;
        private DispatcherTimer? _attachRetryTimer;
        private int _attachRetryCount;
        private int _attachStartTick;
        private EventWaitHandle? _reloadEvent;
        private RegisteredWaitHandle? _reloadWait;
        private SettingsWindow? _settingsWindow;
        private UpdateWindow? _updateWindow;
        private readonly List<GazeGridOverlay> _gridOverlays = new List<GazeGridOverlay>();
        private DebugPipeServer? _debugPipe;
        private WinForms.ToolStripMenuItem? _gridMenuItem;
        private SoundPlayer? _breathPlayer;
        private string _breathPath = "";

        public DesktopSession(Dispatcher dispatcher, Action requestExit)
        {
            _config = ConfigStore.Load();
            _dispatcher = dispatcher;
            _requestExit = requestExit;
            MouseTrailLogger.SetEnabled(_config.MouseTrailEnabled);
            _pointerInput = new PointerInputCoalescer(HandleMouseOnUi);
        }

        public void Start()
        {
            _attachStartTick = Environment.TickCount;
            Log.Info("动态桌面启动 WPF渲染级别=" + (RenderCapability.Tier >> 16) + " 鼠标轨迹记录=" + (_config.MouseTrailEnabled ? "开" : "关"));
            LoadCharacterManifest();
            string gazeCatalogMsg;
            bool gazeCatalogOk = GazeMap.TryLoadCatalog(_config.ResolveMediaDir(), out gazeCatalogMsg);
            Log.Info("注视映射表：" + (gazeCatalogOk ? "已加载 gaze_map.json" : "使用内置兜底") + (string.IsNullOrEmpty(gazeCatalogMsg) ? "" : "（" + gazeCatalogMsg + "）"));
            Log.Info("桌面水印签名：" + (_config.WatermarkEnabled && !string.IsNullOrWhiteSpace(_config.WatermarkText)
                ? "开「" + _config.WatermarkText.Trim() + "」" : "关"));
            try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged; }
            catch (Exception ex) { Log.Error("订阅显示设置变化失败", ex); }
            SetupTray();
            SetupReloadSignal();
            InstallMouseHook();
            AttachWindows();
            StartDebugPipe();
            UpdateGridOverlays();
            UpdateBreathSound();
            UsageReporter.Start();
            UpdateService.StartSilentCheck(_dispatcher, ShowUpdateWindow);

            _watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _watchdog.Tick += (s, e) => CheckHealth();
            _watchdog.Start();
        }

        private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        {
            try
            {
                _dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_disposed || _exiting != 0) return;
                    Log.Info("收到显示设置变化事件，重新挂载动态桌面");
                    RebuildAll();
                }));
            }
            catch { }
        }

        private static List<Drawing.Rectangle> GetScreenRects()
        {
            var list = new List<Drawing.Rectangle>();
            _enumScreens = list;
            try
            {
                NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, MonitorEnumCallback, IntPtr.Zero);
            }
            finally
            {
                _enumScreens = null;
            }
            return list;
        }

        private static bool MonitorEnumCallback(IntPtr hMonitor, IntPtr hdc, ref NativeMethods.RECT rect, IntPtr data)
        {
            _enumScreens?.Add(new Drawing.Rectangle(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top));
            return true;
        }

        /// <summary>多屏时暂定只在最右侧屏幕显示角色（按屏幕中心 X 最大者；单屏原样使用）。
        /// 其他屏幕不再创建角色窗口，鼠标位于其他屏幕时由该角色做跨屏九视角注视。</summary>
        private static List<Drawing.Rectangle> SelectCharacterScreens(List<Drawing.Rectangle> screens)
        {
            if (screens.Count <= 1) return screens;
            int best = 0;
            double bestCx = screens[0].Left + screens[0].Width / 2.0;
            for (int i = 1; i < screens.Count; i++)
            {
                double cx = screens[i].Left + screens[i].Width / 2.0;
                if (cx > bestCx + 0.5 || (Math.Abs(cx - bestCx) <= 0.5 && screens[i].Left > screens[best].Left))
                {
                    best = i;
                    bestCx = cx;
                }
            }
            return new List<Drawing.Rectangle> { screens[best] };
        }

        private static Drawing.Rectangle? FindScreenAt(List<Drawing.Rectangle> screens, int x, int y, int tolerance, out int clampedX, out int clampedY)
        {
            clampedX = x;
            clampedY = y;
            Drawing.Rectangle? best = null;
            long bestDist = long.MaxValue;
            foreach (var s in screens)
            {
                if (x < s.Left - tolerance || x >= s.Right + tolerance || y < s.Top - tolerance || y >= s.Bottom + tolerance) continue;
                int cx = Math.Max(s.Left, Math.Min(s.Right - 1, x));
                int cy = Math.Max(s.Top, Math.Min(s.Bottom - 1, y));
                long dx = cx - x, dy = cy - y;
                long dist = dx * dx + dy * dy;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = s;
                    clampedX = cx;
                    clampedY = cy;
                }
            }
            return best;
        }

        // ===== 桌面壁纸层（Progman / WorkerW） =====

        private void AttachWindows()
        {
            if (_disposed) return;
            EnsureWorkerW();
            if (_workerW == IntPtr.Zero)
            {
                if (_attachRetryTimer == null)
                {
                    Log.Info("桌面壁纸层尚未就绪，启动快速重试");
                    _attachRetryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                    _attachRetryTimer.Tick += (s, e) =>
                    {
                        if (_disposed) { StopAttachRetry(); return; }
                        _attachRetryCount++;
                        if (Environment.TickCount - _attachStartTick > 15000)
                        {
                            Log.Error("等待桌面壁纸层超时 重试=" + _attachRetryCount + "次");
                            StopAttachRetry();
                            return;
                        }
                        AttachWindows();
                    };
                    _attachRetryTimer.Start();
                }
                return;
            }
            StopAttachRetry();
            var allScreens = GetScreenRects();
            var screens = SelectCharacterScreens(allScreens);
            if (allScreens.Count > 1)
            {
                var sb = screens[0];
                Log.Info("检测到 " + allScreens.Count + " 块屏幕，暂定只在最右侧屏幕显示角色 bounds="
                    + sb.Left + "," + sb.Top + "," + sb.Width + "x" + sb.Height);
            }
            int maxScreenWidth = 0, maxScreenHeight = 0;
            foreach (var b in screens)
            {
                maxScreenWidth = Math.Max(maxScreenWidth, b.Width);
                maxScreenHeight = Math.Max(maxScreenHeight, b.Height);
            }
            if (maxScreenWidth > 0 && maxScreenHeight > 0)
                ImageCache.SetDecodeSize(maxScreenWidth, maxScreenHeight);
            foreach (var bounds in screens)
            {
                try
                {
                    var win = new DesktopWindow(_config, bounds, _workerW, _workerRect);
                    _windows.Add(win);
                }
                catch (Exception ex) { Log.Error("创建壁纸窗口失败 " + bounds, ex); }
            }
            if (_attachRetryCount > 0)
            {
                Log.Info("桌面壁纸层延迟挂载成功 重试=" + _attachRetryCount + "次 耗时=" + (Environment.TickCount - _attachStartTick) + "ms");
            }
            else
            {
                Log.Info("桌面壁纸层就绪 耗时=" + (Environment.TickCount - _attachStartTick) + "ms");
            }

            // 首帧显示完成后再后台预解码素材缓存，避免开机冷启动时与首帧抢磁盘/CPU
            var imagePaths = new List<string>();
            foreach (var w in _windows)
            {
                foreach (var p in w.ImagePaths)
                {
                    if (!imagePaths.Contains(p)) imagePaths.Add(p);
                }
            }
            if (imagePaths.Count > 0)
            {
                var arr = imagePaths.ToArray();
                Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(2000).ConfigureAwait(false);
                        ImageCache.Preload(arr);
                    }
                    catch (Exception ex) { Log.Error("预加载素材缓存失败", ex); }
                });
            }
            // 旧版本窗口被安装程序结束时，WorkerW 可能残留最后一帧静态画面（尤其多屏改成仅右屏显示后主屏残影）；
            // 重新挂载/重排后主动重绘壁纸层，把没有角色窗口的屏幕恢复成正常桌面。
            RepaintDesktopLayer(allScreens.Count > screens.Count);
        }

        /// <summary>强制重绘桌面壁纸层，清除旧版本/旧窗口留下的静态残影；另有屏幕不再显示角色时刷新一次壁纸。</summary>
        private void RepaintDesktopLayer(bool refreshWallpaper)
        {
            try
            {
                uint flags = NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE
                    | NativeMethods.RDW_FRAME | NativeMethods.RDW_UPDATENOW;
                IntPtr progman = NativeMethods.FindWindow("Progman", null);
                IntPtr defView = _workerW != IntPtr.Zero
                    ? NativeMethods.FindWindowEx(_workerW, IntPtr.Zero, "SHELLDLL_DefView", null)
                    : IntPtr.Zero;
                if (defView == IntPtr.Zero && progman != IntPtr.Zero)
                    defView = NativeMethods.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (_workerW != IntPtr.Zero) NativeMethods.RedrawWindow(_workerW, IntPtr.Zero, IntPtr.Zero, flags);
                if (progman != IntPtr.Zero) NativeMethods.RedrawWindow(progman, IntPtr.Zero, IntPtr.Zero, flags);
                if (defView != IntPtr.Zero) NativeMethods.RedrawWindow(defView, IntPtr.Zero, IntPtr.Zero,
                    flags | NativeMethods.RDW_ALLCHILDREN);
                if (refreshWallpaper)
                {
                    string? wall = null;
                    try
                    {
                        using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
                            wall = key?.GetValue("WallPaper") as string;
                    }
                    catch { }
                    if (!string.IsNullOrEmpty(wall) && File.Exists(wall))
                    {
                        NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETDESKWALLPAPER, 0, wall,
                            NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE);
                    }
                }
            }
            catch (Exception ex) { Log.Error("重绘桌面壁纸层失败", ex); }
        }

        private void StopAttachRetry()
        {
            try { _attachRetryTimer?.Stop(); } catch { }
            _attachRetryTimer = null;
        }

        private void EnsureWorkerW()
        {
            if (_workerW != IntPtr.Zero && NativeMethods.IsWindow(_workerW)) return;
            _workerW = IntPtr.Zero;
            try
            {
                // 优先复用现有壁纸层，找不到再通知 Explorer 创建
                IntPtr worker = FindDesktopWorkerW();
                if (worker == IntPtr.Zero)
                {
                    IntPtr progman = NativeMethods.FindWindow("Progman", null);
                    if (progman != IntPtr.Zero)
                    {
                        NativeMethods.SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), 2, 250, out _);
                    }
                    worker = FindDesktopWorkerW();
                }

                if (worker == IntPtr.Zero)
                {
                    // 兜底：Windows 11 部分版本把 SHELLDLL_DefView 放在 Progman 下，取另一个可见 WorkerW
                    NativeMethods.EnumWindows((top, l) =>
                    {
                        if (NativeMethods.ClassName(top) == "WorkerW"
                            && NativeMethods.FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero)
                        {
                            NativeMethods.RECT rect;
                            if (NativeMethods.GetWindowRect(top, out rect)
                                && (rect.Right - rect.Left) >= 640 && (rect.Bottom - rect.Top) >= 360)
                            {
                                worker = top;
                                return false;
                            }
                        }
                        return true;
                    }, IntPtr.Zero);
                }

                if (worker == IntPtr.Zero)
                {
                    Log.Error("EnumWindows 未找到桌面图标后方的 WorkerW");
                    return;
                }

                NativeMethods.RECT wr;
                if (!NativeMethods.GetWindowRect(worker, out wr))
                {
                    wr = new NativeMethods.RECT { Left = 0, Top = 0, Right = 0, Bottom = 0 };
                }
                _workerW = worker;
                _workerRect = wr;
                Log.Info("挂载壁纸层 WorkerW=0x" + worker.ToInt64().ToString("X")
                    + " rect=" + wr.Left + "," + wr.Top + "," + (wr.Right - wr.Left) + "x" + (wr.Bottom - wr.Top));
            }
            catch (Exception ex) { Log.Error("查找桌面壁纸层失败", ex); }
        }

        private static IntPtr FindDesktopWorkerW()
        {
            IntPtr worker = IntPtr.Zero;
            NativeMethods.EnumWindows((top, l) =>
            {
                if (NativeMethods.FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                {
                    worker = NativeMethods.FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
                    if (worker != IntPtr.Zero) return false;
                }
                return true;
            }, IntPtr.Zero);
            return worker;
        }

        private void CheckHealth()
        {
            if (_disposed) return;
            bool invalid = _workerW == IntPtr.Zero || !NativeMethods.IsWindow(_workerW);

            if (!invalid)
            {
                NativeMethods.RECT wr;
                if (!NativeMethods.GetWindowRect(_workerW, out wr)
                    || wr.Left != _workerRect.Left || wr.Top != _workerRect.Top
                    || wr.Right != _workerRect.Right || wr.Bottom != _workerRect.Bottom)
                {
                    invalid = true;
                }
            }

            if (!invalid)
            {
                var screens = SelectCharacterScreens(GetScreenRects());
                if (screens.Count != _windows.Count)
                {
                    invalid = true;
                }
                else
                {
                    foreach (var s in screens)
                    {
                        bool found = false;
                        foreach (var w in _windows)
                        {
                            var b = w.Bounds;
                            if (b.Left == s.Left && b.Top == s.Top && b.Width == s.Width && b.Height == s.Height)
                            {
                                found = true;
                                break;
                            }
                        }
                        if (!found) { invalid = true; break; }
                    }
                }
            }

            if (!invalid)
            {
                foreach (var w in _windows)
                {
                    if (!NativeMethods.IsWindow(w.Handle)) { invalid = true; break; }
                }
            }

            if (!invalid) return;

            Log.Info("看门狗：显示器或壁纸层变化，重新挂接动态桌面");
            RebuildAll();
        }

        private void RebuildAll()
        {
            if (_disposed) return;
            _attachStartTick = Environment.TickCount;
            _attachRetryCount = 0;
            StopAttachRetry();
            foreach (var w in _windows)
            {
                try { w.Dispose(); } catch { }
            }
            _windows.Clear();
            RepaintDesktopLayer(false);
            _workerW = IntPtr.Zero;
            AttachWindows();
        }

        private void Reload()
        {
            if (_disposed) return;
            _config = ConfigStore.Load();
            MouseTrailLogger.SetEnabled(_config.MouseTrailEnabled);
            if (_gridMenuItem != null) _gridMenuItem.Checked = _config.ShowGazeGrid;
            Log.Info("重新加载配置与素材 鼠标轨迹记录=" + (_config.MouseTrailEnabled ? "开" : "关")
                + " 背景显示=" + (_config.BackgroundEnabled ? "开" : "关(透出系统壁纸)")
                + " 水印签名=" + (_config.WatermarkEnabled && !string.IsNullOrWhiteSpace(_config.WatermarkText)
                    ? "开「" + _config.WatermarkText.Trim() + "」" : "关"));
            LoadCharacterManifest();
            GazeMap.TryLoadCatalog(_config.ResolveMediaDir(), out _);
            ImageCache.Clear();
            SilhouetteMaskCache.Clear();
            GazeAssetResolver.ClearCache();
            RebuildAll();
            UpdateGridOverlays();
            UpdateBreathSound();
        }

        private void UpdateBreathSound()
        {
            try
            {
                if (!_config.BreathSoundEnabled)
                {
                    if (_breathPlayer != null) Log.Info("呼吸声已关闭");
                    StopBreathSound();
                    return;
                }
                string path = Path.Combine(_config.ResolveMediaDir(), "audio", "breath.wav");
                if (!File.Exists(path))
                {
                    StopBreathSound();
                    Log.Info("未找到呼吸声音频 file=" + path);
                    return;
                }
                if (_breathPlayer != null && string.Equals(_breathPath, path, StringComparison.OrdinalIgnoreCase)) return;
                StopBreathSound();
                var player = new SoundPlayer(path);
                player.Load();
                player.PlayLooping();
                _breathPlayer = player;
                _breathPath = path;
                Log.Info("呼吸声开始循环 file=" + path);
            }
            catch (Exception ex)
            {
                Log.Error("播放呼吸声失败", ex);
                StopBreathSound();
            }
        }

        private void StopBreathSound()
        {
            if (_breathPlayer != null)
            {
                try { _breathPlayer.Stop(); _breathPlayer.Dispose(); } catch { }
                _breathPlayer = null;
            }
            _breathPath = "";
        }

        private void StartDebugPipe()
        {
            try
            {
                _debugPipe = new DebugPipeServer(line =>
                {
                    try { _dispatcher.BeginInvoke(new Action<string>(HandleDebugLine), line); }
                    catch { }
                });
                _debugPipe.Start();
                Log.Info("调试管道已启动 pipe=" + DebugPipeClient.PipeName);
            }
            catch (Exception ex) { Log.Error("启动调试管道失败", ex); }
        }

        /// <summary>处理设置页发来的调试指令：SHOW|left,top,width,height|图片路径 / STOP|left,top,width,height。</summary>
        private void HandleDebugLine(string line)
        {
            if (_disposed || string.IsNullOrEmpty(line)) return;
            string[] parts = line.Split('|');
            if (parts.Length < 2) return;
            string[] nums = parts[1].Split(',');
            if (nums.Length != 4) return;
            int l, t, w, h;
            if (!int.TryParse(nums[0], out l) || !int.TryParse(nums[1], out t)
                || !int.TryParse(nums[2], out w) || !int.TryParse(nums[3], out h)) return;
            DesktopWindow? target = null;
            foreach (var win in _windows)
            {
                var b = win.Bounds;
                if (b.Left == l && b.Top == t && b.Width == w && b.Height == h) { target = win; break; }
            }
            if (target == null)
            {
                Log.Info("调试指令未匹配到屏幕 rect=" + parts[1]);
                return;
            }
            try
            {
                if (parts[0] == "SHOW" && parts.Length >= 3)
                {
                    string path = string.Join("|", parts, 2, parts.Length - 2);
                    target.SetDebugImage(path);
                }
                else if (parts[0] == "STOP")
                {
                    target.ClearDebugImage();
                }
            }
            catch (Exception ex) { Log.Error("执行调试指令失败 line=" + line, ex); }
        }

        private void UpdateGridOverlays()
        {
            foreach (var o in _gridOverlays)
            {
                try { o.Close(); } catch { }
            }
            _gridOverlays.Clear();
            if (_disposed || !_config.ShowGazeGrid) return;
            double overlayAnchorX = _character.AnchorX;
            try
            {
                var actions = ActionManifest.Load(_config.ResolveMediaDir());
                overlayAnchorX = Math.Max(0.02, Math.Min(0.98, _character.AnchorX + actions.CharacterOffsetX));
            }
            catch { }
            foreach (var bounds in SelectCharacterScreens(GetScreenRects()))
            {
                try
                {
                    var overlay = new GazeGridOverlay(bounds, _character, overlayAnchorX);
                    overlay.Show();
                    _gridOverlays.Add(overlay);
                }
                catch (Exception ex) { Log.Error("创建注视网格调试层失败", ex); }
            }
            Log.Info("显示注视网格 屏幕数=" + _gridOverlays.Count);
        }

        private void LoadCharacterManifest()
        {
            _character = CharacterManifest.Load(_config.ResolveMediaDir());
            Log.Info("角色清单 name=" + _character.Name + " plan=" + _character.Plan
                + " anchor=" + _character.AnchorX.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
                + "," + _character.AnchorY.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        }

        // ===== 鼠标互动（只作用于桌面区域） =====

        private void InstallMouseHook()
        {
            try
            {
                _mouseProc = MouseHook;
                IntPtr module = NativeMethods.GetModuleHandle(null);
                _mouseHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseProc, module, 0);
                if (_mouseHook == IntPtr.Zero)
                    Log.Error("安装鼠标钩子失败 err=" + Marshal.GetLastWin32Error());
            }
            catch (Exception ex) { Log.Error("安装鼠标钩子异常", ex); }
        }

        private IntPtr MouseHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && !_disposed && _exiting == 0)
            {
                int msg = wParam.ToInt32();
                if (msg == NativeMethods.WM_MOUSEMOVE)
                {
                    var moveInfo = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                    int now = Environment.TickCount;
                    int sampleMs = Math.Max(10, _config.MouseSampleMs);
                    if (unchecked(now - _lastMoveTick) >= sampleMs)
                    {
                        _lastMoveTick = now;
                        _pointerInput.PostMove(moveInfo.pt.X, moveInfo.pt.Y);
                    }
                }
                else if (msg == NativeMethods.WM_LBUTTONDOWN)
                {
                    var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                    DispatchMouse(info.pt.X, info.pt.Y, 1);
                }
                else if (msg == NativeMethods.WM_LBUTTONUP)
                {
                    var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                    DispatchMouse(info.pt.X, info.pt.Y, 2);
                }
            }
            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private void DispatchMouse(int x, int y, int evt)
        {
            try { _dispatcher.BeginInvoke(new Action<int, int, int>(HandleMouseOnUi), x, y, evt); }
            catch { }
        }

        private DesktopWindow? ResolveTargetWindow(int x, int y, out int resolvedX, out int resolvedY)
        {
            resolvedX = x;
            resolvedY = y;
            var target = FindWindowAt(x, y);
            if (target != null) return target;
            // 屏幕边缘坐标可能因钩子采样落到 -1 等边界外，按 8px 容差吸附到最近屏幕，避免瞬间误判离开屏幕而插入托腮动作
            return FindWindowNear(x, y, 8, out resolvedX, out resolvedY);
        }

        /// <summary>鼠标位于没有角色窗口的屏幕时（多屏暂定只在最右屏显示角色）：驱动角色做跨屏九视角注视；离开全部屏幕才恢复待机。</summary>
        private void HandleOffCharacterScreenMove(int x, int y)
        {
            var allScreens = GetScreenRects();
            Drawing.Rectangle? cursorScreen = FindScreenAt(allScreens, x, y, 8, out _, out _);
            if (cursorScreen == null)
            {
                ClearAllGaze();
                return;
            }
            DesktopWindow? leftScreen = _lastMouseScreen;
            _lastMouseScreen = null;
            if (leftScreen != null) _thinkCircleDetector.Reset();
            _testGestureDetector.Reset();
            foreach (var w in _windows)
            {
                try
                {
                    if (_iconDragging) w.ClearIconDrag();
                    w.SetIconHover(false);
                    if (w.IsRestFrownActive) continue;
                    string crossKey = GazeMap.ComputeCrossScreenViewKey(w.Bounds, cursorScreen.Value, x, y);
                    w.SetCrossScreenWatch(crossKey, ReferenceEquals(w, leftScreen));
                }
                catch { }
            }
            if (_iconDragging) { _dragHoverWindow = null; _dragFaceState = 0; }
        }

        private void HandleMouseOnUi(int x, int y, int evt)
        {
            if (_disposed || _exiting != 0) return;
            UpdateThinkCircleInputInterval();
            if (_config.MouseTrailEnabled)
            {
                if (evt == 0) MouseTrailLogger.Record("move", x, y);
                else if (evt == 1) MouseTrailLogger.Record("down", x, y);
                else if (evt == 2) MouseTrailLogger.Record("up", x, y);
            }
            bool click = evt == 1;
            bool up = evt == 2;
            if (evt == 0) RecordMouseMove(x, y);
            if (_gridOverlays.Count > 0)
            {
                foreach (var o in _gridOverlays)
                {
                    try { o.UpdatePointer(x, y); } catch { }
                }
            }
            if (up)
            {
                _thinkCircleDetector.Reset();
                _testGestureDetector.Reset();
                _leftButtonDown = false;
                HandleMouseUpOnUi(x, y);
                return;
            }
            if (_interactPaused)
            {
                if (evt == 0) ClearAllGaze();
                return;
            }
            var target = ResolveTargetWindow(x, y, out int rx, out int ry);
            if (target != null) { x = rx; y = ry; }
            if (target == null)
            {
                if (evt == 0)
                {
                    foreach (var w in _windows)
                    {
                        try { w.UpdateFlashPointer(x, y, false); } catch { }
                    }
                }
                // 多屏时暂定只在最右侧屏幕显示角色：鼠标位于其他屏幕时，让角色按真实方向做跨屏九视角注视
                if (evt == 0) HandleOffCharacterScreenMove(x, y);
                return;
            }
            // 每次鼠标移动都更新气泡避让光标位置（拖拽图标等提前返回的流程也生效）
            if (evt == 0)
            {
                foreach (var w in _windows)
                {
                    try { w.UpdateFlashPointer(x, y, ReferenceEquals(w, target)); } catch { }
                }
            }
            // 主↔副切屏检测：记录鼠标刚离开的那块屏，本轮循环对其触发「伸懒腰」
            DesktopWindow? leftScreen = null;
            if (evt == 0 && !ReferenceEquals(target, _lastMouseScreen))
            {
                leftScreen = _lastMouseScreen;
                _lastMouseScreen = target;
                _thinkCircleDetector.Reset();
                _testGestureDetector.Reset();
            }
            // 拖拽图标过程中：检测是否进入/离开角色区域，不触发站立注视
            if (evt == 0 && _leftButtonDown && _iconDragCandidate)
            {
                if (!_iconDragging)
                {
                    double dx = x - _dragStartX, dy = y - _dragStartY;
                    if (dx * dx + dy * dy >= 36)
                    {
                        _iconDragging = true;
                        _dragHoverWindow = null;
                        _dragFaceState = 0;
                        target.BeginIconDrag();
                        Log.Info("拖拽图标开始 源分区=" + ScreenInteraction.ZoneName(_dragSourceZone) + " at=" + x + "," + y);
                    }
                }
                if (_iconDragging)
                {
                    HandleIconDragMove(x, y, target);
                    return;
                }
            }
            if (click)
            {
                _thinkCircleDetector.Reset();
                _testGestureDetector.Reset();
                target.CancelThinkCircleFollow(false);
                _leftButtonDown = true;
                if (!IsDesktopPoint(x, y, out string rootClass))
                {
                    int now = Environment.TickCount;
                    if (unchecked(now - _lastIgnoredClickLogTick) >= 1500)
                    {
                        _lastIgnoredClickLogTick = now;
                        Log.Info("点击忽略(非桌面) at=" + x + "," + y + " rootClass=" + rootClass);
                    }
                    return;
                }
                bool exactIcon = false;
                try { exactIcon = DesktopIconHover.TestExact(x, y); } catch { }
                // 兜底：LVM_HITTEST 偶尔漏判（DPI/副屏/图标名称边缘）时用最新图标矩形快照判定，避免拖拽起点漏触发
                if (!exactIcon)
                {
                    try
                    {
                        var rects = DesktopIconHover.RefreshIconRectsNow();
                        for (int i = 0; i < rects.Length; i++)
                        {
                            var r = rects[i];
                            if (x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom) { exactIcon = true; break; }
                        }
                    }
                    catch { }
                }
                if (exactIcon)
                {
                    _iconDragCandidate = true;
                    _iconDragging = false;
                    _dragStartX = x;
                    _dragStartY = y;
                    _dragSourceZone = target.ClassifyScreenX(x);
                    _dragHoverWindow = null;
                    return;
                }
                if (target.IsRestFrownActive) return; // 图标停在角色头部期间保持皱眉，不触发点击动作
                target.TriggerClickReaction();
                return;
            }
            double targetAnchorX = target.CurrentAnchorX;
            string side = GazeMap.ComputeStandingZone(target.Bounds, x, y, targetAnchorX, _character.AnchorY, _character.NearDistance);
            if (!string.Equals(side, _lastLoggedGazeSide, StringComparison.Ordinal))
            {
                _lastLoggedGazeSide = side;
                _gazeChangeCount++;
            }
            bool iconHover = false;
            try { iconHover = DesktopIconHover.Test(x, y, target.Bounds); } catch { }
            if (iconHover != _lastIconHover)
            {
                _lastIconHover = iconHover;
                Log.Info("桌面图标悬停=" + (iconHover ? "是" : "否") + " at=" + x + "," + y);
            }
            Drawing.Rectangle[] iconRects;
            try { iconRects = DesktopIconHover.GetIconRects(); } catch { iconRects = Array.Empty<Drawing.Rectangle>(); }
            // 图标松手后停留在角色头部/脸部：保持皱眉，不被普通鼠标移动/悬停/环视/跨屏打断
            bool restCheckEnabled = !_leftButtonDown && !_iconDragCandidate;
            Drawing.Point headIconPoint = Drawing.Point.Empty;
            bool iconOnHead = restCheckEnabled && TryFindIconOnHead(target, iconRects, out headIconPoint);
            // 鼠标绕角色头部画圆：托腮注视区域（非桌面图标、未拖拽）检测到一圈后进入环视跟随模式，
            // 跟随期间按鼠标实时角度切帧；鼠标停止、点击、悬停图标或离开屏幕则结束跟随。
            if (evt == 0 && !iconOnHead)
            {
                double headX = target.Bounds.Left + target.CurrentAnchorX * target.Bounds.Width;
                double headY = target.Bounds.Top + _character.AnchorY * target.Bounds.Height;
                double dxHead = x - headX;
                double dyHead = y - headY;
                double headDist = Math.Sqrt(dxHead * dxHead + dyHead * dyHead);
                double headAngle = Math.Atan2(dyHead, dxHead) * 180.0 / Math.PI;
                int nowTick = Environment.TickCount;
                // 测试动作手势（屏幕边框顺时针 / 屏幕画叉→约 5 秒站立注视跟随）按要求先注释停用，
                // 待正式启用时取消注释恢复；停用期间画圆（托腮环视）不会被误判为画叉而打断。
                //if (!_leftButtonDown && !_iconDragging)
                //{
                //    if (_testGestureDetector.Feed(target.Bounds, x, y, nowTick, out TestGestureDetector.GestureKind gesture))
                //    {
                //        string gestureLabel = gesture == TestGestureDetector.GestureKind.BorderClockwise ? "屏幕边框顺时针" : "屏幕画叉";
                //        string standKey = GazeMap.ComputeStandingZone(target.Bounds, x, y, target.CurrentAnchorX, _character.AnchorY, _character.NearDistance);
                //        if (standKey.Length > 0) _lastPolarKeys[target] = standKey;
                //        else _lastPolarKeys.Remove(target);
                //        _thinkCircleDetector.Reset();
                //        target.TriggerTestStandingGaze(gestureLabel, standKey, x, y);
                //    }
                //}
                if (target.ThinkCircleActive)
                {
                    if (!iconHover && !_leftButtonDown)
                        target.UpdateThinkCircleFollow(headAngle, headDist, target.Bounds.Height);
                    else
                        target.CancelThinkCircleFollow(false);
                }
                else if (!_leftButtonDown && !iconHover)
                {
                    if (_thinkCircleDetector.TryDetect(x, y, nowTick, headX, headY, target.Bounds.Height, out int circleDirection, out double circleAngle))
                    {
                        if (target.TriggerThinkCircle(circleDirection, circleAngle))
                        {
                            _thinkCircleDetector.MarkTriggered(nowTick);
                            _pointerInput.SetIntervalMs(ThinkCircleInputIntervalMs);
                            target.UpdateThinkCircleFollow(circleAngle, headDist, target.Bounds.Height);
                        }
                    }
                }
                else if (iconHover)
                {
                    _thinkCircleDetector.Reset();
                }
            }
            foreach (var w in _windows)
            {
                try
                {
                    bool isTarget = ReferenceEquals(w, target);
                    double anchorX = w.CurrentAnchorX;
                    var interaction = w.UpdateInteraction(x, y, iconRects, isTarget, anchorX, _character.AnchorY, isTarget && iconHover);
                    if (isTarget && iconOnHead)
                    {
                        // 图标停在角色头部：按图标位置保持皱眉/抿嘴
                        _thinkCircleDetector.Reset();
                        _testGestureDetector.Reset();
                        string restPrev = "";
                        _lastPolarKeys.TryGetValue(w, out restPrev);
                        if (restPrev == null) restPrev = "";
                        string restKey = GazeMap.ComputeThinkZone(w.Bounds, headIconPoint.X, headIconPoint.Y, anchorX, _character.AnchorY,
                            _character.NearDistance, restPrev);
                        if (restKey.Length > 0) _lastPolarKeys[w] = restKey;
                        else _lastPolarKeys.Remove(w);
                        bool restInMouth = w.IsPointInMouthArea(headIconPoint.X, headIconPoint.Y);
                        bool restInFace = restInMouth || w.IsPointInFaceArea(headIconPoint.X, headIconPoint.Y);
                        bool restInGuard = restInFace || w.IsPointInFaceGuardArea(headIconPoint.X, headIconPoint.Y);
                        w.SetIconHover(false);
                        w.HoldRestFrown(restInFace, restInMouth, restInGuard, restKey);
                        continue;
                    }
                    if (isTarget && restCheckEnabled && !iconOnHead && w.IsRestFrownActive)
                    {
                        // 图标实际位置可能由 Explorer 稍后才提交：松手后 1 秒内不因旧图标矩形缓存解除保持皱眉
                        if (unchecked(Environment.TickCount - _restFrownDropTick) < 1000)
                        {
                            w.SetIconHover(false);
                            continue;
                        }
                        // 超过宽限期后强制刷新一次图标位置再决定是否结束保持皱眉
                        Drawing.Rectangle[] freshRects;
                        try { freshRects = DesktopIconHover.RefreshIconRectsNow(); } catch { freshRects = Array.Empty<Drawing.Rectangle>(); }
                        if (TryFindIconOnHead(w, freshRects, out Drawing.Point freshPoint))
                        {
                            string freshPrev = "";
                            _lastPolarKeys.TryGetValue(w, out freshPrev);
                            if (freshPrev == null) freshPrev = "";
                            string freshKey = GazeMap.ComputeThinkZone(w.Bounds, freshPoint.X, freshPoint.Y, anchorX, _character.AnchorY,
                                _character.NearDistance, freshPrev);
                            if (freshKey.Length > 0) _lastPolarKeys[w] = freshKey; else _lastPolarKeys.Remove(w);
                            bool freshMouth = w.IsPointInMouthArea(freshPoint.X, freshPoint.Y);
                            bool freshFace = freshMouth || w.IsPointInFaceArea(freshPoint.X, freshPoint.Y);
                            bool freshGuard = freshFace || w.IsPointInFaceGuardArea(freshPoint.X, freshPoint.Y);
                            w.SetIconHover(false);
                            w.HoldRestFrown(freshFace, freshMouth, freshGuard, freshKey);
                            continue;
                        }
                        // 图标已被移走：结束保持皱眉，恢复正常流程
                        string relPrev = "";
                        _lastPolarKeys.TryGetValue(w, out relPrev);
                        if (relPrev == null) relPrev = "";
                        string relKey = GazeMap.ComputeThinkZone(w.Bounds, x, y, anchorX, _character.AnchorY, _character.NearDistance, relPrev);
                        w.ReleaseRestFrown(relKey);
                    }
                    if (isTarget && w.TestStandingActive)
                    {
                        // 测试动作命中后的临时站立注视：不受图标悬停限制，按鼠标极坐标方向实时跟随
                        w.SetIconHover(false);
                        string prevPolar = "";
                        _lastPolarKeys.TryGetValue(w, out prevPolar);
                        if (prevPolar == null) prevPolar = "";
                        string standKey = GazeMap.ComputeStandingZone(w.Bounds, x, y, anchorX, _character.AnchorY, _character.NearDistance, prevPolar);
                        if (standKey.Length > 0) _lastPolarKeys[w] = standKey;
                        else _lastPolarKeys.Remove(w);
                        w.UpdateTestStandingGaze(standKey);
                    }
                    else if (isTarget && iconHover)
                    {
                        // 鼠标悬浮桌面图标：站立注视，按鼠标所在 576 格（16×9 基准每格 2×2）取键，并优先看向最近桌面图标中心
                        string prevPolar = "";
                        _lastPolarKeys.TryGetValue(w, out prevPolar);
                        if (prevPolar == null) prevPolar = "";
                        string hoverKey = "";
                        if (interaction.HasNearestIconToMouse)
                        {
                            var iconPoint = interaction.NearestIconToMouse;
                            hoverKey = GazeMap.ComputeHoverKey(w.Bounds, iconPoint.X, iconPoint.Y,
                                anchorX, _character.AnchorY, _character.NearDistance, prevPolar);
                        }
                        if (hoverKey.Length == 0)
                        {
                            hoverKey = GazeMap.ComputeHoverKey(w.Bounds, x, y,
                                anchorX, _character.AnchorY, _character.NearDistance, prevPolar);
                        }
                        if (hoverKey.Length > 0) _lastPolarKeys[w] = hoverKey;
                        else _lastPolarKeys.Remove(w);
                        w.SetGaze(hoverKey);
                        w.SetIconHover(true);
                    }
                    else if (isTarget)
                    {
                        // 非桌面图标区域：按鼠标所在 576 格（16×9 基准每格 2×2）取键托腮注视（正面格返回空显示托腮主画面）
                        w.SetIconHover(false);
                        string prevPolar = "";
                        _lastPolarKeys.TryGetValue(w, out prevPolar);
                        if (prevPolar == null) prevPolar = "";
                        string thinkKey = GazeMap.ComputeThinkZone(w.Bounds, x, y, anchorX, _character.AnchorY,
                            _character.NearDistance, prevPolar);
                        if (thinkKey.Length > 0) _lastPolarKeys[w] = thinkKey;
                        else _lastPolarKeys.Remove(w);
                        w.SetThinkGaze(thinkKey);
                    }
                    else
                    {
                        w.SetIconHover(false);
                        // 跨屏互动：鼠标在另一块屏时，本屏角色按「本屏→鼠标全局位置」的真实方向做托腮注视
                        string crossKey = GazeMap.ComputeCrossScreenViewKey(w.Bounds, target.Bounds, x, y);
                        w.SetCrossScreenWatch(crossKey, ReferenceEquals(w, leftScreen));
                    }
                }
                catch { }
            }
        }

        /// <summary>按是否有窗口处于环视跟随切换鼠标派发间隔：跟随中 12ms，其余恢复默认 33ms。</summary>
        private void UpdateThinkCircleInputInterval()
        {
            bool following = false;
            for (int i = 0; i < _windows.Count; i++)
            {
                if (_windows[i].ThinkCircleActive) { following = true; break; }
            }
            _pointerInput.SetIntervalMs(following ? ThinkCircleInputIntervalMs : PointerInputCoalescer.DefaultIntervalMs);
        }

        /// <summary>拖拽图标移动中：用托腮注视跟随图标位置；图标压到角色脸上时切换皱眉，离开脸部恢复托腮注视。</summary>
        private void HandleIconDragMove(int x, int y, DesktopWindow target)
        {
            string prevPolar = "";
            _lastPolarKeys.TryGetValue(target, out prevPolar);
            if (prevPolar == null) prevPolar = "";
            string thinkKey = GazeMap.ComputeThinkZone(target.Bounds, x, y, target.CurrentAnchorX, _character.AnchorY,
                _character.NearDistance, prevPolar);
            if (thinkKey.Length > 0) _lastPolarKeys[target] = thinkKey;
            else _lastPolarKeys.Remove(target);

            bool inMouth = target.IsPointInMouthArea(x, y);
            bool inFace = inMouth || target.IsPointInFaceArea(x, y);
            bool inGuard = inFace || target.IsPointInFaceGuardArea(x, y);
            int faceState = inMouth ? 2 : (inFace ? 1 : (inGuard ? 3 : 0));
            if (faceState != _dragFaceState)
            {
                if (faceState == 2)
                    Log.Info("拖拽图标进入嘴部→抿嘴 源分区=" + ScreenInteraction.ZoneName(_dragSourceZone) + " at=" + x + "," + y);
                else if (faceState == 1)
                    Log.Info("拖拽图标进入角色脸部→向用户半转并轻微皱眉 源分区=" + ScreenInteraction.ZoneName(_dragSourceZone) + " at=" + x + "," + y);
                else if (faceState == 3)
                    Log.Info("拖拽图标进入安全距离警戒区→轻微皱眉 源分区=" + ScreenInteraction.ZoneName(_dragSourceZone) + " at=" + x + "," + y);
                else
                    Log.Info("拖拽图标离开角色脸部/安全距离→恢复托腮注视 at=" + x + "," + y);
                _dragFaceState = faceState;
            }
            if (inGuard)
            {
                _dragHoverWindow = target;
                target.SetIconDragFace(inFace, inMouth, true, thinkKey);
            }
            else
            {
                _dragHoverWindow = null;
                target.SetIconDragThinkGaze(thinkKey);
            }
        }

        /// <summary>查找中心落在角色头部/脸部/嘴部区域的桌面图标（松手后图标停留在头上时保持皱眉）。</summary>
        private static bool TryFindIconOnHead(DesktopWindow w, Drawing.Rectangle[] iconRects, out Drawing.Point iconPoint)
        {
            iconPoint = Drawing.Point.Empty;
            if (iconRects == null || iconRects.Length == 0) return false;
            var b = w.Bounds;
            for (int i = 0; i < iconRects.Length; i++)
            {
                var r = iconRects[i];
                if (r.Width <= 0 || r.Height <= 0) continue;
                int cx = r.Left + r.Width / 2;
                int cy = r.Top + r.Height / 2;
                if (cx < b.Left || cx >= b.Right || cy < b.Top || cy >= b.Bottom) continue;
                // 中心优先，再检查图标矩形四边中点/四分之一偏移，避免网格落点擦边漏判
                int ox = Math.Max(1, r.Width / 4), oy = Math.Max(1, r.Height / 4);
                int[] xs = { cx, cx - ox, cx + ox };
                int[] ys = { cy, cy - oy, cy + oy };
                bool hit = false;
                for (int xi = 0; xi < xs.Length && !hit; xi++)
                {
                    for (int yi = 0; yi < ys.Length && !hit; yi++)
                    {
                        int px = xs[xi], py = ys[yi];
                        if (px < b.Left || px >= b.Right || py < b.Top || py >= b.Bottom) continue;
                        if (w.IsPointInMouthArea(px, py) || w.IsPointInFaceArea(px, py) || w.IsPointInFaceGuardArea(px, py)) hit = true;
                    }
                }
                if (hit)
                {
                    iconPoint = new Drawing.Point(cx, cy);
                    return true;
                }
            }
            return false;
        }

        /// <summary>左键松开：结束拖拽/皱眉并恢复托腮注视；起身→切换区域→坐下链按需求暂时注释关闭。</summary>
        private void HandleMouseUpOnUi(int x, int y)
        {
            bool wasDragging = _iconDragging;
            _iconDragCandidate = false;
            _iconDragging = false;
            _dragHoverWindow = null;
            _dragFaceState = 0;
            if (!wasDragging) return;
            var target = ResolveTargetWindow(x, y, out int rx, out int ry);
            if (target != null)
            {
                string prevPolar = "";
                _lastPolarKeys.TryGetValue(target, out prevPolar);
                if (prevPolar == null) prevPolar = "";
                string thinkKey = GazeMap.ComputeThinkZone(target.Bounds, rx, ry, target.CurrentAnchorX, _character.AnchorY,
                    _character.NearDistance, prevPolar);
                if (thinkKey.Length > 0) _lastPolarKeys[target] = thinkKey;
                else _lastPolarKeys.Remove(target);
                bool inMouth = target.IsPointInMouthArea(rx, ry);
                bool inFace = inMouth || target.IsPointInFaceArea(rx, ry);
                bool inGuard = inFace || target.IsPointInFaceGuardArea(rx, ry);
                // 松手后刷新桌面图标位置：若图标实际停在角色头部/脸部/嘴部，则保持皱眉/抿嘴，不立即恢复注视
                Drawing.Rectangle[] refreshedRects;
                try { refreshedRects = DesktopIconHover.RefreshIconRectsNow(); } catch { refreshedRects = Array.Empty<Drawing.Rectangle>(); }
                bool foundRestIcon = TryFindIconOnHead(target, refreshedRects, out Drawing.Point restIconPoint);
                // Explorer 提交桌面图标落点有延迟，矩形快照可能仍是旧位置：松手点本身就在头部/警戒区时也先保持皱眉
                if (foundRestIcon || inGuard)
                {
                    Drawing.Point restPoint = foundRestIcon ? restIconPoint : new Drawing.Point(rx, ry);
                    string restPrev = "";
                    _lastPolarKeys.TryGetValue(target, out restPrev);
                    if (restPrev == null) restPrev = "";
                    string restKey = GazeMap.ComputeThinkZone(target.Bounds, restPoint.X, restPoint.Y, target.CurrentAnchorX,
                        _character.AnchorY, _character.NearDistance, restPrev);
                    if (restKey.Length > 0) _lastPolarKeys[target] = restKey;
                    else _lastPolarKeys.Remove(target);
                    bool restMouth = target.IsPointInMouthArea(restPoint.X, restPoint.Y);
                    bool restFace = restMouth || target.IsPointInFaceArea(restPoint.X, restPoint.Y);
                    bool restGuard = restFace || target.IsPointInFaceGuardArea(restPoint.X, restPoint.Y);
                    target.HoldRestFrown(restFace, restMouth, restGuard, restKey);
                    _restFrownDropTick = Environment.TickCount;
                    Log.Info("拖拽图标松手在角色头部：图标停留→保持皱眉/抿嘴（不恢复注视） at=" + rx + "," + ry
                        + " point=" + restPoint.X + "," + restPoint.Y + " rectHit=" + foundRestIcon);
                    return;
                }
                target.EndIconDrag(thinkKey);
                if (inMouth)
                    Log.Info("拖拽图标松手在嘴部：结束抿嘴并恢复托腮注视（起身/换区动作已注释关闭） at=" + rx + "," + ry);
                else if (inFace)
                    Log.Info("拖拽图标松手在角色脸部：结束皱眉并恢复托腮注视（起身/换区动作已注释关闭） at=" + rx + "," + ry);
                else if (inGuard)
                    Log.Info("拖拽图标松手在安全距离警戒区：结束轻微皱眉并恢复托腮注视（起身/换区动作已注释关闭） at=" + rx + "," + ry);
                else if (target.IsPointInRoleArea(rx, ry))
                    Log.Info("拖拽图标松手在角色位置：起身/切换区域/坐下动作已注释关闭 at=" + rx + "," + ry);
                else
                    Log.Info("拖拽图标结束但未落在角色位置，忽略 at=" + rx + "," + ry);
                // 暂时注释：拖拽图标松手在角色区域时不再触发「起身→切换区域→坐下→托腮」
                // if (target.IsPointInRoleArea(rx, ry))
                // {
                //     Log.Info("拖拽图标松手到角色位置 源分区=" + ScreenInteraction.ZoneName(sourceZone) + " at=" + rx + "," + ry);
                //     target.TriggerDragZoneSwitch(sourceZone);
                // }
            }
            else
            {
                foreach (var w in _windows)
                {
                    try { w.ClearIconDrag(); } catch { }
                }
                Log.Info("拖拽图标结束但未落在角色屏，忽略 at=" + x + "," + y);
            }
        }

        private void RecordMouseMove(int x, int y)
        {
            int now = Environment.TickCount;
            if (_moveWindowStartTick == 0)
            {
                _moveWindowStartTick = now;
                _moveStartX = x;
                _moveStartY = y;
            }
            if (_moveHasLast)
            {
                double dx = x - _moveLastX;
                double dy = y - _moveLastY;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d > 0 && d < 5000) { _moveAccumPx += d; _moveSamples++; }
            }
            else _moveHasLast = true;
            _moveLastX = x;
            _moveLastY = y;

            int elapsed = unchecked(now - _moveWindowStartTick);
            if (elapsed < 1000) return;
            if (_moveSamples > 0 && elapsed <= 2500)
            {
                double netX = x - _moveStartX;
                double netY = y - _moveStartY;
                double net = Math.Sqrt(netX * netX + netY * netY);
                Log.Info("鼠标滑动 窗口=" + (elapsed / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "秒"
                    + " 路径=" + Math.Round(_moveAccumPx) + "px"
                    + " 采样=" + _moveSamples
                    + " 净位移=" + Math.Round(net) + "px"
                    + " 注视切换=" + _gazeChangeCount + "次");
            }
            _moveWindowStartTick = now;
            _moveStartX = x;
            _moveStartY = y;
            _moveAccumPx = 0;
            _moveSamples = 0;
            _gazeChangeCount = 0;
        }

        private bool IsDesktopPoint(int x, int y, out string rootClass)
        {
            rootClass = "";
            IntPtr h = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = x, Y = y });
            if (h == IntPtr.Zero) return false;
            IntPtr root = NativeMethods.GetAncestor(h, NativeMethods.GA_ROOT);
            rootClass = NativeMethods.ClassName(root == IntPtr.Zero ? h : root);
            if (rootClass == "Progman" || rootClass == "WorkerW") return true;
            foreach (var w in _windows)
            {
                if (w.Handle == h || w.Handle == root) return true;
            }
            return false;
        }

        private DesktopWindow? FindWindowAt(int x, int y)
        {
            foreach (var w in _windows)
            {
                var b = w.Bounds;
                if (x >= b.Left && x < b.Right && y >= b.Top && y < b.Bottom) return w;
            }
            return null;
        }

        /// <summary>按像素容差找最近屏幕，并把坐标夹回屏幕内；用于屏幕边缘的瞬时越界坐标。</summary>
        private DesktopWindow? FindWindowNear(int x, int y, int tolerance, out int clampedX, out int clampedY)
        {
            clampedX = x;
            clampedY = y;
            DesktopWindow? best = null;
            long bestDist = long.MaxValue;
            foreach (var w in _windows)
            {
                var b = w.Bounds;
                if (x < b.Left - tolerance || x >= b.Right + tolerance || y < b.Top - tolerance || y >= b.Bottom + tolerance) continue;
                int cx = Math.Max(b.Left, Math.Min(b.Right - 1, x));
                int cy = Math.Max(b.Top, Math.Min(b.Bottom - 1, y));
                long dx = cx - x, dy = cy - y;
                long dist = dx * dx + dy * dy;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = w;
                    clampedX = cx;
                    clampedY = cy;
                }
            }
            return best;
        }

        private void ClearAllGaze()
        {
            _lastMouseScreen = null;
            _thinkCircleDetector.Reset();
            _testGestureDetector.Reset();
            foreach (var w in _windows)
            {
                try { w.LeaveInteraction(); } catch { }
            }
        }

        // ===== 系统托盘 =====

        private void SetupTray()
        {
            try
            {
                _trayMenu = new WinForms.ContextMenuStrip();
                _pauseItem = new WinForms.ToolStripMenuItem("暂停互动") { CheckOnClick = true };
                _pauseItem.Click += (s, e) =>
                {
                    _interactPaused = _pauseItem.Checked;
                    if (_interactPaused) ClearAllGaze();
                    Log.Info("互动" + (_interactPaused ? "已暂停" : "已恢复"));
                };
                _trayMenu.Items.Add(_pauseItem);

                _gridMenuItem = new WinForms.ToolStripMenuItem("显示注视网格")
                {
                    CheckOnClick = true,
                    Checked = _config.ShowGazeGrid
                };
                _gridMenuItem.Click += (s, e) =>
                {
                    _config.ShowGazeGrid = _gridMenuItem.Checked;
                    ConfigStore.Save(_config);
                    Log.Info("注视网格显示=" + _config.ShowGazeGrid);
                    try { _dispatcher.BeginInvoke(new Action(UpdateGridOverlays)); } catch { }
                };
                _trayMenu.Items.Add(_gridMenuItem);

                var settingsItem = new WinForms.ToolStripMenuItem("设置…");
                settingsItem.Click += (s, e) => OpenSettings();
                _trayMenu.Items.Add(settingsItem);

                var websiteItem = new WinForms.ToolStripMenuItem("访问官网");
                websiteItem.Click += (s, e) => OpenWebsite();
                _trayMenu.Items.Add(websiteItem);

                var openDirItem = new WinForms.ToolStripMenuItem("打开素材目录");
                openDirItem.Click += (s, e) => OpenMediaDir();
                _trayMenu.Items.Add(openDirItem);

                var reloadItem = new WinForms.ToolStripMenuItem("重新加载");
                reloadItem.Click += (s, e) => Reload();
                _trayMenu.Items.Add(reloadItem);

                _trayMenu.Items.Add(new WinForms.ToolStripSeparator());
                var exitItem = new WinForms.ToolStripMenuItem("退出");
                exitItem.Click += (s, e) => RequestExit();
                _trayMenu.Items.Add(exitItem);

                _trayIcon = new WinForms.NotifyIcon
                {
                    Icon = LoadAppIcon(),
                    Text = "AI最不可替代的关系 动态桌面",
                    ContextMenuStrip = _trayMenu,
                    Visible = true
                };
                _trayIcon.DoubleClick += (s, e) => OpenSettings();
            }
            catch (Exception ex) { Log.Error("创建系统托盘失败", ex); }
        }

        private static System.Drawing.Icon LoadAppIcon()
        {
            try
            {
                string? exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
                if (!string.IsNullOrEmpty(exe))
                {
                    var icon = System.Drawing.Icon.ExtractAssociatedIcon(exe);
                    if (icon != null) return icon;
                }
            }
            catch { }
            return System.Drawing.SystemIcons.Application;
        }

        private void OpenSettings()
        {
            if (_disposed) return;
            if (_settingsWindow != null)
            {
                try { _settingsWindow.Activate(); } catch { }
                return;
            }
            var win = new SettingsWindow();
            _settingsWindow = win;
            win.Closed += (s, e) => { _settingsWindow = null; };
            win.Show();
        }

        private void ShowUpdateWindow(UpdateInfo info)
        {
            if (_disposed || _exiting != 0) return;
            if (_updateWindow != null)
            {
                try { _updateWindow.Activate(); } catch { }
                return;
            }
            try
            {
                var win = new UpdateWindow(info);
                _updateWindow = win;
                win.Closed += (s, e) => { _updateWindow = null; };
                win.Show();
            }
            catch (Exception ex) { Log.Error("打开更新窗口失败", ex); }
        }

        private void OpenWebsite()
        {
            try { Process.Start(new ProcessStartInfo(BackendApi.BaseUrl) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("打开官网失败", ex); }
        }

        private void OpenMediaDir()
        {
            try
            {
                string dir = _config.ResolveMediaDir();
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Error("打开素材目录失败", ex); }
        }

        private void SetupReloadSignal()
        {
            try
            {
                _reloadEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\YiKouTianYa.DesktopReload");
                _reloadWait = ThreadPool.RegisterWaitForSingleObject(_reloadEvent,
                    (state, timedOut) =>
                    {
                        try { _dispatcher.BeginInvoke(new Action(Reload)); } catch { }
                    }, null, Timeout.Infinite, false);
            }
            catch (Exception ex) { Log.Error("注册重新加载信号失败", ex); }
        }

        public void RequestExit()
        {
            if (Interlocked.Exchange(ref _exiting, 1) != 0) return;
            Log.Info("动态桌面退出");
            _requestExit();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            UsageReporter.Stop();
            DesktopIconHover.Cleanup();
            StopBreathSound();
            try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
            try { _watchdog?.Stop(); } catch { }
            _watchdog = null;
            StopAttachRetry();
            try { _debugPipe?.Dispose(); } catch { }
            _debugPipe = null;
            try { _reloadWait?.Unregister(null); } catch { }
            _reloadWait = null;
            try { _reloadEvent?.Dispose(); } catch { }
            _reloadEvent = null;
            if (_settingsWindow != null)
            {
                try { _settingsWindow.Close(); } catch { }
                _settingsWindow = null;
            }
            if (_updateWindow != null)
            {
                try { _updateWindow.Close(); } catch { }
                _updateWindow = null;
            }
            if (_trayIcon != null)
            {
                try { _trayIcon.Visible = false; _trayIcon.Dispose(); } catch { }
                _trayIcon = null;
            }
            if (_trayMenu != null)
            {
                try { _trayMenu.Dispose(); } catch { }
                _trayMenu = null;
            }
            try { _pointerInput.Stop(); } catch { }
            try { if (_mouseHook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(_mouseHook); } catch { }
            _mouseHook = IntPtr.Zero;
            try { MouseTrailLogger.Shutdown(); } catch { }
            foreach (var o in _gridOverlays)
            {
                try { o.Close(); } catch { }
            }
            _gridOverlays.Clear();
            foreach (var w in _windows)
            {
                try { w.Dispose(); } catch { }
            }
            _windows.Clear();
            RepaintDesktopLayer(true);
        }
    }
}
