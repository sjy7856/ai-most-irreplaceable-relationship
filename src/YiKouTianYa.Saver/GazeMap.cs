using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Drawing = System.Drawing;

namespace YiKouTianYa.Saver
{
    /// <summary>注视映射纯规则：16×9 基准网格每格再分 2×2 = 32×18（576 格）作为唯一模数；每格按格心相对面部锚点的方向映射到现有素材方向键。
    /// 设置页网格与运行时（鼠标落在哪一格）共用同一个 ComputeCellKey，确保所见即所得；与窗口/渲染解耦。</summary>
    internal static class GazeMap
    {
        // 角色面部锚点（占屏幕比例）与近距阈值；后续接入角色清单时可改为按角色传入
        public const double AnchorX = 0.68;
        public const double AnchorY = 0.19;
        public const double NearDistance = 5.0;

        // 16×9 基准网格；每格 2×2 细分为 32×18 = 576 格（唯一模数）
        public const int GridCols = 16;
        public const int GridRows = 9;
        public const int SubCols = 2;
        public const int SubRows = 2;
        public const int FineCols = GridCols * SubCols;
        public const int FineRows = GridRows * SubRows;

        // 正面死区（占屏幕比例）
        public const double FrontDeadZoneX = 0.022;
        public const double FrontDeadZoneY = 0.039;
        private const double AssetStepDegrees = 5.625;

        /// <summary>576 格统一映射：按格心相对面部锚点的方向落到 64 档素材键（a01~a16 + b/c/d）；正面死区返回空。
        /// 设置页网格与运行时都调用本方法，同格必然同键同图。</summary>
        public static string ComputeCellKey(int col, int row,
            double anchorX = AnchorX, double anchorY = AnchorY, double nearDistance = NearDistance)
        {
            if (col < 1) col = 1;
            if (col > FineCols) col = FineCols;
            if (row < 1) row = 1;
            if (row > FineRows) row = FineRows;
            double cx = (col - 0.5) / FineCols;
            double cy = (row - 0.5) / FineRows;
            double dx = cx - anchorX;
            double dy = cy - anchorY;
            if (Math.Abs(dx) < FrontDeadZoneX && Math.Abs(dy) < FrontDeadZoneY) return "";
            double angle = Math.Atan2(dy * FineRows, dx * FineCols) * 180.0 / Math.PI;
            if (angle < 0) angle += 360.0;
            int idx64 = (int)Math.Round(angle / AssetStepDegrees) % 64;
            return KeyFromIndex64(idx64);
        }

        /// <summary>运行时光标位置 → 所在 576 格（1 起）→ 统一映射键；previousKey/nearDistance 仅为保持调用签名兼容。</summary>
        public static string ComputeGridKey(Drawing.Rectangle bounds, int x, int y,
            double anchorX = AnchorX, double anchorY = AnchorY, double nearDistance = NearDistance, string previousKey = "")
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return "";
            double nx = (x - bounds.Left) / (double)bounds.Width;
            double ny = (y - bounds.Top) / (double)bounds.Height;
            int col = Math.Min(FineCols, (int)(Math.Max(0, Math.Min(0.999999, nx)) * FineCols)) + 1;
            int row = Math.Min(FineRows, (int)(Math.Max(0, Math.Min(0.999999, ny)) * FineRows)) + 1;
            return ComputeCellKey(col, row, anchorX, anchorY, nearDistance);
        }

        /// <summary>屏幕 576 格统一键（正式触发规则）。</summary>
        public static string ComputeZone(Drawing.Rectangle bounds, int x, int y,
            double anchorX = AnchorX, double anchorY = AnchorY, double nearDistance = NearDistance, string previousKey = "")
            => ComputeGridKey(bounds, x, y, anchorX, anchorY, nearDistance, previousKey);

        /// <summary>托腮注视格子键：与站立注视共用同一套 576 格 ComputeCellKey。</summary>
        public static string ComputeThinkCellKey(int col, int row,
            double anchorX = AnchorX, double anchorY = AnchorY, double nearDistance = NearDistance)
            => ComputeCellKey(col, row, anchorX, anchorY, nearDistance);

        public static string ComputeThinkZone(Drawing.Rectangle bounds, int x, int y,
            double anchorX = AnchorX, double anchorY = AnchorY, double nearDistance = NearDistance, string previousKey = "")
            => ComputeGridKey(bounds, x, y, anchorX, anchorY, nearDistance, previousKey);

        public static bool IsThinkRegionKey(string key)
            => !string.IsNullOrEmpty(key) && ThinkRegionAngles.ContainsKey(key);

        /// <summary>站立注视区域键：最左侧 5 列上中下 3 张 + 顶部 3 行（列 6~16）左中右 6 张（区域表可由 gaze_map.json 覆盖）。</summary>
        public static bool IsStandingRegionKey(string key)
            => !string.IsNullOrEmpty(key) && StandingRegionAngles.ContainsKey(key);

        /// <summary>从文件名（如 gaze_left_top）识别站立注视区域键。</summary>
        public static string StandingRegionKeyFromName(string rawName)
        {
            string n = rawName.ToLowerInvariant();
            if (n.StartsWith("gaze_")) n = n.Substring(5);
            return IsStandingRegionKey(n) ? n : "";
        }

        // 区域图登记到对应角度键：按生成提示词标注的角度量化到最近 5.625° 档（站立 top_right_down 约 3°→a01c）
        // 运行时可由 gaze_map.json 的 regions 覆盖（TryLoadCatalog），内置表作为缺失兜底
        private static Dictionary<string, string> StandingRegionAngles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "left_top", "a09c" },        // 约 188°
            { "left_mid", "a08" },         // 约 156°
            { "left_bottom", "a07c" },     // 约 138°
            { "top_left_up", "a10c" },     // 约 207°
            { "top_left_down", "a09" },    // 约 180°
            { "top_center_up", "a13" },    // 270°
            { "top_center_down", "a12" },  // 247.5°
            { "top_right_up", "a15b" },    // 约 325°
            { "top_right_down", "a01c" }   // 约 3°
        };

        private static Dictionary<string, string> ThinkRegionAngles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "left_top", "a11" },         // 225°
            { "left_mid", "a09" },         // 180°
            { "left_bottom", "a07" },      // 135°
            { "right_top", "a15" },        // 315°（右上方）
            { "right_mid", "a01" },        // 0°（正右）
            { "right_bottom", "a03" }      // 45°（右下方）
        };

        private static Dictionary<string, string> StandingAngleRegions = BuildAngleRegionMap(StandingRegionAngles);
        private static Dictionary<string, string> ThinkAngleRegions = BuildAngleRegionMap(ThinkRegionAngles);

        private static Dictionary<string, string> BuildAngleRegionMap(Dictionary<string, string> regionAngles)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in regionAngles)
            {
                if (!map.ContainsKey(kv.Value)) map[kv.Value] = kv.Key;
            }
            return map;
        }

        /// <summary>区域键对应的角度键（区域图登记到角度键）。</summary>
        public static string AngleKeyForRegion(string regionKey, bool isThink)
        {
            if (string.IsNullOrEmpty(regionKey)) return "";
            var map = isThink ? ThinkRegionAngles : StandingRegionAngles;
            return map.TryGetValue(regionKey, out var angle) ? (angle ?? "") : "";
        }

        /// <summary>角度键是否登记了对应区域图；返回区域键（如 top_right_up），没有则返回空。</summary>
        public static string RegionKeyForAngle(string angleKey, bool isThink)
        {
            if (string.IsNullOrEmpty(angleKey)) return "";
            var map = isThink ? ThinkAngleRegions : StandingAngleRegions;
            return map.TryGetValue(angleKey, out var region) ? (region ?? "") : "";
        }

        /// <summary>跨屏九视角：按鼠标在目标屏 3×3 九宫格的位置（col 0/1/2=左/中/右，row 0/1/2=上/中/下）
        /// 返回托腮注视角度键；空串表示正面（托腮主画面）。</summary>
        public static string CrossScreenViewKey(int col, int row)
        {
            if (col < 0) col = 0;
            else if (col > 2) col = 2;
            if (row < 0) row = 0;
            else if (row > 2) row = 2;
            switch (row * 3 + col)
            {
                case 0: return "a11"; // 左上 225°
                case 1: return "a13"; // 正上 270°
                case 2: return "a15"; // 右上 315°
                case 3: return "a09"; // 正左 180°
                case 4: return "";    // 正面（托腮主画面）
                case 5: return "a01"; // 正右 0°
                case 6: return "a07"; // 左下 135°
                case 7: return "a05"; // 正下 90°
                default: return "a03"; // 右下 45°
            }
        }

        /// <summary>跨屏九视角中文标签（用于日志/提示）。</summary>
        public static string CrossScreenViewLabel(string key)
        {
            switch (key)
            {
                case "a11": return "左上";
                case "a13": return "正上";
                case "a15": return "右上";
                case "a09": return "正左";
                case "": return "正面";
                case "a01": return "正右";
                case "a07": return "左下";
                case "a05": return "正下";
                case "a03": return "右下";
                default: return key;
            }
        }

        /// <summary>根据目标屏相对本屏的方位与鼠标在目标屏上的位置计算跨屏注视角度键（角色→鼠标真实方向）：
        /// 目标屏在右 → 鼠标上/中/下对应 右上 a15 / 正右 a01 / 右下 a03；
        /// 目标屏在左 → 左上 a11 / 正左 a09 / 左下 a07；
        /// 目标屏在上 → 鼠标左/中/右对应 左上 a11 / 正上 a13 / 右上 a15；
        /// 目标屏在下 → 左下 a07 / 正下 a05 / 右下 a03。</summary>
        public static string ComputeCrossScreenViewKey(Drawing.Rectangle watchBounds, Drawing.Rectangle targetBounds, int x, int y)
        {
            double dx = (targetBounds.Left + targetBounds.Width / 2.0) - (watchBounds.Left + watchBounds.Width / 2.0);
            double dy = (targetBounds.Top + targetBounds.Height / 2.0) - (watchBounds.Top + watchBounds.Height / 2.0);
            if (Math.Abs(dx) >= Math.Abs(dy))
            {
                int row = 1;
                if (targetBounds.Height > 0)
                {
                    row = (int)((long)(y - targetBounds.Top) * 3 / targetBounds.Height);
                    if (row < 0) row = 0;
                    else if (row > 2) row = 2;
                }
                if (dx >= 0) return row == 0 ? "a15" : (row == 1 ? "a01" : "a03");
                return row == 0 ? "a11" : (row == 1 ? "a09" : "a07");
            }
            else
            {
                int col = 1;
                if (targetBounds.Width > 0)
                {
                    col = (int)((long)(x - targetBounds.Left) * 3 / targetBounds.Width);
                    if (col < 0) col = 0;
                    else if (col > 2) col = 2;
                }
                if (dy >= 0) return col == 0 ? "a07" : (col == 1 ? "a05" : "a03");
                return col == 0 ? "a11" : (col == 1 ? "a13" : "a15");
            }
        }

        /// <summary>站立注视格子键：与托腮注视共用同一套 576 格 ComputeCellKey。</summary>
        public static string ComputeStandingCellKey(int col, int row,
            double anchorX = AnchorX, double anchorY = AnchorY, double nearDistance = NearDistance)
            => ComputeCellKey(col, row, anchorX, anchorY, nearDistance);

        public static string ComputeStandingZone(Drawing.Rectangle bounds, int x, int y,
            double anchorX = AnchorX, double anchorY = AnchorY, double nearDistance = NearDistance, string previousKey = "")
            => ComputeGridKey(bounds, x, y, anchorX, anchorY, nearDistance, previousKey);

        /// <summary>素材键回退分组（兼容旧 128 档细键命名：e/f/g/h 归并到最近粗档键，其余原样返回）。</summary>
        public static string FallbackGroupKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            string basePart = key;
            int us = key.IndexOf('_');
            if (us > 0) basePart = key.Substring(0, us);
            if (basePart.Length == 4 && (basePart[3] == 'e' || basePart[3] == 'f' || basePart[3] == 'g' || basePart[3] == 'h'))
            {
                string near64 = Nearest64Key(basePart);
                return near64.Length > 0 ? near64 : basePart;
            }
            return key;
        }

        /// <summary>鼠标悬浮角色时的格子键：与站立/托腮共用 576 格 ComputeCellKey（正面死区返回空，由调用方使用正面图）。</summary>
        public static string ComputeHoverKey(Drawing.Rectangle bounds, int x, int y,
            double anchorX = AnchorX, double anchorY = AnchorY, double nearDistance = NearDistance, string previousKey = "")
            => ComputeGridKey(bounds, x, y, anchorX, anchorY, nearDistance, previousKey);

        private static readonly string[] Tail128 = { "", "e", "c", "f", "b", "g", "d", "h" };

        public static string KeyFromIndex64(int idx64)
        {
            idx64 = ((idx64 % 64) + 64) % 64;
            int idx = idx64 / 4;
            int rem = idx64 % 4;
            string tail = rem == 1 ? "c" : rem == 2 ? "b" : rem == 3 ? "d" : "";
            return "a" + (idx + 1).ToString("00") + tail;
        }

        public static string KeyFromIndex128(int idx128)
        {
            idx128 = ((idx128 % 128) + 128) % 128;
            int idx = idx128 / 8;
            int rem = idx128 % 8;
            return "a" + (idx + 1).ToString("00") + Tail128[rem];
        }

        /// <summary>旧细键（e/f/g/h）回退到最近的素材方向键（兼容历史素材命名）。</summary>
        public static string Nearest64Key(string key)
        {
            double angle = AngleOfKey(key);
            if (angle < 0) return "";
            return KeyFromIndex64((int)Math.Round(angle / 5.625) % 64);
        }

        // 64 档角度键对应的规范 XY 坐标（内置兜底；运行时优先从素材目录 gaze_map.json 加载，见 TryLoadCatalog）
        private static string[] CanonicalXyNames =
        {
            "x15y7", "x15y6", "x14y6", "x15y5", "x15y4", "x14y4", "x15y3", "x15y2",
            "x15y1", "x15y0", "x14y0", "x13y1", "x13y0", "x12y3", "x12y0", "x12y1",
            "x11y0", "x10y0", "x9y0", "x8y0", "x7y0", "x6y0", "x5y0", "x3y0",
            "x1y0", "x0y0", "x0y2", "x0y3", "x0y4", "x1y5", "x0y5", "x0y6",
            "x1y7", "x0y7", "x6y7", "x9y7", "x0y8", "x2y8", "x10y7", "x6y8",
            "x7y8", "x5y8", "x8y8", "x9y8", "x11y7", "x10y8", "x4y8", "x11y8",
            "x3y8", "x15y8", "x1y8", "x12y8", "x13y6", "x14y5", "x13y5", "x13y8",
            "x12y6", "x14y3", "x14y8", "x12y7", "x13y4", "x14y2", "x13y7", "x14y7"
        };

        /// <summary>从素材目录的 gaze_map.json 加载规范 XY 表（素材方向键与规范 XY 由脚本与生图管线共用此文件）；
        /// 文件缺失或格式不符时保留内置表。返回是否加载成功。</summary>
        public static bool TryLoadCatalog(string mediaDir, out string message)
        {
            message = "";
            try
            {
                if (string.IsNullOrEmpty(mediaDir))
                {
                    message = "素材目录为空";
                    return false;
                }
                string path = Path.Combine(mediaDir, "gaze_map.json");
                if (!File.Exists(path))
                {
                    message = "未找到 gaze_map.json，使用内置规范 XY";
                    return false;
                }
                var serializer = new JavaScriptSerializer();
                var root = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
                object listObj;
                if (root == null || !root.TryGetValue("canonicalXy64", out listObj))
                {
                    message = "gaze_map.json 缺少 canonicalXy64";
                    return false;
                }
                var list = new List<string>();
                var arr = listObj as System.Collections.IEnumerable;
                if (arr != null)
                {
                    foreach (var item in arr)
                    {
                        if (item is string xy && xy.Length > 0) list.Add(xy);
                    }
                }
                if (list.Count != 64)
                {
                    message = "canonicalXy64 数量=" + list.Count + "（期望 64）";
                    return false;
                }
                CanonicalXyNames = list.ToArray();
                int regionCount = 0;
                object regionsObj;
                var regions = root.TryGetValue("regions", out regionsObj) ? regionsObj as Dictionary<string, object> : null;
                if (regions != null)
                {
                    object standingObj, thinkingObj;
                    Dictionary<string, string> standingMap, thinkingMap;
                    if (regions.TryGetValue("standing", out standingObj) && TryReadRegionMap(standingObj, out standingMap))
                    {
                        StandingRegionAngles = standingMap;
                        StandingAngleRegions = BuildAngleRegionMap(standingMap);
                        regionCount += standingMap.Count;
                    }
                    if (regions.TryGetValue("thinking", out thinkingObj) && TryReadRegionMap(thinkingObj, out thinkingMap))
                    {
                        ThinkRegionAngles = thinkingMap;
                        ThinkAngleRegions = BuildAngleRegionMap(thinkingMap);
                        regionCount += thinkingMap.Count;
                    }
                }
                message = "已加载 gaze_map.json（规范 XY 64 项" + (regionCount > 0 ? "，区域键 " + regionCount + " 项" : "") + "）";
                return true;
            }
            catch (Exception ex)
            {
                message = "加载 gaze_map.json 失败：" + ex.Message;
                return false;
            }
        }

        private static bool TryReadRegionMap(object? raw, out Dictionary<string, string> map)
        {
            map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var dict = raw as Dictionary<string, object>;
            if (dict == null) return false;
            foreach (var kv in dict)
            {
                if (!string.IsNullOrEmpty(kv.Key) && kv.Value is string angle && angle.Length > 0) map[kv.Key] = angle;
            }
            return map.Count > 0;
        }

        /// <summary>角度键对应的规范 XY 名称（如 a09c → x0y7）；无法解析返回空。</summary>
        public static string XyNameForKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            string basePart = key;
            int us = key.IndexOf('_');
            if (us > 0) basePart = key.Substring(0, us);
            if (!IsGazeAngleKey(basePart)) return "";
            int idx;
            if (!int.TryParse(basePart.Substring(1, 2), out idx)) return "";
            int off = 0;
            bool fine = false;
            if (basePart.Length == 4)
            {
                char tail = basePart[3];
                if (tail == 'c') off = 1;
                else if (tail == 'b') off = 2;
                else if (tail == 'd') off = 3;
                else if (tail == 'e' || tail == 'f' || tail == 'g' || tail == 'h') fine = true;
            }
            if (fine)
            {
                string near64 = Nearest64Key(basePart);
                return near64.Length > 0 ? XyNameForKey(near64) : "";
            }
            int i = (idx - 1) * 4 + off;
            return i >= 0 && i < CanonicalXyNames.Length ? CanonicalXyNames[i] : "";
        }

        /// <summary>日志显示名：角度键[规范XY]（如 a09c[x0y7]）；正面返回「正面」。</summary>
        public static string LogLabel(string key)
        {
            if (string.IsNullOrEmpty(key)) return "正面";
            string xy = XyNameForKey(key);
            return xy.Length > 0 ? key + "[" + xy + "]" : key;
        }

        /// <summary>注视文件名统一为 gaze_{角度键}_x{X}y{Y}.png（角度键用于回退，XY 为网格规范坐标）。</summary>
        public static string FileNameForKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return "待机正面";
            string xy = XyNameForKey(key);
            return xy.Length > 0 ? "gaze_" + key + "_" + xy + ".png" : "gaze_" + key + ".png";
        }

        /// <summary>把角度键（a01~a16 / aNNb / aNNc / aNNd，可带 _near/_far）解析为角度值：a01=正右=0°，顺时针每 22.5° 一档；无法解析返回 -1。</summary>
        public static double AngleOfKey(string key)
        {
            if (!IsGazeAngleKey(key)) return -1;
            string basePart = key;
            int us = key.IndexOf('_');
            if (us >= 0) basePart = key.Substring(0, us);
            int idx;
            if (!int.TryParse(basePart.Substring(1, 2), out idx)) return -1;
            double angle = (idx - 1) * 22.5;
            if (basePart.Length == 4)
            {
                char tail = basePart[3];
                if (tail == 'b') angle += 11.25;
                else if (tail == 'c') angle += 5.625;
                else if (tail == 'd') angle += 16.875;
                else if (tail == 'e') angle += 2.8125;
                else if (tail == 'f') angle += 8.4375;
                else if (tail == 'g') angle += 14.0625;
                else if (tail == 'h') angle += 19.6875;
            }
            return angle % 360.0;
        }

        /// <summary>两个角度（0~360）之间的最小环形角距。</summary>
        public static double AngleDistance(double a, double b)
        {
            double d = Math.Abs(a - b) % 360.0;
            return d > 180.0 ? 360.0 - d : d;
        }

        public static string DirectionKeyFromName(string rawName)
        {
            string n = rawName.ToLowerInvariant();
            if (n.Contains("左上") || n.Contains("upleft")) return "upleft";
            if (n.Contains("右上") || n.Contains("upright")) return "upright";
            if (n.Contains("左下") || n.Contains("downleft")) return "downleft";
            if (n.Contains("右下") || n.Contains("downright")) return "downright";
            if (n.Contains("左") || n.Contains("left")) return "left";
            if (n.Contains("右") || n.Contains("right")) return "right";
            if (n.Contains("上") || n.Contains("up")) return "up";
            if (n.Contains("下") || n.Contains("down")) return "down";
            return "";
        }

        public static string AngleKeyFromName(string rawName)
        {
            var m = Regex.Match(rawName.ToLowerInvariant(),
                @"(?:^|[_\-\s])a0?([1-9]|1[0-6])([bcdefgh])?(?:_(near|far))?(?:$|[_\-\s])");
            if (!m.Success) return "";
            int idx = int.Parse(m.Groups[1].Value);
            string mid = m.Groups[2].Success ? m.Groups[2].Value : "";
            string suffix = m.Groups[3].Success ? "_" + m.Groups[3].Value : "";
            return "a" + idx.ToString("00") + mid + suffix;
        }

        public static bool IsGazeAngleKey(string key)
        {
            if (string.IsNullOrEmpty(key) || key[0] != 'a') return false;
            string basePart = key;
            int us = key.IndexOf('_');
            if (us >= 0)
            {
                string suffix = key.Substring(us);
                if (suffix != "_near" && suffix != "_far") return false;
                basePart = key.Substring(0, us);
            }
            bool tail = basePart.Length == 4 && "bcdefgh".IndexOf(basePart[3]) >= 0;
            if (!tail && basePart.Length != 3) return false;
            int idx;
            return int.TryParse(basePart.Substring(1, 2), out idx) && idx >= 1 && idx <= 16;
        }
    }
}
