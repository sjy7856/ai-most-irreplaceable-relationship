using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace YiKouTianYa.Saver
{
    /// <summary>角色轮廓上的一个采样点：归一化坐标 (U,V) 与该处向外的法线方向 (Nx,Ny)。</summary>
    internal readonly struct ContourPoint
    {
        public readonly double U;
        public readonly double V;
        public readonly double Nx;
        public readonly double Ny;

        public ContourPoint(double u, double v, double nx, double ny)
        {
            U = u;
            V = v;
            Nx = nx;
            Ny = ny;
        }
    }

    /// <summary>角色轮廓信息：角色归一化包围盒、图片宽高比，以及按极角排序的轮廓点+外法线（不再保存位图遮罩，减少内存占用）。</summary>
    internal sealed class SilhouetteMaskInfo
    {
        public Rect Bounds { get; }
        public double Aspect { get; }
        public ContourPoint[] Contour { get; }

        public SilhouetteMaskInfo(Rect bounds, double aspect, ContourPoint[] contour)
        {
            Bounds = bounds;
            Aspect = aspect;
            Contour = contour;
        }
    }

    /// <summary>生成角色轮廓（透明素材直接取 alpha，不透明素材按行取左侧背景均值做差分），结果按 LRU 缓存并限制并发构建数量。</summary>
    internal static class SilhouetteMaskCache
    {
        private const int MaxCacheEntries = 32;
        private const int MaxPendingBuilds = 4;

        private sealed class SilhouetteCacheEntry
        {
            public string Key { get; }
            public SilhouetteMaskInfo? Info { get; }

            public SilhouetteCacheEntry(string key, SilhouetteMaskInfo? info)
            {
                Key = key;
                Info = info;
            }
        }

        private static readonly Dictionary<string, LinkedListNode<SilhouetteCacheEntry>> Cache =
            new Dictionary<string, LinkedListNode<SilhouetteCacheEntry>>(StringComparer.OrdinalIgnoreCase);
        private static readonly LinkedList<SilhouetteCacheEntry> Lru = new LinkedList<SilhouetteCacheEntry>();
        private static readonly Dictionary<string, Task<SilhouetteMaskInfo?>> Pending = new Dictionary<string, Task<SilhouetteMaskInfo?>>(StringComparer.OrdinalIgnoreCase);
        private static readonly object Sync = new object();
        // 每次 Clear 递增代次：旧代次仍在后台运行的任务完成后直接丢弃，避免污染新缓存
        private static int _generation;

        private static string MakeKey(string path)
        {
            try { var fi = new FileInfo(path); return path + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks; }
            catch { return path; }
        }

        public static void Clear()
        {
            lock (Sync)
            {
                _generation++;
                Cache.Clear();
                Lru.Clear();
                Pending.Clear();
            }
        }

        private static bool TryGetCachedLocked(string key, out SilhouetteMaskInfo? info)
        {
            if (Cache.TryGetValue(key, out var node))
            {
                info = node.Value.Info;
                // 命中即移到链表头，实现 LRU 淘汰
                Lru.Remove(node);
                Lru.AddFirst(node);
                return true;
            }
            info = null;
            return false;
        }

        private static void StoreLocked(string key, SilhouetteMaskInfo? info)
        {
            if (Cache.TryGetValue(key, out var existing))
            {
                Lru.Remove(existing);
                Cache.Remove(key);
            }
            var node = Lru.AddFirst(new SilhouetteCacheEntry(key, info));
            Cache[key] = node;
            while (Lru.Count > MaxCacheEntries)
            {
                var last = Lru.Last;
                if (last == null) break;
                Lru.RemoveLast();
                Cache.Remove(last.Value.Key);
            }
        }

        /// <summary>在线程池提前生成轮廓，供图片切换后首次发射气泡使用，避免 UI 线程同步解码卡顿。</summary>
        public static void Prefetch(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            string key = MakeKey(path);
            lock (Sync)
            {
                if (Cache.ContainsKey(key) || Pending.ContainsKey(key)) return;
                // 同时构建数量受限：快速连续切帧时不堆积过多后台解码任务抢占 CPU
                if (Pending.Count >= MaxPendingBuilds) return;
                StartBuildLocked(path, key);
            }
        }

        /// <summary>立即读取已缓存轮廓；未生成时在线程池启动生成并返回 false（本轮跳过气泡出生，不阻塞 UI）。</summary>
        public static bool TryGetReady(string path, out SilhouetteMaskInfo? info)
        {
            info = null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return true;
            string key = MakeKey(path);
            lock (Sync)
            {
                if (TryGetCachedLocked(key, out info)) return true;
                if (!Pending.ContainsKey(key) && Pending.Count < MaxPendingBuilds) StartBuildLocked(path, key);
                return false;
            }
        }

        private static void StartBuildLocked(string path, string key)
        {
            int generation = _generation;
            var task = Task.Run(() => Build(path));
            Pending[key] = task;
            task.ContinueWith(t =>
            {
                SilhouetteMaskInfo? result = null;
                try { if (t.Status == TaskStatus.RanToCompletion) result = t.Result; } catch { }
                lock (Sync)
                {
                    if (generation != _generation) return;
                    Pending.Remove(key);
                    StoreLocked(key, result);
                }
            }, TaskScheduler.Default);
        }

        /// <summary>同步获取轮廓（仅兼容旧调用/工具路径，主渲染流程使用 Prefetch + TryGetReady）。</summary>
        public static SilhouetteMaskInfo? Get(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            string key = MakeKey(path);
            Task<SilhouetteMaskInfo?>? task = null;
            lock (Sync)
            {
                if (TryGetCachedLocked(key, out var cached)) return cached;
                if (!Pending.TryGetValue(key, out task) || task == null)
                {
                    if (Pending.Count >= MaxPendingBuilds)
                    {
                        // 并发已满：同步接口直接生成，避免等待不到结果
                        var sync = Build(path);
                        StoreLocked(key, sync);
                        return sync;
                    }
                    StartBuildLocked(path, key);
                    Pending.TryGetValue(key, out task);
                }
            }
            if (task == null) return null;
            try { return task.Result; } catch { return null; }
        }

        private static Rect CalcBounds(int minX, int minY, int maxX, int maxY, int w, int h)
        {
            if (maxX < minX || maxY < minY) return new Rect(0, 0, 1, 1);
            return new Rect(
                minX / (double)w,
                minY / (double)h,
                (maxX - minX + 1) / (double)w,
                (maxY - minY + 1) / (double)h);
        }

        private static double[] BuildGaussianKernel(int radius, double sigma)
        {
            int size = radius * 2 + 1;
            var kernel = new double[size];
            double sum = 0;
            for (int i = 0; i < size; i++)
            {
                int d = i - radius;
                double v = Math.Exp(-(d * d) / (2.0 * sigma * sigma));
                kernel[i] = v;
                sum += v;
            }
            for (int i = 0; i < size; i++) kernel[i] /= sum;
            return kernel;
        }

        private static float[] SmoothAlpha(byte[] alpha, int w, int h)
        {
            const int radius = 3;
            const double sigma = 2.0;
            double[] kernel = BuildGaussianKernel(radius, sigma);
            float[] tmp = new float[w * h];
            float[] smooth = new float[w * h];
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    double sum = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int xx = x + k;
                        if (xx < 0) xx = 0;
                        else if (xx >= w) xx = w - 1;
                        sum += alpha[row + xx] * kernel[k + radius];
                    }
                    tmp[row + x] = (float)sum;
                }
            }
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    double sum = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int yy = y + k;
                        if (yy < 0) yy = 0;
                        else if (yy >= h) yy = h - 1;
                        sum += tmp[yy * w + x] * kernel[k + radius];
                    }
                    smooth[row + x] = (float)sum;
                }
            }
            return smooth;
        }

        /// <summary>在平滑 alpha 场（轮廓线）上取一点的外法线：等值线梯度垂直于轮廓曲线，指向内部，取反即向外。</summary>
        private static void AddSmoothContourPoint(List<ContourPoint> list, float[] field, int w, int h, int x, int y, double cx, double cy)
        {
            double A(int xx, int yy)
            {
                if (xx < 0 || yy < 0 || xx >= w || yy >= h) return 0.0;
                return field[yy * w + xx];
            }
            double left = A(x - 1, y), right = A(x + 1, y);
            double up = A(x, y - 1), down = A(x, y + 1);
            double ul = A(x - 1, y - 1), ur = A(x + 1, y - 1);
            double dl = A(x - 1, y + 1), dr = A(x + 1, y + 1);
            double gx = (ur + 2.0 * right + dr) - (ul + 2.0 * left + dl);
            double gy = (dl + 2.0 * down + dr) - (ul + 2.0 * up + ur);
            double len = Math.Sqrt(gx * gx + gy * gy);
            double u = (x + 0.5) / w;
            double v = (y + 0.5) / h;
            double nx, ny;
            if (len > 1e-4)
            {
                nx = -gx / len;
                ny = -gy / len;
            }
            else
            {
                nx = u - cx;
                ny = v - cy;
                double l2 = Math.Sqrt(nx * nx + ny * ny);
                if (l2 > 1e-6) { nx /= l2; ny /= l2; }
                else { nx = 0; ny = -1; }
            }
            // 用内外两点确认法线朝外：平滑场内部 alpha 高、外部低
            int ixIn = (int)Math.Round(x - nx * 2.0), iyIn = (int)Math.Round(y - ny * 2.0);
            int ixOut = (int)Math.Round(x + nx * 2.0), iyOut = (int)Math.Round(y + ny * 2.0);
            double inward = A(ixIn, iyIn), outward = A(ixOut, iyOut);
            if (inward < outward)
            {
                nx = -nx;
                ny = -ny;
            }
            list.Add(new ContourPoint(u, v, nx, ny));
        }

        /// <summary>
        /// 提取平滑角色轮廓线：先对 alpha 做高斯平滑滤掉发丝与像素锯齿，再按行取左右轮廓边界点，
        /// 用平滑 alpha 场的等值线梯度求轮廓曲线法线（而不是单像素差分法线）。
        /// 结果按像素等比坐标的极角排序，供调用方按扇区均匀取点，避免气泡聚集在一侧。
        /// </summary>
        private static ContourPoint[] BuildContour(byte[] alpha, int w, int h, Rect bounds, double aspect)
        {
            var list = new List<ContourPoint>();
            double cx = bounds.X + bounds.Width / 2.0;
            double cy = bounds.Y + bounds.Height / 2.0;
            float[] smooth = SmoothAlpha(alpha, w, h);
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                int leftX = -1, rightX = -1;
                for (int x = 0; x < w; x++)
                {
                    if (smooth[row + x] >= 128f)
                    {
                        if (leftX < 0) leftX = x;
                        rightX = x;
                    }
                }
                if (leftX < 0) continue;
                AddSmoothContourPoint(list, smooth, w, h, leftX, y, cx, cy);
                if (rightX != leftX)
                    AddSmoothContourPoint(list, smooth, w, h, rightX, y, cx, cy);
            }
            // 按像素等比坐标的极角排序（x 乘以宽高比），避免非正方形图片下扇区分配偏向
            double aspectSafe = aspect > 0.01 ? aspect : 1.0;
            list.Sort((a, b) =>
            {
                double aa = Math.Atan2(a.V - cy, (a.U - cx) * aspectSafe);
                double ab = Math.Atan2(b.V - cy, (b.U - cx) * aspectSafe);
                return aa.CompareTo(ab);
            });
            return list.ToArray();
        }

        private static SilhouetteMaskInfo? Build(string path)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                double aspect = bmp.PixelHeight > 0 ? bmp.PixelWidth / (double)bmp.PixelHeight : 1.0;

                double scale = Math.Min(1.0, 480.0 / Math.Max(1, bmp.PixelWidth));
                BitmapSource src = scale < 0.999
                    ? new TransformedBitmap(bmp, new ScaleTransform(scale, scale))
                    : bmp;
                var conv = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                int w = conv.PixelWidth, h = conv.PixelHeight;
                if (w <= 0 || h <= 0) return null;
                int stride = w * 4;
                byte[] px = new byte[stride * h];
                conv.CopyPixels(px, stride, 0);

                // 透明背景素材：直接使用 alpha 通道作为角色轮廓剪影，并计算不透明像素包围盒
                int transparentPixels = 0;
                int minX = w, minY = h, maxX = -1, maxY = -1;
                byte[] alphaMap = new byte[w * h];
                for (int y = 0; y < h; y++)
                {
                    int row = y * stride;
                    int arow = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        byte a = px[row + x * 4 + 3];
                        alphaMap[arow + x] = a;
                        if (a < 250) transparentPixels++;
                        if (a > 32)
                        {
                            if (x < minX) minX = x;
                            if (x > maxX) maxX = x;
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                        }
                    }
                }
                Rect alphaBounds = CalcBounds(minX, minY, maxX, maxY, w, h);
                if (transparentPixels > (w * h) / 50)
                {
                    var alphaContour = BuildContour(alphaMap, w, h, alphaBounds, aspect);
                    Log.Info("轮廓缓存 图片=" + Path.GetFileName(path) + " mask=" + w + "x" + h + " aspect=" + aspect.ToString("0.###") + " contour=" + alphaContour.Length + " 法线=平滑轮廓线");
                    return new SilhouetteMaskInfo(alphaBounds, aspect, alphaContour);
                }

                // 按行取左侧 22% 区域作为背景参考色（标准构图左侧为纯背景）
                int bgW = Math.Max(1, (int)(w * 0.22));
                double[] bgR = new double[h], bgG = new double[h], bgB = new double[h];
                for (int y = 0; y < h; y++)
                {
                    double sr = 0, sg = 0, sb = 0;
                    int row = y * stride;
                    for (int x = 0; x < bgW; x++)
                    {
                        int i = row + x * 4;
                        sb += px[i]; sg += px[i + 1]; sr += px[i + 2];
                    }
                    bgR[y] = sr / bgW; bgG[y] = sg / bgW; bgB[y] = sb / bgW;
                }

                Array.Clear(alphaMap, 0, alphaMap.Length);
                minX = w; minY = h; maxX = -1; maxY = -1;
                const double low = 0.095, high = 0.165;
                for (int y = 0; y < h; y++)
                {
                    int row = y * stride;
                    int arow = y * w;
                    double br = bgR[y], bg = bgG[y], bb = bgB[y];
                    for (int x = 0; x < w; x++)
                    {
                        int i = row + x * 4;
                        double dr = px[i + 2] - br, dg = px[i + 1] - bg, db = px[i] - bb;
                        double dist = Math.Sqrt(dr * dr + dg * dg + db * db) / 255.0;
                        double t = (dist - low) / (high - low);
                        if (t < 0) t = 0;
                        if (t > 1) t = 1;
                        t = t * t * (3 - 2 * t);
                        byte a = (byte)Math.Round(t * 255);
                        alphaMap[arow + x] = a;
                        if (a > 32)
                        {
                            if (x < minX) minX = x;
                            if (x > maxX) maxX = x;
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                        }
                    }
                }
                Rect maskBounds = CalcBounds(minX, minY, maxX, maxY, w, h);
                var maskContour = BuildContour(alphaMap, w, h, maskBounds, aspect);
                Log.Info("轮廓缓存 图片=" + Path.GetFileName(path) + " mask=" + w + "x" + h + " aspect=" + aspect.ToString("0.###") + " contour=" + maskContour.Length + " 法线=平滑轮廓线");
                return new SilhouetteMaskInfo(maskBounds, aspect, maskContour);
            }
            catch (Exception ex)
            {
                Log.Error("生成角色轮廓遮罩失败 " + path, ex);
                return null;
            }
        }
    }
}
