using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace YiKouTianYa.Saver
{
    /// <summary>注视素材路径解析（运行时与设置页共用）：按角度键查找文件并回退基线档，以及站立正面素材定位。
    /// 目录内容按文件夹缓存索引，配置重载时调用 ClearCache 重建，避免鼠标每帧重复检查文件系统。</summary>
    internal static class GazeAssetResolver
    {
        private sealed class DirIndex
        {
            public Dictionary<string, string> Files { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public List<KeyValuePair<string, string>> CanonicalAngles { get; } = new List<KeyValuePair<string, string>>();
        }

        private static readonly object Sync = new object();
        private static readonly Dictionary<string, DirIndex> Indexes = new Dictionary<string, DirIndex>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> StandingFrontCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>素材目录或配置重载后清空路径索引缓存。</summary>
        public static void ClearCache()
        {
            lock (Sync)
            {
                Indexes.Clear();
                StandingFrontCache.Clear();
            }
        }

        private static DirIndex GetIndex(string folderDir, string planKey)
        {
            planKey = PlanCatalog.Normalize(planKey);
            string cacheKey = folderDir + "|" + planKey;
            lock (Sync)
            {
                if (Indexes.TryGetValue(cacheKey, out DirIndex? cached)) return cached;
            }
            var index = new DirIndex();
            try
            {
                if (Directory.Exists(folderDir))
                {
                    foreach (string file in Directory.EnumerateFiles(folderDir, "*.png", SearchOption.TopDirectoryOnly)
                        .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
                    {
                        string name = Path.GetFileName(file);
                        if (!PlanCatalog.IsGazeResolverFileAllowed(planKey, folderDir, name)) continue;
                        index.Files[name] = file;
                        string key = GazeMap.AngleKeyFromName(Path.GetFileNameWithoutExtension(file));
                        if (key.Length > 0 && string.Equals(name, GazeMap.FileNameForKey(key), StringComparison.OrdinalIgnoreCase))
                            index.CanonicalAngles.Add(new KeyValuePair<string, string>(key, file));
                    }
                }
            }
            catch { }
            lock (Sync) { Indexes[cacheKey] = index; }
            return index;
        }

        /// <summary>在指定注视素材目录中解析角度键对应文件；优先精确键文件，其次该角度登记的区域图，再回退：基线键 -> 去掉 b/c/d 的基线档。
        /// planKey 用于套餐过滤（默认实验室版=不过滤，设置页预览走默认）。</summary>
        public static string FindFile(string folderDir, string key, string planKey = PlanCatalog.Lab)
        {
            if (string.IsNullOrEmpty(folderDir) || string.IsNullOrEmpty(key)) return "";
            DirIndex index = GetIndex(folderDir, planKey);
            // 精确角度键规范文件优先（gaze_{角度键}_{XY}.png）
            if (index.Files.TryGetValue(GazeMap.FileNameForKey(key), out string? exact)) return exact;
            var candidates = new List<string>();
            void Add(string k)
            {
                if (string.IsNullOrEmpty(k)) return;
                bool exists = false;
                foreach (string item in candidates)
                {
                    if (string.Equals(item, k, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
                }
                if (!exists) candidates.Add(k);
            }
            string baseKey = key;
            int us = key.IndexOf('_');
            if (us > 0) { baseKey = key.Substring(0, us); Add(baseKey); }
            if (baseKey.Length == 4 && (baseKey[3] == 'b' || baseKey[3] == 'c' || baseKey[3] == 'd'))
            {
                Add(baseKey.Substring(0, 3));
            }
            if (baseKey.Length == 4 && (baseKey[3] == 'e' || baseKey[3] == 'f' || baseKey[3] == 'g' || baseKey[3] == 'h'))
            {
                Add(GazeMap.Nearest64Key(baseKey));
            }
            foreach (string candidate in candidates)
            {
                if (index.Files.TryGetValue(GazeMap.FileNameForKey(candidate), out string? file)) return file;
            }
            return "";
        }

        /// <summary>与 FindFile 相同先按角度键回退；仍缺图时在目录内按环形角距选最近的角度键规范文件（与运行时 FindGazeClip 一致）。</summary>
        public static string FindFileNearest(string folderDir, string key, string planKey = PlanCatalog.Lab)
        {
            string direct = FindFile(folderDir, key, planKey);
            if (direct.Length > 0) return direct;
            double target = GazeMap.AngleOfKey(key);
            if (target < 0 || string.IsNullOrEmpty(folderDir)) return "";
            DirIndex index = GetIndex(folderDir, planKey);
            string bestFile = "";
            double bestDist = double.MaxValue;
            foreach (var pair in index.CanonicalAngles)
            {
                double a = GazeMap.AngleOfKey(pair.Key);
                if (a < 0) continue;
                double dist = GazeMap.AngleDistance(target, a);
                if (dist < bestDist - 0.001)
                {
                    bestDist = dist;
                    bestFile = pair.Value;
                }
            }
            return bestFile;
        }

        /// <summary>构建站立注视素材键→路径表（与 DesktopWindow.LoadGazeClips 相同规则：同键多文件时规范文件名优先），
        /// 供设置页预览与运行时共用同一个 GazeClipResolver，保证同格同图。</summary>
        public static Dictionary<string, string> BuildStandingClipMap(string folderDir, string planKey = PlanCatalog.Lab)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!Directory.Exists(folderDir)) return map;
                planKey = PlanCatalog.Normalize(planKey);
                foreach (string file in Directory.EnumerateFiles(folderDir, "*.png", SearchOption.TopDirectoryOnly)
                    .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
                {
                    string name = Path.GetFileName(file);
                    if (!PlanCatalog.IsGazeResolverFileAllowed(planKey, folderDir, name)) continue;
                    string baseName = Path.GetFileNameWithoutExtension(name);
                    string key = GazeMap.AngleKeyFromName(baseName);
                    if (key.Length == 0) key = GazeMap.DirectionKeyFromName(baseName);
                    if (key.Length == 0) continue;
                    bool isCanonical = string.Equals(name, GazeMap.FileNameForKey(key), StringComparison.OrdinalIgnoreCase);
                    if (!map.ContainsKey(key) || isCanonical) map[key] = file;
                }
            }
            catch { }
            return map;
        }

        /// <summary>站立正面素材：优先 01_待机_定妆.png，其次顶层名称含「待机」的第一张 png。</summary>
        public static string FindStandingFront(string mediaDir)
        {
            if (string.IsNullOrEmpty(mediaDir)) return "";
            lock (Sync)
            {
                if (StandingFrontCache.TryGetValue(mediaDir, out string? cached)) return cached;
            }
            string result = "";
            try
            {
                string prefer = Path.Combine(mediaDir, "01_待机_定妆.png");
                if (File.Exists(prefer)) result = prefer;
                else if (Directory.Exists(mediaDir))
                {
                    foreach (string file in Directory.EnumerateFiles(mediaDir, "*.png", SearchOption.TopDirectoryOnly)
                        .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
                    {
                        if (Path.GetFileName(file).Contains("待机")) { result = file; break; }
                    }
                }
            }
            catch { }
            if (result.Length > 0)
            {
                lock (Sync) { StandingFrontCache[mediaDir] = result; }
            }
            return result;
        }
    }
}
