using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace YiKouTianYa.Saver
{
    /// <summary>动作帧时长参数（毫秒）；可由素材目录 actions.json 覆盖。</summary>
    internal sealed class ActionTiming
    {
        public int ThinkFrameMs { get; set; } = 450;
        public int StretchFrameMs { get; set; } = 650;
        public int StartupWaveFrameMs { get; set; } = 450;
        public int StartupWaveSingleMs { get; set; } = 2500;
        public int StartupDurationMs { get; set; } = 0;
        public int ClickHoldMinMs { get; set; } = 2400;
        public int ClickHoldMaxMs { get; set; } = 3600;
        public int ClickTransitionMs { get; set; } = 380;
        public int IdleExpressionMs { get; set; } = 1600;
        public int StretchHoldJitterMs { get; set; } = 100;
        public int GazeMinDwellMs { get; set; } = 100;
        public int ClickCooldownMs { get; set; } = 1100;
        /// <summary>启动摆手逐帧指定停留（相对路径 → 毫秒）；未指定的帧均分剩余时长。</summary>
        public Dictionary<string, int> StartupFrameHolds { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>待机随机动作组定义：名称、帧列表、可选背景叠加层、每帧时长与指定帧停留时长。</summary>
    internal sealed class IdleActionDef
    {
        public string Name { get; set; } = "";
        public string Background { get; set; } = "";
        /// <summary>播完本组后自动衔接的下一动作组名称（如伸懒腰 → 托腮）；为空则落到静态主画面。</summary>
        public string Next { get; set; } = "";
        public List<string> Frames { get; set; } = new List<string>();
        public List<List<string>> RandomPools { get; set; } = new List<List<string>>();
        public int FrameMs { get; set; }
        public int DurationMs { get; set; }
        /// <summary>仅由交互显式触发（如拖拽图标后的起身/切换区域/坐下），不参与待机随机轮播。</summary>
        public bool ManualOnly { get; set; }
        /// <summary>设置页停用：保留配置与列表项，但运行时不播放。</summary>
        public bool Disabled { get; set; }
        public Dictionary<string, int> FrameHolds { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>内置交互动作的状态：停用保留列表项，删除则从列表隐藏并同时停用。</summary>
    internal sealed class InteractionActionFlags
    {
        public bool Disabled { get; set; }
        public bool Deleted { get; set; }
    }

    internal sealed class InteractionActionsConfig
    {
        public InteractionActionFlags CrossGaze { get; set; } = new InteractionActionFlags();
        public InteractionActionFlags DragGaze { get; set; } = new InteractionActionFlags();
        public InteractionActionFlags DragFrown { get; set; } = new InteractionActionFlags();
        public InteractionActionFlags FrownExpressions { get; set; } = new InteractionActionFlags();

        public InteractionActionFlags Get(string key)
        {
            switch (key)
            {
                case ActionManifest.InteractionCrossGaze: return CrossGaze ?? (CrossGaze = new InteractionActionFlags());
                case ActionManifest.InteractionDragGaze: return DragGaze ?? (DragGaze = new InteractionActionFlags());
                case ActionManifest.InteractionDragFrown: return DragFrown ?? (DragFrown = new InteractionActionFlags());
                case ActionManifest.InteractionFrownExpressions: return FrownExpressions ?? (FrownExpressions = new InteractionActionFlags());
                default: return new InteractionActionFlags();
            }
        }
    }

    /// <summary>动作清单：显式声明启动/待机/随机切换/注视返回/点击过渡/点击池及间隔，未提供时回退旧目录扫描。</summary>
    internal sealed class ActionManifest
    {
        public const string InteractionCrossGaze = "crossGaze";
        public const string InteractionDragGaze = "dragGaze";
        public const string InteractionDragFrown = "dragFrown";
        public const string InteractionFrownExpressions = "frownExpressions";

        public string IdleStatic { get; set; } = "";
        /// <summary>设置页停用启动摆手：保留启动配置但不播放。</summary>
        public bool StartupDisabled { get; set; }
        /// <summary>内置交互动作（跨屏注视 / 拖拽图标注视 / 拖拽皱眉 / 皱眉抿嘴表情）的停用与删除状态。</summary>
        public InteractionActionsConfig Interactions { get; set; } = new InteractionActionsConfig();
        public List<string> Startup { get; set; } = new List<string>();
        public List<object> IdleActions { get; set; } = new List<object>();
        public List<string> IdleAction { get; set; } = new List<string>();
        public List<string> IdleExpressionFrames { get; set; } = new List<string>();
        public List<string> GazeReturn { get; set; } = new List<string>();
        public List<string> ClickTransitionOut { get; set; } = new List<string>();
        public List<string> ClickTransitionBack { get; set; } = new List<string>();
        public List<string> ClickPool { get; set; } = new List<string>();
        public int IdleSwitchMinSeconds { get; set; } = 120;
        public int IdleSwitchMaxSeconds { get; set; } = 300;
        public ActionTiming Timings { get; set; } = new ActionTiming();
        /// <summary>屏幕分区与图标互动布局：左右两区或左中右三区。</summary>
        public ScreenLayoutConfig ScreenLayout { get; set; } = new ScreenLayoutConfig();
        /// <summary>角色整体水平偏移（相对屏幕宽度比例，正值向右），用于校正素材人物偏左。</summary>
        public double CharacterOffsetX { get; set; } = 0.06;
        /// <summary>拖拽图标到角色位置时是否切换左/中/右分区；false 时关闭拖拽换区连锁。</summary>
        public bool DragZoneSwitch { get; set; } = true;

        public bool Exists { get; private set; }

        private string _baseDir = "";

        public static ActionManifest Load(string mediaDir)
        {
            var manifest = new ActionManifest { _baseDir = mediaDir };
            string path = Path.Combine(mediaDir, "actions.json");
            if (!File.Exists(path)) return manifest;
            try
            {
                var json = new JavaScriptSerializer();
                var loaded = json.Deserialize<ActionManifest>(File.ReadAllText(path, Encoding.UTF8));
                if (loaded == null) return manifest;
                loaded._baseDir = mediaDir;
                loaded.Exists = true;
                if (loaded.Startup == null) loaded.Startup = new List<string>();
                if (loaded.IdleActions == null) loaded.IdleActions = new List<object>();
                if (loaded.IdleAction == null) loaded.IdleAction = new List<string>();
                if (loaded.IdleExpressionFrames == null) loaded.IdleExpressionFrames = new List<string>();
                if (loaded.GazeReturn == null) loaded.GazeReturn = new List<string>();
                if (loaded.ClickTransitionOut == null) loaded.ClickTransitionOut = new List<string>();
                if (loaded.ClickTransitionBack == null) loaded.ClickTransitionBack = new List<string>();
                if (loaded.ClickPool == null) loaded.ClickPool = new List<string>();
                if (loaded.Timings == null) loaded.Timings = new ActionTiming();
                if (loaded.Interactions == null) loaded.Interactions = new InteractionActionsConfig();
                if (loaded.Interactions.CrossGaze == null) loaded.Interactions.CrossGaze = new InteractionActionFlags();
                if (loaded.Interactions.DragGaze == null) loaded.Interactions.DragGaze = new InteractionActionFlags();
                if (loaded.Interactions.DragFrown == null) loaded.Interactions.DragFrown = new InteractionActionFlags();
                if (loaded.Interactions.FrownExpressions == null) loaded.Interactions.FrownExpressions = new InteractionActionFlags();
                if (loaded.ScreenLayout == null) loaded.ScreenLayout = new ScreenLayoutConfig();
                loaded.ScreenLayout.Normalize();
                if (double.IsNaN(loaded.CharacterOffsetX) || double.IsInfinity(loaded.CharacterOffsetX)) loaded.CharacterOffsetX = 0.06;
                if (loaded.CharacterOffsetX < -0.3) loaded.CharacterOffsetX = -0.3;
                if (loaded.CharacterOffsetX > 0.3) loaded.CharacterOffsetX = 0.3;
                if (loaded.Timings.StartupFrameHolds == null) loaded.Timings.StartupFrameHolds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                if (loaded.Timings.ThinkFrameMs < 50) loaded.Timings.ThinkFrameMs = 450;
                if (loaded.Timings.StretchFrameMs < 50) loaded.Timings.StretchFrameMs = 650;
                if (loaded.Timings.StartupWaveFrameMs < 50) loaded.Timings.StartupWaveFrameMs = 450;
                if (loaded.Timings.StartupWaveSingleMs < 100) loaded.Timings.StartupWaveSingleMs = 2500;
                if (loaded.Timings.StartupDurationMs < 0) loaded.Timings.StartupDurationMs = 0;
                if (loaded.Timings.StartupDurationMs > 60000) loaded.Timings.StartupDurationMs = 60000;
                if (loaded.Timings.ClickTransitionMs < 50) loaded.Timings.ClickTransitionMs = 380;
                if (loaded.Timings.ClickHoldMinMs < 100) loaded.Timings.ClickHoldMinMs = 2400;
                if (loaded.Timings.ClickHoldMaxMs < loaded.Timings.ClickHoldMinMs)
                    loaded.Timings.ClickHoldMaxMs = loaded.Timings.ClickHoldMinMs;
                if (loaded.Timings.IdleExpressionMs < 100) loaded.Timings.IdleExpressionMs = 1600;
                if (loaded.Timings.StretchHoldJitterMs < 0) loaded.Timings.StretchHoldJitterMs = 0;
                if (loaded.Timings.StretchHoldJitterMs > 300) loaded.Timings.StretchHoldJitterMs = 300;
                if (loaded.Timings.GazeMinDwellMs < 10) loaded.Timings.GazeMinDwellMs = 100;
                if (loaded.Timings.ClickCooldownMs < 100) loaded.Timings.ClickCooldownMs = 1100;
                if (loaded.IdleSwitchMinSeconds < 10) loaded.IdleSwitchMinSeconds = 10;
                if (loaded.IdleSwitchMaxSeconds < loaded.IdleSwitchMinSeconds)
                    loaded.IdleSwitchMaxSeconds = loaded.IdleSwitchMinSeconds;
                return loaded;
            }
            catch (Exception ex)
            {
                Log.Error("读取动作清单 actions.json 失败，回退目录扫描", ex);
                return manifest;
            }
        }

        /// <summary>交互动作是否启用（停用或删除均视为关闭）。</summary>
        public bool IsInteractionEnabled(string key)
        {
            var flags = Interactions != null ? Interactions.Get(key) : null;
            return flags == null || (!flags.Disabled && !flags.Deleted);
        }

        public string Resolve(string relPath)
        {
            if (string.IsNullOrWhiteSpace(relPath)) return "";
            string p = relPath.Trim().Replace('/', Path.DirectorySeparatorChar);
            string full = Path.IsPathRooted(p) ? p : Path.Combine(_baseDir, p);
            try { return Path.GetFullPath(full); }
            catch { return full; }
        }

        /// <summary>启动摆手逐帧指定停留：把相对路径键解析为绝对路径，只保留正数时长。</summary>
        public Dictionary<string, int> ResolveStartupFrameHolds()
        {
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (Timings == null || Timings.StartupFrameHolds == null) return result;
            foreach (var pair in Timings.StartupFrameHolds)
            {
                if (pair.Value <= 0) continue;
                string full = Resolve(pair.Key);
                if (full.Length > 0) result[full] = pair.Value;
            }
            return result;
        }

        /// <summary>解析清单中的相对路径为绝对路径并去重；默认只保留存在的文件。</summary>
        public List<string> ResolveList(List<string>? items, bool onlyExisting = true)
        {
            var result = new List<string>();
            if (items == null) return result;
            foreach (string item in items)
            {
                string full = Resolve(item);
                if (full.Length == 0) continue;
                if (onlyExisting && !File.Exists(full)) continue;
                if (!result.Any(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase))) result.Add(full);
            }
            return result;
        }

        /// <summary>
        /// 解析待机随机动作组：兼容旧格式（帧路径数组）与新格式（{name, background, frames, frameMs, frameHolds} 对象）。
        /// frames/background 转为绝对路径且只保留存在的文件；frameHolds 的键转绝对路径。
        /// </summary>
        public List<IdleActionDef> ResolveIdleActions()
        {
            var defs = new List<IdleActionDef>();
            if (IdleActions == null) return defs;
            foreach (object item in IdleActions)
            {
                if (item == null) continue;
                string? text = item as string;
                if (text != null)
                {
                    // 允许直接写单帧路径
                    string single = Resolve(text);
                    if (single.Length > 0 && File.Exists(single))
                        defs.Add(new IdleActionDef { Frames = new List<string> { single } });
                    continue;
                }

                var map = item as IDictionary<string, object>;
                if (map == null && item is IDictionary raw)
                {
                    map = new Dictionary<string, object>();
                    foreach (DictionaryEntry entry in raw)
                    {
                        string? key = entry.Key as string;
                        if (key != null) map[key] = entry.Value;
                    }
                }
                if (map != null)
                {
                    var def = new IdleActionDef
                    {
                        Name = ToStringValue(GetMapValue(map, "name")),
                        Next = ToStringValue(GetMapValue(map, "next")),
                        FrameMs = ToIntValue(GetMapValue(map, "frameMs")),
                        DurationMs = ToIntValue(GetMapValue(map, "durationMs")),
                        ManualOnly = ToBoolValue(GetMapValue(map, "manualOnly")),
                        Disabled = ToBoolValue(GetMapValue(map, "disabled"))
                    };
                    if (def.DurationMs < 0) def.DurationMs = 0;
                    string bg = Resolve(ToStringValue(GetMapValue(map, "background")));
                    if (bg.Length > 0 && File.Exists(bg)) def.Background = bg;

                    object? framesValue = GetMapValue(map, "frames");
                    if (framesValue is IEnumerable frameItems && !(framesValue is string))
                        def.Frames = ResolveList(ToStringList(frameItems));
                    if (def.Frames.Count == 0) continue;

                    // 组内表情/姿态随机池：首次按 frames 顺序播放，后续在同一组内对池内帧随机重排
                    object? poolsValue = GetMapValue(map, "randomPools");
                    if (poolsValue is IEnumerable pools && !(poolsValue is string))
                    {
                        foreach (object poolObj in pools)
                        {
                            if (poolObj is IEnumerable poolItems && !(poolObj is string))
                            {
                                var pool = ResolveList(ToStringList(poolItems));
                                if (pool.Count > 1) def.RandomPools.Add(pool);
                            }
                        }
                    }

                    object? holdsValue = GetMapValue(map, "frameHolds");
                    if (holdsValue is IDictionary<string, object> holdsMap)
                    {
                        foreach (var pair in holdsMap)
                        {
                            int ms = ToIntValue(pair.Value);
                            string full = Resolve(pair.Key);
                            if (ms > 0 && full.Length > 0) def.FrameHolds[full] = ms;
                        }
                    }
                    else if (holdsValue is IDictionary rawHolds)
                    {
                        foreach (DictionaryEntry pair in rawHolds)
                        {
                            int ms = ToIntValue(pair.Value);
                            string full = Resolve(pair.Key as string ?? "");
                            if (ms > 0 && full.Length > 0) def.FrameHolds[full] = ms;
                        }
                    }
                    defs.Add(def);
                    continue;
                }

                if (item is IEnumerable list)
                {
                    // 旧格式：[帧路径, 帧路径...]
                    var frames = ResolveList(ToStringList(list));
                    if (frames.Count > 0) defs.Add(new IdleActionDef { Frames = frames });
                }
            }
            return defs;
        }

        private static object? GetMapValue(IDictionary<string, object> map, string key)
        {
            foreach (var pair in map)
            {
                if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase)) return pair.Value;
            }
            return null;
        }

        private static string ToStringValue(object? value)
        {
            return value == null ? "" : Convert.ToString(value) ?? "";
        }

        private static int ToIntValue(object? value)
        {
            if (value == null) return 0;
            try
            {
                if (value is string s) return int.TryParse(s, out int parsed) ? parsed : 0;
                return Convert.ToInt32(value);
            }
            catch { return 0; }
        }

        private static bool ToBoolValue(object? value)
        {
            if (value == null) return false;
            try
            {
                if (value is bool b) return b;
                string s = Convert.ToString(value) ?? "";
                return s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1";
            }
            catch { return false; }
        }

        private static List<string> ToStringList(IEnumerable items)
        {
            var list = new List<string>();
            foreach (object o in items)
            {
                string? s = o as string;
                if (s != null) list.Add(s);
            }
            return list;
        }
    }
}
