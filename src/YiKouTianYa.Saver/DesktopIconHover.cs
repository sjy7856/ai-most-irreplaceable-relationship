using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Drawing = System.Drawing;

namespace YiKouTianYa.Saver
{
    /// <summary>桌面图标命中测试：对桌面 SysListView32 发送 LVM_HITTEST，判断鼠标是否悬浮在桌面应用图标（图标或名称）上；
    /// 并把图标矩形映射到屏幕 16×9 注视网格，图标之间同一格子内的空隙仍算图标区域，避免托腮图插入闪烁。</summary>
    internal static class DesktopIconHover
    {
        private const uint PROCESS_VM_OPERATION = 0x0008;
        private const uint PROCESS_VM_READ = 0x0010;
        private const uint PROCESS_VM_WRITE = 0x0020;
        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint MEM_COMMIT = 0x1000;
        private const uint MEM_RESERVE = 0x2000;
        private const uint MEM_RELEASE = 0x8000;
        private const uint PAGE_READWRITE = 0x04;
        private const uint LVM_GETITEMCOUNT = 0x1004;
        private const uint LVM_GETITEMRECT = 0x100E;
        private const uint LVM_HITTEST = 0x1012;
        private const int LVIR_BOUNDS = 0;
        private const uint LVHT_ONITEMICON = 0x0002;
        private const uint LVHT_ONITEMLABEL = 0x0004;
        private const uint LVHT_ONITEMSTATEICON = 0x0008;
        private const int IconRectRefreshMs = 3000;

        private static IntPtr _listView;
        private static IntPtr _procHandle;
        private static IntPtr _remoteBuf;
        private static int _lastTestTick;
        private static int _lastCoreTestTick;
        private static bool _lastResult;
        private static int _lastX = -1, _lastY = -1;
        private static Drawing.Rectangle[] _iconRects = Array.Empty<Drawing.Rectangle>();
        private static int _iconRectsTick;
        // 后台周期刷新与前台立即刷新共用同一个发布锁，保证快照整体替换且旧刷新不会覆盖新结果
        private static readonly object IconRectsPublishSync = new object();
        private static int _iconRectsVersion;
        private static int _bgRefreshing;

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hWnd, ref NativeMethods.POINT point);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
            uint flags, uint timeout, out IntPtr result);

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

        [DllImport("kernel32.dll")]
        private static extern IntPtr VirtualAllocEx(IntPtr h, IntPtr addr, IntPtr size, uint type, uint protect);

        [DllImport("kernel32.dll")]
        private static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr written);

        [DllImport("kernel32.dll")]
        private static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);

        [DllImport("kernel32.dll")]
        private static extern bool VirtualFreeEx(IntPtr h, IntPtr addr, IntPtr size, uint type);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);

        public static bool Test(int x, int y) => Test(x, y, Drawing.Rectangle.Empty);

        /// <summary>精确命中图标本身（LVM_HITTEST）：用于开始拖拽图标时确认起点在图标上。</summary>
        public static bool TestExact(int x, int y) => TestCore(x, y);

        /// <summary>返回当前缓存的桌面图标屏幕矩形快照（超过刷新间隔时触发后台线程刷新，不阻塞 UI 线程），供屏幕分区与图标关系计算使用。</summary>
        public static Drawing.Rectangle[] GetIconRects()
        {
            int now = Environment.TickCount;
            if (_iconRectsTick == 0 || unchecked(now - _iconRectsTick) >= IconRectRefreshMs)
            {
                _iconRectsTick = now;
                ScheduleBackgroundRefresh();
            }
            return Volatile.Read(ref _iconRects);
        }

        /// <summary>立即同步刷新桌面图标矩形快照（拖拽开始/松手后调用，避免复用落点前的旧位置缓存）。</summary>
        public static Drawing.Rectangle[] RefreshIconRectsNow()
        {
            var rects = RefreshIconRectsOnUi();
            if (rects == null) return Volatile.Read(ref _iconRects);
            lock (IconRectsPublishSync)
            {
                // 递增代次，使此前已启动的后台刷新结果失效，避免旧快照覆盖刚刷新的落点
                _iconRectsVersion++;
                _iconRectsTick = Environment.TickCount;
                Volatile.Write(ref _iconRects, rects);
                return rects;
            }
        }

        private static void ScheduleBackgroundRefresh()
        {
            if (Interlocked.CompareExchange(ref _bgRefreshing, 1, 0) != 0) return;
            int version = Volatile.Read(ref _iconRectsVersion);
            Task.Run(() =>
            {
                try
                {
                    var rects = RefreshIconRectsStandalone();
                    if (rects == null) return;
                    lock (IconRectsPublishSync)
                    {
                        if (version == _iconRectsVersion)
                            Volatile.Write(ref _iconRects, rects);
                    }
                }
                catch { }
                finally { Volatile.Write(ref _bgRefreshing, 0); }
            });
        }

        /// <summary>带屏幕范围的命中测试：若鼠标所在 16×9 格子包含桌面图标矩形（含图标间空隙）则直接判为图标区域。</summary>
        public static bool Test(int x, int y, Drawing.Rectangle screenBounds)
        {
            if (screenBounds.Width > 0 && screenBounds.Height > 0)
            {
                var rects = GetIconRects();
                if (rects.Length > 0 && IsInIconCell(x, y, screenBounds, rects)) return true;
            }
            int tick = Environment.TickCount;
            if (x == _lastX && y == _lastY && unchecked(tick - _lastTestTick) < 200) return _lastResult;
            // 跨进程向 Explorer 桌面列表发送 LVM_HITTEST 的成本较高：鼠标移动期间节流到约 20Hz，避免占用 UI 线程拖慢角色互动
            if (unchecked(tick - _lastCoreTestTick) < 50) return _lastResult;
            _lastCoreTestTick = tick;
            _lastX = x;
            _lastY = y;
            _lastTestTick = tick;
            _lastResult = TestCore(x, y);
            return _lastResult;
        }

        private static bool IsInIconCell(int x, int y, Drawing.Rectangle bounds, Drawing.Rectangle[] rects)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return false;
            if (x < bounds.Left || x >= bounds.Right || y < bounds.Top || y >= bounds.Bottom) return false;
            double nx = (x - bounds.Left) / (double)bounds.Width;
            double ny = (y - bounds.Top) / (double)bounds.Height;
            int col = Math.Min(GazeMap.GridCols - 1, (int)(Math.Max(0, Math.Min(0.999999, nx)) * GazeMap.GridCols));
            int row = Math.Min(GazeMap.GridRows - 1, (int)(Math.Max(0, Math.Min(0.999999, ny)) * GazeMap.GridRows));
            int cellLeft = bounds.Left + col * bounds.Width / GazeMap.GridCols;
            int cellRight = bounds.Left + (col + 1) * bounds.Width / GazeMap.GridCols;
            int cellTop = bounds.Top + row * bounds.Height / GazeMap.GridRows;
            int cellBottom = bounds.Top + (row + 1) * bounds.Height / GazeMap.GridRows;
            // 以图标中心点归属 16×9 格子：避免相邻格图标边缘仅擦到几像素就把整格空白误判为图标区域
            foreach (var rect in rects)
            {
                int cx = rect.Left + rect.Width / 2;
                int cy = rect.Top + rect.Height / 2;
                if (cx >= cellLeft && cx < cellRight && cy >= cellTop && cy < cellBottom)
                    return true;
            }
            return false;
        }

        /// <summary>UI 线程同步刷新：复用现有远程缓冲（与 TestCore 同在 UI 线程，不会并发冲突）。</summary>
        private static Drawing.Rectangle[]? RefreshIconRectsOnUi()
        {
            if (!EnsureTarget()) return null;
            try
            {
                var rects = QueryIconRects(_listView, _procHandle, _remoteBuf, out bool memoryFailed);
                if (memoryFailed) Reset();
                return rects;
            }
            catch { return null; }
        }

        /// <summary>后台独立刷新：自行打开 Explorer 进程句柄与远程缓冲，不触碰 UI 线程正在使用的句柄/缓冲。</summary>
        private static Drawing.Rectangle[]? RefreshIconRectsStandalone()
        {
            IntPtr lv = FindDesktopListView();
            if (lv == IntPtr.Zero) return null;
            uint pid;
            GetWindowThreadProcessId(lv, out pid);
            IntPtr h = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_QUERY_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            IntPtr mem = VirtualAllocEx(h, IntPtr.Zero, new IntPtr(64), MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (mem == IntPtr.Zero) { CloseHandle(h); return null; }
            try
            {
                return QueryIconRects(lv, h, mem, out _);
            }
            catch { return null; }
            finally
            {
                try { VirtualFreeEx(h, mem, IntPtr.Zero, MEM_RELEASE); } catch { }
                try { CloseHandle(h); } catch { }
            }
        }

        /// <summary>查询所有桌面图标矩形；返回 null 表示本次查询失败或全部项失败，应保留旧快照。</summary>
        private static Drawing.Rectangle[]? QueryIconRects(IntPtr lv, IntPtr procHandle, IntPtr remoteBuf, out bool memoryFailed)
        {
            memoryFailed = false;
            IntPtr res;
            if (SendMessageTimeout(lv, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero, 2, 100, out res) == IntPtr.Zero)
                return null;
            int count = res.ToInt32();
            if (count <= 0) return Array.Empty<Drawing.Rectangle>();
            if (count > 500) count = 500;
            var origin = new NativeMethods.POINT { X = 0, Y = 0 };
            if (!ClientToScreen(lv, ref origin)) return null;
            var list = new List<Drawing.Rectangle>(count);
            byte[] init = new byte[16];
            BitConverter.GetBytes(LVIR_BOUNDS).CopyTo(init, 0);
            for (int i = 0; i < count; i++)
            {
                IntPtr wr;
                if (!WriteProcessMemory(procHandle, remoteBuf, init, new IntPtr(init.Length), out wr)) { memoryFailed = true; return null; }
                if (SendMessageTimeout(lv, LVM_GETITEMRECT, new IntPtr(i), remoteBuf, 2, 100, out res) == IntPtr.Zero)
                    continue;
                byte[] outBuf = new byte[16];
                IntPtr rd;
                if (!ReadProcessMemory(procHandle, remoteBuf, outBuf, new IntPtr(outBuf.Length), out rd)) { memoryFailed = true; return null; }
                int left = BitConverter.ToInt32(outBuf, 0);
                int top = BitConverter.ToInt32(outBuf, 4);
                int right = BitConverter.ToInt32(outBuf, 8);
                int bottom = BitConverter.ToInt32(outBuf, 12);
                if (right <= left || bottom <= top) continue;
                list.Add(Drawing.Rectangle.FromLTRB(left + origin.X, top + origin.Y, right + origin.X, bottom + origin.Y));
            }
            return list.Count > 0 ? list.ToArray() : null;
        }

        private static bool TestCore(int x, int y)
        {
            try
            {
                if (!IsDesktopUnderCursor(x, y)) return false;
                if (!EnsureTarget()) return false;
                byte[] buf = new byte[32];
                BitConverter.GetBytes(x).CopyTo(buf, 0);
                BitConverter.GetBytes(y).CopyTo(buf, 4);
                BitConverter.GetBytes(0).CopyTo(buf, 8);
                BitConverter.GetBytes(-1).CopyTo(buf, 12);
                IntPtr wr;
                if (!WriteProcessMemory(_procHandle, _remoteBuf, buf, new IntPtr(buf.Length), out wr)) { Reset(); return false; }
                IntPtr res;
                IntPtr ok = SendMessageTimeout(_listView, LVM_HITTEST, IntPtr.Zero, _remoteBuf, 2, 60, out res);
                if (ok == IntPtr.Zero) return false;
                byte[] outBuf = new byte[32];
                IntPtr rd;
                if (!ReadProcessMemory(_procHandle, _remoteBuf, outBuf, new IntPtr(outBuf.Length), out rd)) { Reset(); return false; }
                uint flags = BitConverter.ToUInt32(outBuf, 8);
                int iItem = BitConverter.ToInt32(outBuf, 12);
                return iItem >= 0 && (flags & (LVHT_ONITEMICON | LVHT_ONITEMLABEL | LVHT_ONITEMSTATEICON)) != 0;
            }
            catch { return false; }
        }

        private static bool IsDesktopUnderCursor(int x, int y)
        {
            IntPtr h = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = x, Y = y });
            if (h == IntPtr.Zero) return false;
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            // 网格调试层/壁纸窗口属于本进程时，图标列表在其下方，继续做命中测试
            if (pid == (uint)Process.GetCurrentProcess().Id) return true;
            IntPtr root = NativeMethods.GetAncestor(h, NativeMethods.GA_ROOT);
            string cls = NativeMethods.ClassName(root == IntPtr.Zero ? h : root);
            return cls == "Progman" || cls == "WorkerW";
        }

        private static bool EnsureTarget()
        {
            if (_listView != IntPtr.Zero && NativeMethods.IsWindow(_listView)
                && _procHandle != IntPtr.Zero && _remoteBuf != IntPtr.Zero)
            {
                return true;
            }
            Reset();
            IntPtr lv = FindDesktopListView();
            if (lv == IntPtr.Zero) return false;
            uint pid;
            GetWindowThreadProcessId(lv, out pid);
            IntPtr h = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_QUERY_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return false;
            IntPtr mem = VirtualAllocEx(h, IntPtr.Zero, new IntPtr(64), MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (mem == IntPtr.Zero) { CloseHandle(h); return false; }
            _listView = lv;
            _procHandle = h;
            _remoteBuf = mem;
            return true;
        }

        private static IntPtr FindDesktopListView()
        {
            IntPtr found = IntPtr.Zero;
            NativeMethods.EnumWindows((top, l) =>
            {
                IntPtr dv = NativeMethods.FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (dv != IntPtr.Zero)
                {
                    IntPtr lv = NativeMethods.FindWindowEx(dv, IntPtr.Zero, "SysListView32", null);
                    if (lv != IntPtr.Zero) { found = lv; return false; }
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public static void Cleanup() => Reset();

        private static void Reset()
        {
            try
            {
                if (_remoteBuf != IntPtr.Zero && _procHandle != IntPtr.Zero)
                    VirtualFreeEx(_procHandle, _remoteBuf, IntPtr.Zero, MEM_RELEASE);
            }
            catch { }
            try { if (_procHandle != IntPtr.Zero) CloseHandle(_procHandle); } catch { }
            _listView = IntPtr.Zero;
            _procHandle = IntPtr.Zero;
            _remoteBuf = IntPtr.Zero;
        }

        public static void ResetCache()
        {
            lock (IconRectsPublishSync)
            {
                _iconRectsVersion++;
                Volatile.Write(ref _iconRects, Array.Empty<Drawing.Rectangle>());
                _iconRectsTick = 0;
            }
            _lastX = -1;
            _lastY = -1;
            _lastTestTick = 0;
        }
    }
}
