#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace YiKouTianYa.Saver
{
    /// <summary>时间轴解析后的单帧：路径、停留时长与是否来自手动指定。</summary>
    internal sealed class ActionTimelineFrame
    {
        public string Path { get; set; } = "";
        public int HoldMs { get; set; }
        public bool IsExplicit { get; set; }
    }

    /// <summary>
    /// 动作时间轴解析：设置页与动态桌面共用同一套规则，统一按 25 帧/秒（40ms/帧）量化。
    /// 显式 frameHolds 优先，其余帧按名义权重分配 durationMs 剩余帧数；无 durationMs 时退回 frameMs/名义权重。
    /// </summary>
    internal static class ActionTimeline
    {
        public const int Fps = 25;
        public const int FrameMs = 1000 / Fps;
        public const int MinHoldFrames = 1;
        public const int MinHoldMs = FrameMs;

        public static int MsToFrames(int ms)
            => Math.Max(MinHoldFrames, (int)Math.Round(ms / (double)FrameMs, MidpointRounding.AwayFromZero));

        public static int FramesToMs(int frames)
            => Math.Max(MinHoldFrames, frames) * FrameMs;

        public static bool IsStaticFrame(string path, string staticPath)
            => staticPath.Length > 0 && string.Equals(path, staticPath, StringComparison.OrdinalIgnoreCase);

        /// <summary>去掉静态主画面帧并去重，只保留参与计时的帧。</summary>
        public static List<string> TimelineFrames(IEnumerable<string> frames, string staticPath)
        {
            var list = new List<string>();
            foreach (string f in frames)
            {
                if (IsStaticFrame(f, staticPath)) continue;
                if (list.Any(p => string.Equals(p, f, StringComparison.OrdinalIgnoreCase))) continue;
                list.Add(f);
            }
            return list;
        }

        /// <summary>待机动作组的名义权重：伸懒腰帧 &gt; 待机表情帧 &gt; 托腮帧，其他默认按托腮帧时长。</summary>
        public static Func<string, int> BuildIdleWeight(ActionManifest manifest, string mediaDir)
        {
            var exprSet = new HashSet<string>(manifest.ResolveList(manifest.IdleExpressionFrames), StringComparer.OrdinalIgnoreCase);
            string stretchDir = SafeFullPath(Path.Combine(mediaDir, "stretch_seq"));
            string thinkDir = SafeFullPath(Path.Combine(mediaDir, "think_seq"));
            int stretchMs = Math.Max(50, manifest.Timings.StretchFrameMs);
            int exprMs = Math.Max(50, manifest.Timings.IdleExpressionMs);
            int thinkMs = Math.Max(50, manifest.Timings.ThinkFrameMs);
            return frame =>
            {
                string dir = "";
                try { dir = Path.GetDirectoryName(frame) ?? ""; } catch { }
                if (stretchDir.Length > 0 && string.Equals(dir, stretchDir, StringComparison.OrdinalIgnoreCase)) return stretchMs;
                if (exprSet.Contains(frame)) return exprMs;
                if (thinkDir.Length > 0 && string.Equals(dir, thinkDir, StringComparison.OrdinalIgnoreCase)) return thinkMs;
                return thinkMs;
            };
        }

        private static string SafeFullPath(string path)
        {
            try { return Path.GetFullPath(path); } catch { return path; }
        }

        /// <summary>
        /// 解析逐帧停留（结果均为 FrameMs=40ms 的整数倍）：
        /// durationMs &gt; 0 时先把显式 frameHolds 记为固定帧数，剩余帧数按权重用最大余数法分给其余帧，每帧至少 1 帧；
        /// ignoreExplicit 用于计算「默认权重结果」，设置页据此判断哪些帧需要写入手动 frameHolds。
        /// </summary>
        public static List<ActionTimelineFrame> Resolve(
            IEnumerable<string> frames,
            IDictionary<string, int>? explicitHolds,
            int durationMs,
            int frameMs,
            Func<string, int>? weightOf,
            bool ignoreExplicit = false)
        {
            var list = new List<string>(frames);
            var result = new List<ActionTimelineFrame>();
            if (list.Count == 0) return result;

            var explicitFrames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (!ignoreExplicit && explicitHolds != null)
            {
                foreach (var pair in explicitHolds)
                {
                    if (pair.Value > 0) explicitFrames[pair.Key] = MsToFrames(pair.Value);
                }
            }

            Func<string, int> weight = weightOf ?? (f => frameMs > 0 ? frameMs : 450);
            int durationFrames = durationMs > 0 ? MsToFrames(durationMs) : 0;

            if (durationMs > 0)
            {
                durationFrames = Math.Max(durationFrames, list.Count);
                var freeIndices = new List<int>();
                var freeWeights = new List<double>();
                int fixedFrames = 0;
                var holdFrames = new int[list.Count];
                var explicitFlags = new bool[list.Count];

                for (int i = 0; i < list.Count; i++)
                {
                    if (explicitFrames.TryGetValue(list[i], out int ef))
                    {
                        holdFrames[i] = ef;
                        explicitFlags[i] = true;
                        fixedFrames += ef;
                    }
                    else
                    {
                        freeIndices.Add(i);
                        freeWeights.Add(Math.Max(1, weight(list[i])));
                    }
                }

                int remainingFrames = durationFrames - fixedFrames;
                if (freeIndices.Count > 0 && remainingFrames > 0)
                {
                    DistributeFramesByWeight(holdFrames, freeIndices, freeWeights, remainingFrames);
                }
                else
                {
                    // 没有可分配帧数：自由帧退回 frameMs 或名义权重对应的帧数
                    foreach (int idx in freeIndices)
                    {
                        int fallbackMs = frameMs > 0 ? frameMs : weight(list[idx]);
                        holdFrames[idx] = MsToFrames(fallbackMs);
                    }
                }

                for (int i = 0; i < list.Count; i++)
                {
                    result.Add(new ActionTimelineFrame
                    {
                        Path = list[i],
                        HoldMs = FramesToMs(holdFrames[i]),
                        IsExplicit = explicitFlags[i]
                    });
                }
                return result;
            }

            // 无 durationMs：显式优先，其余按 frameMs / 名义权重，并统一量化到 25 帧/秒
            foreach (string f in list)
            {
                if (explicitFrames.TryGetValue(f, out int ef))
                {
                    result.Add(new ActionTimelineFrame { Path = f, HoldMs = FramesToMs(ef), IsExplicit = true });
                }
                else
                {
                    int ms = frameMs > 0 ? frameMs : weight(f);
                    result.Add(new ActionTimelineFrame { Path = f, HoldMs = FramesToMs(MsToFrames(ms)) });
                }
            }
            return result;
        }

        /// <summary>最大余数法按权重分配整数帧：每帧至少 1 帧，合计精确等于 totalFrames。</summary>
        private static void DistributeFramesByWeight(int[] holdFrames, List<int> indices, List<double> weights, int totalFrames)
        {
            int n = indices.Count;
            if (n == 0) return;
            if (totalFrames < n)
            {
                for (int i = 0; i < n; i++) holdFrames[indices[i]] = MinHoldFrames;
                return;
            }
            double sumWeight = 0;
            for (int i = 0; i < n; i++) sumWeight += weights[i];
            if (sumWeight <= 0) sumWeight = n;

            double[] raw = new double[n];
            int[] assigned = new int[n];
            int used = 0;
            for (int i = 0; i < n; i++)
            {
                raw[i] = totalFrames * weights[i] / sumWeight;
                assigned[i] = Math.Max(MinHoldFrames, (int)Math.Floor(raw[i] + 1e-9));
                used += assigned[i];
            }

            int diff = totalFrames - used;
            if (diff > 0)
            {
                var order = Enumerable.Range(0, n)
                    .OrderByDescending(i => raw[i] - Math.Floor(raw[i] + 1e-9))
                    .ToList();
                int k = 0;
                while (diff > 0)
                {
                    assigned[order[k % n]]++;
                    diff--;
                    k++;
                }
            }
            else if (diff < 0)
            {
                var order = Enumerable.Range(0, n)
                    .OrderBy(i => raw[i] - Math.Floor(raw[i] + 1e-9))
                    .ToList();
                int guard = 0;
                int k = 0;
                while (diff < 0 && guard < n * 4)
                {
                    int idx = order[k % n];
                    if (assigned[idx] > MinHoldFrames)
                    {
                        assigned[idx]--;
                        diff++;
                    }
                    k++;
                    guard++;
                }
            }

            for (int i = 0; i < n; i++) holdFrames[indices[i]] = assigned[i];
        }
    }
}
