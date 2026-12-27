using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Web.Script.Serialization;

namespace YiKouTianYa.Saver
{
    internal sealed class CharacterInfo
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Dir { get; set; } = "";
        public string Kind { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public int ImageCount { get; set; }
        public bool IsCurrent { get; set; }

        public string Display
        {
            get
            {
                string cur = IsCurrent ? "（当前）" : "";
                string count = ImageCount > 0 ? " · " + ImageCount + " 张" : "";
                return Name + cur + count;
            }
        }
    }

    /// <summary>角色目录管理：列出角色、切换、导出/导入 zip 角色包。</summary>
    internal static class CharacterLibrary
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        private static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg", ".bmp", ".webp" };

        public static string CharactersRoot => Path.Combine(AppPaths.Root, "characters");

        public static List<CharacterInfo> List(string currentDir)
        {
            var list = new List<CharacterInfo>();
            string currentFull = SafeFull(currentDir);
            string defaultDir = SafeFull(AppPaths.DefaultMediaDir);
            if (Directory.Exists(defaultDir))
            {
                var d = BuildInfo("default", "默认角色", defaultDir, "内置", currentFull);
                if (d.ImageCount > 0) list.Add(d);
            }
            try
            {
                if (Directory.Exists(CharactersRoot))
                {
                    foreach (string dir in Directory.GetDirectories(CharactersRoot))
                    {
                        var info = BuildInfo(Path.GetFileName(dir), Path.GetFileName(dir), SafeFull(dir), "生成", currentFull);
                        if (info.ImageCount > 0 || File.Exists(Path.Combine(dir, "manifest.json"))) list.Add(info);
                    }
                }
            }
            catch (Exception ex) { Log.Error("扫描角色目录失败", ex); }
            list.Add(new CharacterInfo
            {
                Id = "custom",
                Name = "自定义目录",
                Dir = currentDir,
                Kind = "自定义",
                IsCurrent = currentFull != defaultDir && !list.Any(x => x.IsCurrent)
            });
            return list.OrderBy(x => x.IsCurrent ? 0 : (x.Id == "default" ? 1 : 2)).ThenByDescending(x => x.CreatedAt).ToList();
        }

        private static CharacterInfo BuildInfo(string id, string fallbackName, string dir, string kind, string currentFull)
        {
            var info = new CharacterInfo { Id = id, Name = fallbackName, Dir = dir, Kind = kind, IsCurrent = string.Equals(dir, currentFull, StringComparison.OrdinalIgnoreCase) };
            try
            {
                string mf = Path.Combine(dir, "manifest.json");
                if (File.Exists(mf))
                {
                    var d = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(mf));
                    if (d != null)
                    {
                        if (d.TryGetValue("name", out var n) && n != null) info.Name = Convert.ToString(n) ?? fallbackName;
                        if (d.TryGetValue("createdAt", out var c) && c != null) info.CreatedAt = Convert.ToString(c) ?? "";
                        if (d.TryGetValue("plan", out var p) && p != null) info.Kind = Convert.ToString(p) ?? kind;
                    }
                }
            }
            catch { }
            try
            {
                info.ImageCount = Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                    .Count(f => ImageExts.Contains((Path.GetExtension(f) ?? "").ToLowerInvariant()));
            }
            catch { }
            return info;
        }

        private static string SafeFull(string dir)
        {
            try { return Path.GetFullPath(dir); } catch { return dir; }
        }

        public static string Export(string dir, string zipPath)
        {
            if (!Directory.Exists(dir)) throw new DirectoryNotFoundException("角色目录不存在");
            if (File.Exists(zipPath)) File.Delete(zipPath);
            string parent = Path.GetDirectoryName(zipPath);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            ZipFile.CreateFromDirectory(dir, zipPath, CompressionLevel.Optimal, false);
            return zipPath;
        }

        public static CharacterInfo Import(string zipPath, string displayName)
        {
            Directory.CreateDirectory(CharactersRoot);
            string id = "import_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string dest = Path.Combine(CharactersRoot, id);
            string temp = Path.Combine(Path.GetTempPath(), "tianya_import_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                ZipFile.ExtractToDirectory(zipPath, temp);
                string root = temp;
                if (!File.Exists(Path.Combine(root, "manifest.json")))
                {
                    var subDirs = Directory.GetDirectories(root);
                    if (subDirs.Length == 1 && !Directory.EnumerateFiles(root).Any())
                        root = subDirs[0];
                }
                int count = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
                    .Count(f => ImageExts.Contains((Path.GetExtension(f) ?? "").ToLowerInvariant()));
                if (count == 0) throw new InvalidOperationException("压缩包里没有找到图片素材");
                Directory.CreateDirectory(dest);
                CopyDirectory(root, dest);
                string mf = Path.Combine(dest, "manifest.json");
                var dict = new Dictionary<string, object>();
                if (File.Exists(mf))
                {
                    try { dict = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(mf)) ?? new Dictionary<string, object>(); } catch { }
                }
                if (string.IsNullOrEmpty(displayName))
                    displayName = "导入角色 " + DateTime.Now.ToString("MM-dd HH:mm");
                dict["version"] = dict.ContainsKey("version") ? dict["version"] : 1;
                dict["id"] = id;
                dict["name"] = displayName;
                dict["createdAt"] = dict.ContainsKey("createdAt") ? dict["createdAt"] : DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                dict["anchorX"] = dict.ContainsKey("anchorX") ? dict["anchorX"] : GazeMap.AnchorX;
                dict["anchorY"] = dict.ContainsKey("anchorY") ? dict["anchorY"] : GazeMap.AnchorY;
                dict["nearDistance"] = dict.ContainsKey("nearDistance") ? dict["nearDistance"] : GazeMap.NearDistance;
                File.WriteAllText(mf, Json.Serialize(dict), new System.Text.UTF8Encoding(false));
                return BuildInfo(id, displayName, dest, "导入", "");
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            }
        }

        private static void CopyDirectory(string src, string dst)
        {
            foreach (string dir in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
            {
                string rel = dir.Substring(src.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                Directory.CreateDirectory(Path.Combine(dst, rel));
            }
            foreach (string file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
            {
                string rel = file.Substring(src.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string target = Path.Combine(dst, rel);
                string parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                File.Copy(file, target, true);
            }
        }
    }
}
