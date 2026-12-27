using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace YiKouTianYa.Saver
{
    /// <summary>设置页「套餐」标签展示的一个套餐选项。</summary>
    internal sealed class PlanOption
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        public string PriceText { get; set; } = "";
        public int ImageCount { get; set; }
        public string Summary { get; set; } = "";
        public string CountText => ImageCount + " 张";
    }

    /// <summary>套餐素材校验结果：启动时按素材目录核对分组文件、托腮注视角度档位与站立注视图是否齐全。</summary>
    internal sealed class PlanAudit
    {
        public string PlanKey { get; set; } = "";
        public string PlanName { get; set; } = "";
        public int CountedUnits { get; set; }
        public int ActualFiles { get; set; }
        public int AuxiliaryFiles { get; set; }
        public string Breakdown { get; set; } = "";
        public List<string> Issues { get; } = new List<string>();
        public bool Ok => Issues.Count == 0;

        public string ToLogLine()
        {
            return "plan=" + PlanKey + " 名称=" + PlanName
                + " 计数单元=" + CountedUnits + " 允许图片=" + ActualFiles
                + "（其中同角度细分/跨屏辅助=" + AuxiliaryFiles + "）"
                + " 分组=" + Breakdown
                + " 校验=" + (Ok ? "通过" : "异常" + Issues.Count + "项");
        }
    }

    /// <summary>
    /// 套餐素材目录（单一来源）：用「动作/表情分组 + 注视规则 + 套餐矩阵」声明每个套餐，不再手写零散文件集合和文案。
    /// 只过滤动态桌面实际可用的素材，不移动、不删除硬盘素材。
    /// 计数口径：动作/表情分组按文件数，托腮注视按主方向角度档位数（同一角度有多张细分文件不重复计数），
    /// 站立注视按文件数；跨屏九视角属于托腮/站立注视的辅助视角，按相同的角度键过滤但不单独计数。
    /// - 基础版（basic）：托腮动作 12 + 启动摆手 12 + 注视过渡 4 + 伸懒腰 14 + 击掌 5 + 咳嗽 5 + 听歌 25（含 7 张听歌注视、6 张听歌变体）+ 托腮注视 12 个主方向角度 + 站立注视 6 张 = 95。
    /// - 全屏幕版（fullscreen）：基础版 + 待机表情 5 张 + 站立注视补全 x0 列 8 张 = 108。
    /// - 实验室版（lab）：不过滤，保留当前全部素材（图片数量按实际目录统计）。
    /// </summary>
    internal static class PlanCatalog
    {
        public const string Basic = "basic";
        public const string Fullscreen = "fullscreen";
        public const string Lab = "lab";

        /// <summary>基础版 / 全屏幕版使用的 12 个托腮注视主方向角度键（均匀覆盖一圈，最大间隔 45°）。</summary>
        public static readonly string[] BasicAngleKeys =
        {
            "a01", "a02", "a04", "a05", "a06", "a08",
            "a09", "a10", "a12", "a13", "a14", "a16"
        };

        private static readonly string[] ThinkSeqFiles =
        {
            "think_seq/托腮_01_手放下.png",
            "think_seq/托腮_02_抬手.png",
            "think_seq/托腮_03_轻托.png",
            "think_seq/托腮_04_托腮浅笑.png",
            "think_seq/托腮_05_托腮平静.png",
            "think_seq/托腮_06_托腮轻抿.png",
            "think_seq/托腮_07_托腮垂眸.png",
            "think_seq/托腮_08_托腮出神.png",
            "think_seq/托腮_09_托腮歪头.png",
            "think_seq/托腮_10_托腮轻笑.png",
            "think_seq/托腮_11_托腮看向一侧.png",
            "think_seq/托腮_12_托腮主画面.png"
        };

        private static readonly string[] WaveSeqFiles =
        {
            "wave_seq/摆手_01_手从身侧抬起.png",
            "wave_seq/摆手_02_抬手.png",
            "wave_seq/摆手_03_摆手左.png",
            "wave_seq/摆手_04_摆手主画面.png",
            "wave_seq/摆手_05_摆手右.png",
            "wave_seq/摆手_06_手从脸侧放下.png",
            "wave_seq/摆手_07_手放下.png",
            "wave_seq/摆手_08_双手抬起.png",
            "wave_seq/摆手_09_手抬至胸前.png",
            "wave_seq/摆手_10_抬向脸侧.png",
            "wave_seq/摆手_11_手靠近下巴.png",
            "wave_seq/摆手_12_手移向下巴.png"
        };

        private static readonly string[] TransitionFiles =
        {
            "gaze_transition/不托腮_01_手离开下巴.png",
            "gaze_transition/不托腮_02_手放低.png",
            "gaze_transition/托腮_01_手抬起.png",
            "gaze_transition/托腮_02_手靠近下巴.png"
        };

        private static readonly string[] TopIdleFiles =
        {
            "01_待机_定妆.png",
            "02_待机_浅笑.png",
            "03_待机_垂眸.png",
            "04_待机_平静.png",
            "05_待机_文静.png"
        };

        private static readonly string[] StretchFiles =
        {
            "stretch_seq/伸懒腰_01_收回手准备.png",
            "stretch_seq/伸懒腰_02_抬手.png",
            "stretch_seq/伸懒腰_03_双臂开始上举.png",
            "stretch_seq/伸懒腰_04_双臂半举.png",
            "stretch_seq/伸懒腰_05_双臂继续上举.png",
            "stretch_seq/伸懒腰_06_伸展.png",
            "stretch_seq/伸懒腰_07_伸展顶点.png",
            "stretch_seq/伸懒腰_08_保持.png",
            "stretch_seq/伸懒腰_09_双臂开始下落.png",
            "stretch_seq/伸懒腰_10_双臂下落.png",
            "stretch_seq/伸懒腰_11_放松.png",
            "stretch_seq/伸懒腰_12_双手抬向胸前.png",
            "stretch_seq/伸懒腰_13_手抬至胸前.png",
            "stretch_seq/伸懒腰_14_手靠近下巴.png"
        };

        // 鼠标绕角色头部画圆触发的托腮环视序列（16 帧，顺时针 22.5°/帧）
        private static readonly string[] ThinkCircleFiles =
        {
            "think_circle_seq/托腮环视_01_正右.png",
            "think_circle_seq/托腮环视_02_右下偏右.png",
            "think_circle_seq/托腮环视_03_右下.png",
            "think_circle_seq/托腮环视_04_右下偏下.png",
            "think_circle_seq/托腮环视_05_正下.png",
            "think_circle_seq/托腮环视_06_左下偏下.png",
            "think_circle_seq/托腮环视_07_左下.png",
            "think_circle_seq/托腮环视_08_左下偏左.png",
            "think_circle_seq/托腮环视_09_正左.png",
            "think_circle_seq/托腮环视_10_左上偏左.png",
            "think_circle_seq/托腮环视_11_左上.png",
            "think_circle_seq/托腮环视_12_左上偏上.png",
            "think_circle_seq/托腮环视_13_正上.png",
            "think_circle_seq/托腮环视_14_右上偏上.png",
            "think_circle_seq/托腮环视_15_右上.png",
            "think_circle_seq/托腮环视_16_右上偏右.png"
        };

        private static readonly string[] FrownFiles =
        {
            "frown/frown_01.png",
            "frown/frown_02.png",
            "frown/frown_mild.png",
            "frown/mouth_press.png"
        };

        // 休息动作「击掌」：双手在胸前合十击掌
        private static readonly string[] ClapFiles =
        {
            "clap_seq/击掌_01_双手抬向胸前.png",
            "clap_seq/击掌_02_胸前合十.png",
            "clap_seq/击掌_03_双手分开.png",
            "clap_seq/击掌_04_胸前击掌.png",
            "clap_seq/击掌_05_双手放下.png"
        };

        // 单独动作「咳嗽」：两声咳嗽的角色动作，并串在「休息」动作的击掌与伸懒腰之间
        private static readonly string[] CoughFiles =
        {
            "cough_seq/咳嗽_01_抬手到嘴边.png",
            "cough_seq/咳嗽_02_第一次咳嗽.png",
            "cough_seq/咳嗽_03_第二次咳嗽.png",
            "cough_seq/咳嗽_04_回气.png",
            "cough_seq/咳嗽_05_放下手恢复.png"
        };

        // 休息后「听歌」与共享听歌分支动作帧：从屏幕下方拿出有线耳机→戴双耳→听歌→摘下右耳递向屏幕用户→收耳机待机
        private static readonly string[] ListenFiles = ListenAssets.AllPlanFiles;

        private static readonly string[] SleepFiles =
        {
            "sleep_seq/sleep_01_坐正.png",
            "sleep_seq/sleep_02_靠上椅背.png",
            "sleep_seq/sleep_03_闭眼.png",
            "sleep_seq/sleep_04_睡着.png",
            "sleep_seq/sleep_05_醒来.png"
        };

        private static readonly string[] BackdropFiles =
        {
            "backdrops/chair.png"
        };

        // 基础版 / 全屏幕版共用的 6 张站立注视图：x1、x5 两列各 3 张（取 y0 / y5 / y8 三行）
        private static readonly string[] BasicStandingGazeFiles =
        {
            "gaze/gaze_a07_x1y0.png",
            "gaze/gaze_a08c_x1y5.png",
            "gaze/gaze_a10c_x1y8.png",
            "gaze/gaze_a06b_x5y0.png",
            "gaze/gaze_a08_x5y5.png",
            "gaze/gaze_a11c_x5y8.png"
        };

        // 全屏幕版额外补全的 x0 列全部站立注视图（8 张），合计 14 张
        private static readonly string[] FullscreenExtraStandingGazeFiles =
        {
            "gaze/gaze_a07c_x0y0.png",
            "gaze/gaze_a07b_x0y2.png",
            "gaze/gaze_a07d_x0y3.png",
            "gaze/gaze_a08_x0y4.png",
            "gaze/gaze_a08b_x0y5.png",
            "gaze/gaze_a08d_x0y6.png",
            "gaze/gaze_a09c_x0y7.png",
            "gaze/gaze_a10_x0y8.png"
        };

        private static readonly string[] FullscreenStandingGazeFiles =
            BasicStandingGazeFiles.Concat(FullscreenExtraStandingGazeFiles).ToArray();

        private static string[] BuildStepFiles(string dir, string prefix, int count, int stepDeg)
        {
            var list = new string[count];
            for (int i = 0; i < count; i++)
            {
                list[i] = dir + "/" + prefix + (i * stepDeg).ToString("000") + ".png";
            }
            return list;
        }

        private static readonly string[] DragGazeFiles = BuildStepFiles("gaze_drag", "drag_", 12, 30);
        private static readonly string[] DragFrownFiles = BuildStepFiles("frown_drag", "frown_drag_", 12, 30);

        private sealed class PlanGroup
        {
            public string Key { get; set; } = "";
            public string Name { get; set; } = "";
            public string[] Files { get; set; } = Array.Empty<string>();
            /// <summary>未包含该分组时是否在套餐摘要里明确写出“不含…”，避免文案遗漏或误写。</summary>
            public bool MentionWhenExcluded { get; set; }
        }

        private static readonly PlanGroup[] Groups =
        {
            new PlanGroup { Key = "think", Name = "托腮动作", Files = ThinkSeqFiles },
            new PlanGroup { Key = "wave", Name = "启动摆手", Files = WaveSeqFiles },
            new PlanGroup { Key = "transition", Name = "注视过渡", Files = TransitionFiles },
            new PlanGroup { Key = "stretch", Name = "伸懒腰", Files = StretchFiles },
            new PlanGroup { Key = "clap", Name = "击掌", Files = ClapFiles },
            new PlanGroup { Key = "cough", Name = "咳嗽", Files = CoughFiles },
            new PlanGroup { Key = "listen", Name = "听歌", Files = ListenFiles },
            new PlanGroup { Key = "topIdle", Name = "待机表情", Files = TopIdleFiles, MentionWhenExcluded = true },
            new PlanGroup { Key = "thinkCircle", Name = "托腮环视", Files = ThinkCircleFiles, MentionWhenExcluded = true },
            new PlanGroup { Key = "frown", Name = "皱眉/抿嘴表情", Files = FrownFiles, MentionWhenExcluded = true },
            new PlanGroup { Key = "dragGaze", Name = "拖拽注视", Files = DragGazeFiles, MentionWhenExcluded = true },
            new PlanGroup { Key = "dragFrown", Name = "拖拽皱眉", Files = DragFrownFiles, MentionWhenExcluded = true },
            new PlanGroup { Key = "sleep", Name = "休眠", Files = SleepFiles },
            new PlanGroup { Key = "backdrop", Name = "背景道具", Files = BackdropFiles }
        };

        private sealed class PlanDefinition
        {
            public string Key { get; set; } = "";
            public string Name { get; set; } = "";
            public string PriceText { get; set; } = "";
            public string[] GroupKeys { get; set; } = Array.Empty<string>();
            public bool AllGroups { get; set; }
            public string[]? AngleKeys { get; set; }
            public string[]? StandingGazeFiles { get; set; }
            public string StandingCoverage { get; set; } = "";
        }

        private static readonly PlanDefinition[] Definitions =
        {
            new PlanDefinition
            {
                Key = Basic,
                Name = "基础版",
                PriceText = "30 元",
                GroupKeys = new[] { "think", "wave", "transition", "stretch", "clap", "cough", "listen" },
                AngleKeys = BasicAngleKeys,
                StandingGazeFiles = BasicStandingGazeFiles,
                StandingCoverage = "x1、x5 两列各 3 张"
            },
            new PlanDefinition
            {
                Key = Fullscreen,
                Name = "全屏幕版",
                PriceText = "约 36.5 元",
                GroupKeys = new[] { "think", "wave", "transition", "stretch", "clap", "cough", "listen", "topIdle" },
                AngleKeys = BasicAngleKeys,
                StandingGazeFiles = FullscreenStandingGazeFiles,
                StandingCoverage = "x0 列 8 张 + x1、x5 两列各 3 张"
            },
            new PlanDefinition
            {
                Key = Lab,
                Name = "实验室版",
                PriceText = "约 100 元",
                AllGroups = true,
                AngleKeys = null,
                StandingGazeFiles = null,
                StandingCoverage = "全部站立注视图"
            }
        };

        private static readonly Dictionary<string, PlanGroup> GroupByKey =
            Groups.ToDictionary(g => g.Key, StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, PlanDefinition> DefinitionByKey =
            Definitions.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, HashSet<string>> ActionSetByPlan = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, HashSet<string>> AngleKeySetByPlan = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, HashSet<string>> StandingGazeSetByPlan = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        static PlanCatalog()
        {
            foreach (var def in Definitions)
            {
                if (def.AllGroups) continue;
                var actionSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var groupKey in def.GroupKeys)
                {
                    if (GroupByKey.TryGetValue(groupKey, out var group))
                    {
                        foreach (var f in group.Files) actionSet.Add(f);
                    }
                }
                ActionSetByPlan[def.Key] = actionSet;
                AngleKeySetByPlan[def.Key] = new HashSet<string>(def.AngleKeys ?? BasicAngleKeys, StringComparer.OrdinalIgnoreCase);
                StandingGazeSetByPlan[def.Key] = new HashSet<string>(def.StandingGazeFiles ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            }
        }

        private static HashSet<string> BuildSet(IEnumerable<string> items)
            => new HashSet<string>(items, StringComparer.OrdinalIgnoreCase);

        public static string Normalize(string? planKey)
        {
            string key = (planKey ?? "").Trim().ToLowerInvariant();
            if (key == Basic || key == Fullscreen || key == Lab) return key;
            return Lab;
        }

        public static bool IsRestricted(string? planKey) => Normalize(planKey) != Lab;

        public static string DisplayName(string? planKey)
        {
            string key = Normalize(planKey);
            return DefinitionByKey.TryGetValue(key, out var def) ? def.Name : key;
        }

        public static bool IsBasicAngleKey(string? key)
            => key != null && BasicAngleKeys.Contains(key, StringComparer.OrdinalIgnoreCase);

        /// <summary>把绝对路径转为相对素材目录的 / 分隔路径；不在素材目录内时原样返回（替换分隔符）。</summary>
        public static string RelativePath(string mediaDir, string fullPath)
        {
            try
            {
                string root = Path.GetFullPath(mediaDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string full = Path.GetFullPath(fullPath);
                if (full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return full.Substring(root.Length + 1).Replace('\\', '/');
                return full.Replace('\\', '/');
            }
            catch
            {
                return (fullPath ?? "").Replace('\\', '/');
            }
        }

        private static string NormalizeRelative(string? relativePath)
            => (relativePath ?? "").TrimStart('/', '\\').Replace('\\', '/');

        /// <summary>判断相对素材目录的路径是否在套餐允许范围内（实验室版全部允许）。</summary>
        public static bool IsFileAllowed(string? planKey, string relativePath)
        {
            string plan = Normalize(planKey);
            string rel = NormalizeRelative(relativePath);
            if (rel.Length == 0) return false;
            if (plan == Lab) return true;
            if (!ActionSetByPlan.TryGetValue(plan, out var actionSet)) return false;

            if (rel.StartsWith("gaze/", StringComparison.OrdinalIgnoreCase))
            {
                return StandingGazeSetByPlan[plan].Contains(rel);
            }
            if (rel.StartsWith("gaze_think/", StringComparison.OrdinalIgnoreCase))
            {
                string rest = rel.Substring("gaze_think/".Length);
                if (rest.IndexOf('/') >= 0) return false;
                return IsAllowedAngleFile(plan, rest);
            }
            if (rel.StartsWith("gaze_cross/", StringComparison.OrdinalIgnoreCase))
            {
                // 跨屏九视角是注视系统的辅助视角：正面图 + 与套餐角度键一致的视角；按角度键过滤，不单独计数
                string rest = rel.Substring("gaze_cross/".Length);
                if (rest.IndexOf('/') >= 0) return false;
                if (string.Equals(rest, "gaze_front.png", StringComparison.OrdinalIgnoreCase)) return true;
                return IsAllowedAngleFile(plan, rest);
            }
            return actionSet.Contains(rel);
        }

        private static bool IsAllowedAngleFile(string plan, string fileName)
        {
            string key = GazeMap.AngleKeyFromName(Path.GetFileNameWithoutExtension(fileName));
            return key.Length > 0 && AngleKeySetByPlan[plan].Contains(key);
        }

        /// <summary>GazeAssetResolver 目录索引过滤：注视目录按套餐角度键/站立目录过滤，其余目录不限制。</summary>
        public static bool IsGazeResolverFileAllowed(string? planKey, string folderDir, string fileName)
        {
            string plan = Normalize(planKey);
            if (plan == Lab) return true;
            string folder = Path.GetFileName((folderDir ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.Equals(folder, "gaze", StringComparison.OrdinalIgnoreCase)
                || string.Equals(folder, "gaze_think", StringComparison.OrdinalIgnoreCase)
                || string.Equals(folder, "gaze_cross", StringComparison.OrdinalIgnoreCase))
            {
                return IsFileAllowed(plan, folder + "/" + (fileName ?? ""));
            }
            return true;
        }

        private static bool IsImageFile(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".webp" || ext == ".bmp" || ext == ".gif";
        }

        private static string ResolveMediaDir(string? mediaDir)
        {
            if (!string.IsNullOrWhiteSpace(mediaDir)) return mediaDir!.Trim();
            try { return AppPaths.DefaultMediaDir; } catch { return ""; }
        }

        /// <summary>按素材目录核对套餐：分组文件是否存在、托腮注视角度档位是否都能解析、站立注视图是否齐全，并统计实际允许图片数。</summary>
        public static PlanAudit Audit(string? mediaDir, string? planKey)
        {
            string plan = Normalize(planKey);
            var def = DefinitionByKey[plan];
            string dir = ResolveMediaDir(mediaDir);
            var audit = new PlanAudit { PlanKey = def.Key, PlanName = def.Name };

            if (!def.AllGroups)
            {
                var parts = new List<string>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int counted = 0;
                foreach (var groupKey in def.GroupKeys)
                {
                    if (!GroupByKey.TryGetValue(groupKey, out var group))
                    {
                        audit.Issues.Add("套餐引用了未知分组：" + groupKey);
                        continue;
                    }
                    counted += group.Files.Length;
                    parts.Add(group.Name + " " + group.Files.Length);
                    foreach (var f in group.Files)
                    {
                        if (!seen.Add(f)) audit.Issues.Add("素材重复出现在多个分组：" + f);
                        if (dir.Length > 0 && !File.Exists(Path.Combine(dir, f.Replace('/', Path.DirectorySeparatorChar))))
                            audit.Issues.Add("缺少分组素材：" + f);
                    }
                }

                var keys = def.AngleKeys ?? BasicAngleKeys;
                counted += keys.Length;
                parts.Add("托腮注视 " + keys.Length + " 档");
                if (dir.Length > 0)
                {
                    var keysFound = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    string thinkDir = Path.Combine(dir, "gaze_think");
                    if (Directory.Exists(thinkDir))
                    {
                        foreach (var f in Directory.EnumerateFiles(thinkDir))
                        {
                            string key = GazeMap.AngleKeyFromName(Path.GetFileNameWithoutExtension(f));
                            if (key.Length > 0) keysFound.Add(key);
                        }
                    }
                    foreach (var key in keys)
                    {
                        if (!keysFound.Contains(key)) audit.Issues.Add("gaze_think 缺少注视角度档：" + key);
                    }
                }

                var standing = def.StandingGazeFiles ?? Array.Empty<string>();
                counted += standing.Length;
                parts.Add("站立注视 " + standing.Length);
                foreach (var f in standing)
                {
                    if (dir.Length > 0 && !File.Exists(Path.Combine(dir, f.Replace('/', Path.DirectorySeparatorChar))))
                        audit.Issues.Add("缺少站立注视图：" + f);
                }
                audit.CountedUnits = counted;
                audit.Breakdown = string.Join(" + ", parts);
            }
            else
            {
                audit.Breakdown = "全部素材不过滤";
            }

            int actual = 0;
            if (dir.Length > 0 && Directory.Exists(dir))
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    if (!IsImageFile(f)) continue;
                    if (IsFileAllowed(plan, RelativePath(dir, f))) actual++;
                }
            }
            audit.ActualFiles = actual;
            if (def.AllGroups) audit.CountedUnits = actual;
            audit.AuxiliaryFiles = Math.Max(0, actual - audit.CountedUnits);
            return audit;
        }

        private static string BuildRestrictedSummary(PlanDefinition def)
        {
            var parts = new List<string>();
            foreach (var groupKey in def.GroupKeys)
            {
                if (!GroupByKey.TryGetValue(groupKey, out var group)) continue;
                parts.Add(group.Name + " " + group.Files.Length + " 张");
            }
            var keys = def.AngleKeys ?? BasicAngleKeys;
            parts.Add("托腮注视 " + keys.Length + " 个主方向角度（" + string.Join("、", keys) + "）");
            var standing = def.StandingGazeFiles ?? Array.Empty<string>();
            parts.Add("站立注视 " + standing.Length + " 张（" + def.StandingCoverage + "）");
            string summary = string.Join(" + ", parts) + "。";
            var excluded = Groups
                .Where(g => g.MentionWhenExcluded && !def.GroupKeys.Contains(g.Key, StringComparer.OrdinalIgnoreCase))
                .Select(g => g.Name)
                .ToList();
            if (excluded.Count > 0) summary += "不含" + string.Join("、", excluded) + "。";
            return summary;
        }

        private static string BuildLabSummary(string dir, PlanAudit audit)
        {
            var parts = new List<string>();
            foreach (var group in Groups)
            {
                parts.Add(group.Name + " " + group.Files.Length);
            }
            int CountDir(string name)
            {
                try
                {
                    string p = Path.Combine(dir, name);
                    if (dir.Length == 0 || !Directory.Exists(p)) return 0;
                    return Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).Count(IsImageFile);
                }
                catch { return 0; }
            }
            parts.Add("站立注视 " + CountDir("gaze"));
            parts.Add("托腮注视 " + CountDir("gaze_think"));
            parts.Add("跨屏九视角 " + CountDir("gaze_cross"));
            return "当前全部素材不过滤：共 " + audit.ActualFiles + " 张（" + string.Join("、", parts) + "）。";
        }

        /// <summary>按素材目录生成套餐选项：数量与摘要均由分组和实际素材自动计算，避免手写文案与实际白名单不一致。</summary>
        public static IReadOnlyList<PlanOption> GetOptions(string? mediaDir)
        {
            string dir = ResolveMediaDir(mediaDir);
            var list = new List<PlanOption>();
            foreach (var def in Definitions)
            {
                var audit = Audit(dir, def.Key);
                list.Add(new PlanOption
                {
                    Key = def.Key,
                    Name = def.Name,
                    PriceText = def.PriceText,
                    ImageCount = audit.CountedUnits,
                    Summary = def.AllGroups ? BuildLabSummary(dir, audit) : BuildRestrictedSummary(def)
                });
            }
            return list;
        }

        /// <summary>设置页套餐说明文案：由套餐矩阵与分组的“未包含提示”自动拼装，避免与白名单漂移。</summary>
        public static string BuildUsageNote()
        {
            var basic = DefinitionByKey[Basic];
            var full = DefinitionByKey[Fullscreen];
            var excluded = Groups
                .Where(g => g.MentionWhenExcluded
                    && !basic.GroupKeys.Contains(g.Key, StringComparer.OrdinalIgnoreCase)
                    && !full.GroupKeys.Contains(g.Key, StringComparer.OrdinalIgnoreCase))
                .Select(g => g.Name)
                .ToList();
            string note = "说明：套餐只过滤动态桌面可用的图片，不删除、不移动素材目录里的任何文件。"
                + "基础版含 " + BasicStandingGazeFiles.Length + " 张站立注视图（" + basic.StandingCoverage + "），"
                + "全屏幕版另补全 x0 列共 " + FullscreenStandingGazeFiles.Length + " 张站立注视图（" + full.StandingCoverage + "）；"
                + "基础版 / 全屏幕版按角度键过滤托腮注视与跨屏辅助视角。";
            if (excluded.Count > 0) note += "受限套餐不含：" + string.Join("、", excluded) + "；";
            note += "实验室版不过滤，保持当前全部素材。启动时会按素材目录自动核对各套餐的分组素材、注视角度档位与站立注视图，并在日志输出校验明细。";
            return note;
        }
    }
}
