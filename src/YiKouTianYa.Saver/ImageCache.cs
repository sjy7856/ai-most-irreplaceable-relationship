using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace YiKouTianYa.Saver
{
    /// <summary>静态图片解码缓存：内容键（路径+大小+修改时间+解码尺寸）、按估算像素内存预算做 LRU 淘汰，文件替换后可整体清空。</summary>
    internal static class ImageCache
    {
        // 像素内存预算（按解码后 4 字节/像素估算）与最大张数双重上限，避免多张高分辨率图片占满内存引发 GC 卡顿
        private const long MemoryBudgetBytes = 192L * 1024 * 1024;
        private const int MaxCount = 32;

        private sealed class CacheEntry
        {
            public string Key { get; }
            public BitmapImage Image { get; }
            public long Bytes { get; }

            public CacheEntry(string key, BitmapImage image, long bytes)
            {
                Key = key;
                Image = image;
                Bytes = bytes;
            }
        }

        private static readonly Dictionary<string, LinkedListNode<CacheEntry>> Items =
            new Dictionary<string, LinkedListNode<CacheEntry>>(StringComparer.OrdinalIgnoreCase);
        private static readonly LinkedList<CacheEntry> Lru = new LinkedList<CacheEntry>();
        private static readonly Dictionary<string, Task<BitmapImage>> Inflight = new Dictionary<string, Task<BitmapImage>>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, bool> AlphaFlags = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private static readonly object Sync = new object();
        private static long _approxBytes;
        // 解码目标尺寸（显示器最大物理宽高）：解码时按 cover 比例缩放且不放大原图，避免 4K/竖图全尺寸解码占用大量内存
        private static volatile int _decodeWidth;
        private static volatile int _decodeHeight;

        public static void SetDecodeSize(int width, int height)
        {
            int nextW = width > 0 ? width : 0;
            int nextH = height > 0 ? height : 0;
            lock (Sync)
            {
                if (_decodeWidth == nextW && _decodeHeight == nextH) return;
                _decodeWidth = nextW;
                _decodeHeight = nextH;
                Items.Clear();
                Lru.Clear();
                _approxBytes = 0;
            }
        }

        private static string KeyFor(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                return path + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks
                    + "|w" + _decodeWidth + "h" + _decodeHeight;
            }
            catch { return path; }
        }

        private static bool TryGetCachedLocked(string key, out BitmapImage? image)
        {
            if (Items.TryGetValue(key, out var node))
            {
                image = node.Value.Image;
                // 命中即移到链表头，实现 LRU 淘汰
                Lru.Remove(node);
                Lru.AddFirst(node);
                return true;
            }
            image = null;
            return false;
        }

        private static long EstimateBytes(BitmapImage image)
        {
            try
            {
                long w = Math.Max(1, image.PixelWidth);
                long h = Math.Max(1, image.PixelHeight);
                return w * h * 4;
            }
            catch { return 0; }
        }

        private static void StoreLocked(string key, BitmapImage image)
        {
            if (Items.TryGetValue(key, out var existing))
            {
                Lru.Remove(existing);
                Items.Remove(key);
                _approxBytes -= existing.Value.Bytes;
            }
            var node = Lru.AddFirst(new CacheEntry(key, image, EstimateBytes(image)));
            Items[key] = node;
            _approxBytes += node.Value.Bytes;
            // 至少保留最近一张（单张超大图超过预算时也保留），其余按最久未使用优先淘汰
            while (Lru.Count > 1 && (Lru.Count > MaxCount || _approxBytes > MemoryBudgetBytes))
            {
                var last = Lru.Last;
                if (last == null) break;
                Lru.RemoveLast();
                Items.Remove(last.Value.Key);
                _approxBytes -= last.Value.Bytes;
            }
        }

        /// <summary>异步解码/取缓存：界面线程可用它避免首帧解码阻塞窗口创建。</summary>
        public static Task<BitmapImage> LoadAsync(string path)
        {
            string key = KeyFor(path);
            Task<BitmapImage> task;
            lock (Sync)
            {
                if (TryGetCachedLocked(key, out var cached)) return Task.FromResult(cached!);
                if (!Inflight.TryGetValue(key, out task!)) task = StartDecodeLocked(path, key);
            }
            return task;
        }

        public static BitmapImage Load(string path)
        {
            return LoadAsync(path).GetAwaiter().GetResult();
        }

        /// <summary>命中已解码缓存时直接返回位图，供调用方跳过异步任务与线程切换开销。</summary>
        public static bool TryGetCached(string path, out BitmapImage? image)
        {
            string key = KeyFor(path);
            lock (Sync)
            {
                return TryGetCachedLocked(key, out image);
            }
        }

        /// <summary>后台预解码下一帧（不阻塞界面线程）：已缓存或正在解码的同路径直接跳过，并预热透明背景判断。</summary>
        public static void Prefetch(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            string key = KeyFor(path);
            lock (Sync)
            {
                if (Items.ContainsKey(key) || Inflight.ContainsKey(key)) return;
                StartDecodeLocked(path, key);
            }
            Task.Run(() =>
            {
                try { HasTransparentBackground(path); } catch { }
            });
        }

        // 调用方需持有 Sync 锁：先把任务登记到 Inflight，再让后台任务去解码
        private static Task<BitmapImage> StartDecodeLocked(string path, string key)
        {
            var task = Task.Run(() =>
            {
                try
                {
                    var bmp = Decode(path);
                    lock (Sync)
                    {
                        if (!Items.ContainsKey(key)) StoreLocked(key, bmp);
                        Inflight.Remove(key);
                    }
                    return bmp;
                }
                catch
                {
                    lock (Sync) Inflight.Remove(key);
                    throw;
                }
            });
            Inflight[key] = task;
            return task;
        }

        private static BitmapImage Decode(string path)
        {
            int screenW = _decodeWidth;
            int screenH = _decodeHeight;
            int decodeWidth = 0;
            if (screenW > 0 && screenH > 0)
            {
                try
                {
                    // 先读取图片头部尺寸，按 UniformToFill 覆盖屏幕的比例缩放；原图小于目标时保持原尺寸不放大
                    var probe = BitmapDecoder.Create(new Uri(path, UriKind.Absolute),
                        BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation,
                        BitmapCacheOption.None);
                    if (probe.Frames.Count > 0)
                    {
                        int sw = probe.Frames[0].PixelWidth;
                        int sh = probe.Frames[0].PixelHeight;
                        if (sw > 0 && sh > 0)
                        {
                            double cover = Math.Max(screenW / (double)sw, screenH / (double)sh);
                            if (cover < 0.999)
                                decodeWidth = Math.Max(1, (int)Math.Round(sw * cover));
                        }
                    }
                }
                catch { decodeWidth = 0; }
            }
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }

        public static void Preload(IEnumerable<string> paths)
        {
            foreach (string p in paths)
            {
                try { Load(p); } catch { }
            }
        }

        /// <summary>判断图片是否带透明背景（透明像素占比 > 2%），用于决定切换时是否需要避免透明叠图。</summary>
        public static bool HasTransparentBackground(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string key = KeyFor(path);
            lock (Sync)
            {
                if (AlphaFlags.TryGetValue(key, out bool cached)) return cached;
            }
            bool result = false;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bmp.DecodePixelWidth = 64;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                var conv = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
                int w = conv.PixelWidth, h = conv.PixelHeight;
                if (w > 0 && h > 0)
                {
                    int stride = w * 4;
                    byte[] px = new byte[stride * h];
                    conv.CopyPixels(px, stride, 0);
                    int transparent = 0;
                    for (int i = 3; i < px.Length; i += 4)
                    {
                        if (px[i] < 250) transparent++;
                    }
                    result = transparent > (px.Length / 4) / 50;
                }
            }
            catch { result = false; }
            lock (Sync) { AlphaFlags[key] = result; }
            return result;
        }

        public static void Clear()
        {
            lock (Sync)
            {
                Items.Clear();
                Lru.Clear();
                _approxBytes = 0;
                AlphaFlags.Clear();
            }
        }
    }
}
