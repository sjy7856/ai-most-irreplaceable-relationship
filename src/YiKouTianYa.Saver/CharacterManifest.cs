using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

namespace YiKouTianYa.Saver
{
    /// <summary>当前角色清单（素材目录下 manifest.json）；缺失时使用默认锚点，便于后续按角色标定面部位置。</summary>
    internal sealed class CharacterManifest
    {
        public string Name { get; set; } = "";
        public string Plan { get; set; } = "";
        public double AnchorX { get; set; } = GazeMap.AnchorX;
        public double AnchorY { get; set; } = GazeMap.AnchorY;
        public double NearDistance { get; set; } = GazeMap.NearDistance;

        public static CharacterManifest Load(string mediaDir)
        {
            var result = new CharacterManifest();
            try
            {
                string file = Path.Combine(mediaDir, "manifest.json");
                if (!File.Exists(file)) return result;
                var json = new JavaScriptSerializer();
                var d = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
                if (d == null) return result;
                if (d.TryGetValue("name", out var n) && n != null) result.Name = Convert.ToString(n, CultureInfo.InvariantCulture) ?? "";
                if (d.TryGetValue("plan", out var p) && p != null) result.Plan = Convert.ToString(p, CultureInfo.InvariantCulture) ?? "";
                result.AnchorX = ReadDouble(d, "anchorX", result.AnchorX, 0.05, 0.95);
                result.AnchorY = ReadDouble(d, "anchorY", result.AnchorY, 0.05, 0.95);
                result.NearDistance = ReadDouble(d, "nearDistance", result.NearDistance, 1.0, 20.0);
            }
            catch (Exception ex) { Log.Error("读取角色清单失败，使用默认锚点", ex); }
            return result;
        }

        private static double ReadDouble(Dictionary<string, object> d, string key, double fallback, double min, double max)
        {
            if (!d.TryGetValue(key, out var v) || v == null) return fallback;
            double value;
            try { value = Convert.ToDouble(v, CultureInfo.InvariantCulture); }
            catch { return fallback; }
            if (double.IsNaN(value) || double.IsInfinity(value)) return fallback;
            if (value < min || value > max) return fallback;
            return value;
        }
    }
}
