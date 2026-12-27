using System;
using System.Collections.Generic;
using System.IO;

namespace YiKouTianYa.Saver
{
    /// <summary>注视素材解析器：从 DesktopWindow 抽离站立/托腮角度键到图片路径的查找与缺图回退链，便于独立测试。</summary>
    internal sealed class GazeClipResolver
    {
        private readonly IReadOnlyDictionary<string, string> _standingClips;
        private readonly IReadOnlyList<string> _reactionClips;
        private readonly string _mediaDir;
        private readonly Func<int, int, int> _randomInt;
        private readonly string _planKey;

        public GazeClipResolver(IReadOnlyDictionary<string, string> standingClips,
            IReadOnlyList<string> reactionClips, string mediaDir, Func<int, int, int> randomInt,
            string planKey = PlanCatalog.Lab)
        {
            _standingClips = standingClips;
            _reactionClips = reactionClips;
            _mediaDir = mediaDir;
            _randomInt = randomInt;
            _planKey = PlanCatalog.Normalize(planKey);
        }

        public string ResolveThinkGazeClip(string direction, string thinkStaticPath)
        {
            if (direction.Length == 0) return thinkStaticPath;
            string dir = Path.Combine(_mediaDir, "gaze_think");
            string found = GazeAssetResolver.FindFile(dir, direction, _planKey);
            // 受限套餐（基础版/全屏幕版）只含部分角度键：精确/基线缺图时在套餐内按角度就近回退，避免露出套餐外素材
            if (found.Length == 0 && PlanCatalog.IsRestricted(_planKey))
                found = GazeAssetResolver.FindFileNearest(dir, direction, _planKey);
            return found;
        }

        // 跨屏九视角中仅保留复核有效素材（a07/a09/a11/a13）；a01/a03/a05/a15 判废并已删除，统一回退标准托腮注视。
        private static readonly HashSet<string> ValidCrossViewKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "a07", "a09", "a11", "a13"
        };

        /// <summary>跨屏注视：实验室版优先使用 gaze_cross 中复核有效的视角素材，
        /// 判废视角（a01/a03/a05/a15）、受限套餐或素材缺失时回退标准托腮注视素材（gaze_think）；正面取托腮主画面。</summary>
        public string ResolveCrossScreenGazeClip(string direction, string thinkStaticPath)
        {
            if (direction.Length == 0) return thinkStaticPath;
            if (!PlanCatalog.IsRestricted(_planKey) && ValidCrossViewKeys.Contains(direction))
            {
                string dir = Path.Combine(_mediaDir, "gaze_cross");
                string found = GazeAssetResolver.FindFile(dir, direction, _planKey);
                if (found.Length > 0) return found;
            }
            return ResolveThinkGazeClip(direction, thinkStaticPath);
        }

        /// <summary>拖拽图标专用注视素材目录 gaze_drag：按角度就近量化到 30° 档（drag_000.png、drag_030.png…），
        /// 缺图时回退日常托腮注视 gaze_think。</summary>
        public string ResolveDragGazeClip(string direction, string thinkStaticPath)
        {
            if (direction.Length == 0) return thinkStaticPath;
            double angle = GazeMap.AngleOfKey(direction);
            if (angle >= 0)
            {
                string dir = Path.Combine(_mediaDir, "gaze_drag");
                int bucket = ((int)Math.Round(angle / 30.0) * 30) % 360;
                int[] candidates = { bucket, (bucket + 30) % 360, (bucket + 330) % 360 };
                foreach (int b in candidates)
                {
                    string fileName = "drag_" + b.ToString("000") + ".png";
                    string file = Path.Combine(dir, fileName);
                    if (File.Exists(file) && PlanCatalog.IsFileAllowed(_planKey, "gaze_drag/" + fileName)) return file;
                }
            }
            return ResolveThinkGazeClip(direction, thinkStaticPath);
        }

        /// <summary>拖拽皱眉专用素材目录 frown_drag：原看向图标的方向朝用户回转一半后轻微皱眉，
        /// 按角度就近量化到 30° 档（frown_drag_000.png…），缺图时回退传入的兜底表情图。</summary>
        public string ResolveDragFrownClip(string direction, string fallbackPath)
        {
            double angle = GazeMap.AngleOfKey(direction);
            if (angle >= 0)
            {
                string dir = Path.Combine(_mediaDir, "frown_drag");
                int bucket = ((int)Math.Round(angle / 30.0) * 30) % 360;
                int[] candidates = { bucket, (bucket + 30) % 360, (bucket + 330) % 360 };
                foreach (int b in candidates)
                {
                    string fileName = "frown_drag_" + b.ToString("000") + ".png";
                    string file = Path.Combine(dir, fileName);
                    if (File.Exists(file) && PlanCatalog.IsFileAllowed(_planKey, "frown_drag/" + fileName)) return file;
                }
            }
            return fallbackPath;
        }

        public string? FindGazeClip(string direction) => FindGazeClipCore(direction, 0);

        private string? FindGazeClipCore(string direction, int depth)
        {
            if (string.IsNullOrEmpty(direction) || depth > 8) return null;
            if (_standingClips.TryGetValue(direction, out string? direct)) return direct;
            if (GazeMap.IsStandingRegionKey(direction))
            {
                string fallbackAngle = direction switch
                {
                    "left_top" => "a09",
                    "left_mid" => "a08",
                    "left_bottom" => "a07",
                    "top_left_up" => "a10",
                    "top_left_down" => "a09",
                    "top_center_up" => "a11",
                    "top_center_down" => "a09",
                    "top_right_up" => "a15",
                    "top_right_down" => "a01",
                    _ => ""
                };
                if (fallbackAngle.Length > 0) return FindGazeClipCore(fallbackAngle, depth + 1);
            }
            string angleKey = direction;
            int us = direction.IndexOf('_');
            if (us > 0)
            {
                angleKey = direction.Substring(0, us);
                if (_standingClips.TryGetValue(angleKey, out string? baseClip)) return baseClip;
                direction = angleKey;
            }
            if (direction.Length == 4 && direction[3] == 'b')
            {
                int halfIdx = int.Parse(direction.Substring(1, 2));
                string prevKey = "a" + halfIdx.ToString("00");
                string nextKey = "a" + (halfIdx % 16 + 1).ToString("00");
                if (_standingClips.TryGetValue(prevKey, out string? prevClip)) return prevClip;
                if (_standingClips.TryGetValue(nextKey, out string? nextClip)) return nextClip;
                direction = prevKey;
            }
            if (direction.Length == 4 && (direction[3] == 'e' || direction[3] == 'f' || direction[3] == 'g' || direction[3] == 'h'))
            {
                string near64 = GazeMap.Nearest64Key(direction);
                if (near64.Length > 0 && _standingClips.TryGetValue(near64, out string? nearClip)) return nearClip;
                return FindNearestGazeClip(direction);
            }
            if (direction.Length == 4 && (direction[3] == 'c' || direction[3] == 'd'))
            {
                int qIdx = int.Parse(direction.Substring(1, 2));
                string baseKey = "a" + qIdx.ToString("00");
                string halfKey = baseKey + "b";
                string nextBase = "a" + (qIdx % 16 + 1).ToString("00");
                if (direction[3] == 'c')
                {
                    if (_standingClips.TryGetValue(baseKey, out string? cBase)) return cBase;
                    if (_standingClips.TryGetValue(halfKey, out string? cHalf)) return cHalf;
                    if (_standingClips.TryGetValue(nextBase, out string? cNext)) return cNext;
                    direction = nextBase;
                }
                else
                {
                    if (_standingClips.TryGetValue(halfKey, out string? dHalf)) return dHalf;
                    if (_standingClips.TryGetValue(nextBase, out string? dNext)) return dNext;
                    if (_standingClips.TryGetValue(baseKey, out string? dBase)) return dBase;
                    direction = nextBase;
                }
            }
            if (GazeMap.IsGazeAngleKey(direction))
            {
                int idx = int.Parse(direction.Substring(1, 2));
                string? coarse = null;
                if (idx == 1 || idx == 2 || idx == 16) coarse = FindGazeClipCore("right", depth + 1);
                else if (idx >= 3 && idx <= 7) coarse = FindGazeClipCore("down", depth + 1);
                else if (idx >= 8 && idx <= 10) coarse = FindGazeClipCore("left", depth + 1);
                return coarse ?? FindNearestGazeClip(direction);
            }
            switch (direction)
            {
                case "upleft": return FindGazeClipCore("left", depth + 1);
                case "upright": return FindGazeClipCore("right", depth + 1);
                case "downleft": return FindGazeClipCore("left", depth + 1) ?? FindGazeClipCore("down", depth + 1);
                case "downright": return FindGazeClipCore("right", depth + 1) ?? FindGazeClipCore("down", depth + 1);
                case "up": return FindGazeClipCore("upleft", depth + 1) ?? FindGazeClipCore("upright", depth + 1);
                case "down": return FindGazeClipCore("downleft", depth + 1) ?? FindGazeClipCore("downright", depth + 1);
            }
            if (direction == "left" || direction == "right")
            {
                string keyEn = direction == "left" ? "left" : "right";
                string keyCn = direction == "left" ? "左" : "右";
                var matches = new List<string>();
                foreach (string p in _reactionClips)
                {
                    string name = Path.GetFileNameWithoutExtension(p).ToLowerInvariant();
                    if (name.Contains(keyEn) || name.Contains(keyCn)) matches.Add(p);
                }
                if (matches.Count > 0) return matches[_randomInt(0, matches.Count)];
            }
            return null;
        }

        public string? FindNearestGazeClip(string direction)
        {
            double target = GazeMap.AngleOfKey(direction);
            if (target < 0) return null;
            string? best = null;
            double bestDist = double.MaxValue;
            bool bestHasNear = false;
            foreach (var kv in _standingClips)
            {
                if (!GazeMap.IsGazeAngleKey(kv.Key)) continue;
                double angle = GazeMap.AngleOfKey(kv.Key);
                if (angle < 0) continue;
                double dist = GazeMap.AngleDistance(target, angle);
                bool hasNear = kv.Key.IndexOf('_') >= 0;
                if (dist < bestDist - 0.001 || (Math.Abs(dist - bestDist) <= 0.001 && !hasNear && bestHasNear))
                {
                    bestDist = dist;
                    best = kv.Value;
                    bestHasNear = hasNear;
                }
            }
            return best;
        }
    }
}
