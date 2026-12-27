using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Drawing = System.Drawing;
using YiKouTianYa.Saver;

internal static class Program
{
    private static int _failed;

    private static void Check(string name, bool ok)
    {
        if (ok) { Console.WriteLine("PASS " + name); return; }
        _failed++;
        Console.WriteLine("FAIL " + name);
    }

    private static int Main()
    {
        TestPolarAndAngle();
        TestStateMachine();
        TestClipResolver();
        TestAssetConsistency();
        Console.WriteLine(_failed == 0 ? "ALL PASS" : _failed + " FAILED");
        return _failed == 0 ? 0 : 1;
    }

    private static void TestPolarAndAngle()
    {
        var bounds = new Drawing.Rectangle(0, 0, 1600, 900);
        double anchorX = 0.74, anchorY = 0.19;
        int ax = (int)(1600 * anchorX);
        int ay = (int)(900 * anchorY);
        Check("grid constants 16x9 base -> 576", GazeMap.FineCols == 32 && GazeMap.FineRows == 18 && GazeMap.FineCols * GazeMap.FineRows == 576);
        Check("grid front deadzone", GazeMap.ComputeGridKey(bounds, ax, ay, anchorX, anchorY) == "");
        string right = GazeMap.ComputeGridKey(bounds, ax + 240, ay, anchorX, anchorY);
        Check("grid right non-empty", right.Length > 0);
        double rightAngle = GazeMap.AngleOfKey(right);
        Check("grid right angle near 0", rightAngle >= 0 && GazeMap.AngleDistance(rightAngle, 0) < 12);
        string left = GazeMap.ComputeGridKey(bounds, ax - 240, ay, anchorX, anchorY);
        double leftAngle = GazeMap.AngleOfKey(left);
        Check("grid left angle near 180", leftAngle >= 0 && GazeMap.AngleDistance(leftAngle, 180) < 12);

        // 设置页格键（ComputeCellKey）与运行时鼠标落点（ComputeGridKey）576 格逐格一致
        int mismatch = 0, frontCells = 0, emptyKeyCells = 0;
        for (int r = 1; r <= GazeMap.FineRows; r++)
        {
            for (int c = 1; c <= GazeMap.FineCols; c++)
            {
                string cellKey = GazeMap.ComputeCellKey(c, r, anchorX, anchorY);
                int px = bounds.Left + (int)((c - 0.5) / GazeMap.FineCols * bounds.Width);
                int py = bounds.Top + (int)((r - 0.5) / GazeMap.FineRows * bounds.Height);
                string runKey = GazeMap.ComputeGridKey(bounds, px, py, anchorX, anchorY);
                if (cellKey != runKey) mismatch++;
                if (cellKey.Length == 0) frontCells++;
                else if (GazeMap.AngleOfKey(cellKey) < 0 || cellKey.Length != 3 && !(cellKey.Length == 4 && "abcd".IndexOf(cellKey[3]) >= 0)) emptyKeyCells++;
            }
        }
        Check("576 grid settings==runtime", mismatch == 0);
        Check("576 grid has single front cell", frontCells == 1);
        Check("576 grid keys are 64-asset keys", emptyKeyCells == 0);

        string near64 = GazeMap.Nearest64Key("a02e");
        Check("nearest64 suffix e", near64.Length == 3 || near64.Length == 4);
        Check("nearest64 small error", GazeMap.AngleDistance(GazeMap.AngleOfKey("a02e"), GazeMap.AngleOfKey(near64)) < 10);
        string file = GazeMap.FileNameForKey("a02e");
        Check("file name angle+xy", file.StartsWith("gaze_a02e_x") && file.EndsWith(".png"));
    }

    private static void TestStateMachine()
    {
        var sm = new GazeStateMachine();
        sm.Schedule(GazeMode.Standing, "a09");
        Check("schedule pending", sm.HasPending && sm.PendingState == "a09");
        Check("commit pending", sm.CommitPending(out GazeMode old, out bool changed));
        Check("commit values", old == GazeMode.None && changed && sm.Mode == GazeMode.Standing && sm.State == "a09");
        sm.Schedule(GazeMode.Standing, "a09");
        sm.CommitPending(out _, out bool changedSame);
        Check("commit same not changed", !changedSame);
        sm.StartTransition(GazeMode.Thinking, new[] { "f1", "f2" });
        Check("transition active", sm.TransitionActive && sm.TransitionIndex == 0 && sm.TransitionTargetMode == GazeMode.Thinking);
        string? next = sm.AdvanceTransition(out bool finished);
        Check("transition next frame", next == "f2" && !finished);
        next = sm.AdvanceTransition(out finished);
        Check("transition finished", next == null && finished && !sm.TransitionActive);
        sm.Reset();
        Check("reset clears all", !sm.HasGaze && !sm.HasPending && !sm.TransitionActive);
    }

    private static void TestClipResolver()
    {
        var standing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["a01"] = "/gaze_a01_x15y7.png",
            ["a08"] = "/gaze_a08_x0y4.png"
        };
        var resolver = new GazeClipResolver(standing, Array.Empty<string>(), Path.GetTempPath(), (a, b) => a);
        Check("standing exact", resolver.FindGazeClip("a01") == "/gaze_a01_x15y7.png");
        Check("standing b fallback to base", resolver.FindGazeClip("a01b") == "/gaze_a01_x15y7.png");
        Check("standing c fallback to base", resolver.FindGazeClip("a08c") == "/gaze_a08_x0y4.png");
        Check("standing nearest fallback non-null", resolver.FindNearestGazeClip("a05") != null);

        string tmp = Path.Combine(Path.GetTempPath(), "yikou_gaze_test_" + Guid.NewGuid().ToString("N"));
        string thinkDir = Path.Combine(tmp, "gaze_think");
        Directory.CreateDirectory(thinkDir);
        try
        {
            string file = Path.Combine(thinkDir, GazeMap.FileNameForKey("a02"));
            File.WriteAllText(file, "x");
            GazeAssetResolver.ClearCache();
            var thinkResolver = new GazeClipResolver(standing, Array.Empty<string>(), tmp, (a, b) => a);
            Check("think front uses static", thinkResolver.ResolveThinkGazeClip("", "/static.png") == "/static.png");
            Check("think exact resolves cached index", thinkResolver.ResolveThinkGazeClip("a02", "/static.png") == file);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    private static string FindMediaDir()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var dir = new DirectoryInfo(start);
            for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "assets", "videos", "actions.json");
                if (File.Exists(candidate)) return Path.Combine(dir.FullName, "assets", "videos");
            }
        }
        return "";
    }

    private static string[] ReadStringArray(Dictionary<string, object> def, string key)
    {
        if (def.TryGetValue(key, out object? value) && value is object[] arr)
            return arr.Select(x => Convert.ToString(x) ?? "").Where(x => x.Length > 0).ToArray();
        return Array.Empty<string>();
    }

    private static Dictionary<string, int> ReadIntMap(Dictionary<string, object> def, string key)
    {
        var dict = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (def.TryGetValue(key, out object? value) && value is Dictionary<string, object> map)
        {
            foreach (var pair in map) dict[pair.Key] = Convert.ToInt32(pair.Value);
        }
        return dict;
    }

    private static int ReadInt(Dictionary<string, object> def, string key)
        => def.TryGetValue(key, out object? value) && value != null ? Convert.ToInt32(value) : 0;

    private static void CheckListenActionMatches(
        Dictionary<string, Dictionary<string, object>> actions,
        string name,
        string[] baseFrames,
        string[] variants)
    {
        if (!actions.TryGetValue(name, out var def))
        {
            Check(name + " actions.json 存在", false);
            return;
        }
        var frames = ReadStringArray(def, "frames");
        var expected = new HashSet<string>(baseFrames.Concat(variants), StringComparer.OrdinalIgnoreCase);
        Check(name + " actions.json 帧集合与运行时清单一致",
            frames.Length == expected.Count && frames.All(f => expected.Contains(f)));
        var frameList = frames.ToList();
        int waitIndex = frameList.FindIndex(f => string.Equals(f, baseFrames[4], StringComparison.OrdinalIgnoreCase));
        bool variantsAfterWait = waitIndex >= 0
            && variants.All(v => frameList.FindIndex(f => string.Equals(f, v, StringComparison.OrdinalIgnoreCase)) > waitIndex)
            && string.Equals(frameList[frameList.Count - 1], baseFrames[baseFrames.Length - 1], StringComparison.OrdinalIgnoreCase);
        Check(name + " 变体位于等待帧之后、收尾帧之前", variantsAfterWait);
    }

    private static void TestAssetConsistency()
    {
        string mediaDir = FindMediaDir();
        Check("actions.json found", mediaDir.Length > 0);
        if (mediaDir.Length == 0) return;

        var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        var root = serializer.DeserializeObject(File.ReadAllText(Path.Combine(mediaDir, "actions.json"), Encoding.UTF8))
            as Dictionary<string, object>;
        var actions = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
        if (root != null && root.TryGetValue("idleActions", out object? rawActions) && rawActions is object[] actionArr)
        {
            foreach (object item in actionArr)
            {
                if (item is Dictionary<string, object> def && def.TryGetValue("name", out object? n))
                    actions[Convert.ToString(n) ?? ""] = def;
            }
        }
        Check("actions.json parsed", actions.Count > 0);

        int missingFiles = 0, holdSumMismatch = 0, staleHoldKey = 0;
        foreach (var kv in actions)
        {
            var frames = ReadStringArray(kv.Value, "frames");
            var holds = ReadIntMap(kv.Value, "frameHolds");
            foreach (string f in frames)
            {
                string full = Path.Combine(mediaDir, f.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(full))
                {
                    missingFiles++;
                    Console.WriteLine("  missing frame: " + kv.Key + " -> " + f);
                }
            }
            foreach (string hk in holds.Keys)
            {
                if (!frames.Contains(hk, StringComparer.OrdinalIgnoreCase)) staleHoldKey++;
            }
            int duration = ReadInt(kv.Value, "durationMs");
            if (holds.Count > 0 && duration > 0 && holds.Count == frames.Length && frames.All(f => holds.ContainsKey(f)))
            {
                int sum = frames.Sum(f => holds[f]);
                if (sum != duration)
                {
                    holdSumMismatch++;
                    Console.WriteLine("  hold sum mismatch: " + kv.Key + " sum=" + sum + " duration=" + duration);
                }
            }
        }
        Check("all action frames exist", missingFiles == 0);
        Check("frameHolds keys belong to frames", staleHoldKey == 0);
        Check("explicit hold sums match durationMs", holdSumMismatch == 0);

        if (actions.TryGetValue(ActionNames.Rest, out var restDef) && actions.TryGetValue(ActionNames.Stretch, out var stretchDef))
        {
            var restHolds = ReadIntMap(restDef, "frameHolds");
            var stretchHolds = ReadIntMap(stretchDef, "frameHolds");
            var stretchFrames = ReadStringArray(stretchDef, "frames");
            int diffs = 0;
            foreach (string sf in stretchFrames)
            {
                if (!stretchHolds.TryGetValue(sf, out int sh)) { diffs++; continue; }
                if (!restHolds.TryGetValue(sf, out int rh) || rh != sh)
                {
                    diffs++;
                    Console.WriteLine("  rest/stretch hold mismatch: " + sf + " rest=" + rh + " stretch=" + sh);
                }
            }
            Check("休息伸懒腰段与伸懒腰时间轴一致", diffs == 0);
        }
        else
        {
            Check("休息与伸懒腰动作存在", false);
        }

        Check("ActionNames.Required 均存在", ActionNames.Required.All(actions.ContainsKey));

        CheckListenActionMatches(actions, ActionNames.SoloListen, ListenAssets.SoloFrames, ListenAssets.SoloVariants);
        CheckListenActionMatches(actions, ActionNames.TogetherListen, ListenAssets.TogetherFrames, ListenAssets.TogetherVariants);
        int missingGaze = ListenAssets.GazeFiles.Count(f => !File.Exists(Path.Combine(mediaDir, f.Replace('/', Path.DirectorySeparatorChar))));
        Check("听歌注视 7 张文件齐全", ListenAssets.GazeFiles.Length == 7 && missingGaze == 0);
        int disallowed = ListenAssets.AllPlanFiles.Count(f =>
            !PlanCatalog.IsFileAllowed(PlanCatalog.Basic, f) || !PlanCatalog.IsFileAllowed(PlanCatalog.Fullscreen, f));
        Check("PlanCatalog 基础版/全屏版允许全部听歌素材", disallowed == 0);
    }
}
