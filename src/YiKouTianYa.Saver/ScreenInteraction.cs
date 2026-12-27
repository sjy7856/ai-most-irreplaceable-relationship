#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Drawing = System.Drawing;

namespace YiKouTianYa.Saver
{
    internal enum ScreenZone
    {
        Left,
        Center,
        Right
    }

    /// <summary>屏幕分区配置：左右两区或左中右三区；splits 为归一化 x 分割点。</summary>
    internal sealed class ScreenLayoutConfig
    {
        public string Mode { get; set; } = "left-center-right";
        public double[] Splits { get; set; } = { 0.33, 0.67 };

        public void Normalize()
        {
            string mode = (Mode ?? "").Trim().ToLowerInvariant();
            if (mode != "left-right" && mode != "left-center-right") mode = "left-center-right";
            Mode = mode;
            int need = mode == "left-right" ? 1 : 2;
            double[] defaults = mode == "left-right" ? new[] { 0.5 } : new[] { 0.33, 0.67 };
            var list = new List<double>();
            if (Splits != null)
            {
                foreach (double v in Splits)
                {
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (v < 0.05 || v > 0.95) continue;
                    list.Add(v);
                }
            }
            list.Sort();
            if (list.Count < need) Splits = defaults;
            else Splits = list.Take(need).ToArray();
        }

        public ScreenLayoutConfig Clone()
        {
            var copy = new ScreenLayoutConfig { Mode = Mode, Splits = Splits != null ? (double[])Splits.Clone() : Array.Empty<double>() };
            copy.Normalize();
            return copy;
        }
    }

    /// <summary>某一屏幕在某时刻的交互关系快照：角色所在分区、鼠标所在分区、各区图标数量及最近图标位置。</summary>
    internal sealed class ScreenInteractionSnapshot
    {
        public string Mode { get; set; } = "left-center-right";
        public bool HasMouse { get; set; }
        public ScreenZone RoleZone { get; set; } = ScreenZone.Right;
        public ScreenZone MouseZone { get; set; } = ScreenZone.Right;
        public ScreenZone? HoverIconZone { get; set; }
        public int LeftIconCount { get; set; }
        public int CenterIconCount { get; set; }
        public int RightIconCount { get; set; }
        public bool HasNearestIconToRole { get; set; }
        public Drawing.Point NearestIconToRole { get; set; }
        public double NearestIconToRoleDistance { get; set; }
        public ScreenZone NearestIconToRoleZone { get; set; } = ScreenZone.Right;
        public bool HasNearestIconToMouse { get; set; }
        public Drawing.Point NearestIconToMouse { get; set; }
        public double NearestIconToMouseDistance { get; set; }
        public ScreenZone NearestIconToMouseZone { get; set; } = ScreenZone.Right;
        public string RoleIconRelation { get; set; } = "无图标";
        public string MouseIconRelation { get; set; } = "无图标";
        public string SummaryKey { get; set; } = "";
        public string SummaryText { get; set; } = "";
    }

    /// <summary>屏幕分区与桌面图标关系计算（纯逻辑，与渲染器解耦，后续 2D/3D 骨骼直接消费结果）。</summary>
    internal static class ScreenInteraction
    {
        public static ScreenZone Classify(double normalizedX, ScreenLayoutConfig layout)
        {
            NormalizeLayout(layout);
            double x = Math.Max(0, Math.Min(0.999999, normalizedX));
            if (layout.Mode == "left-right")
                return x < layout.Splits[0] ? ScreenZone.Left : ScreenZone.Right;
            if (x < layout.Splits[0]) return ScreenZone.Left;
            if (x < layout.Splits[1]) return ScreenZone.Center;
            return ScreenZone.Right;
        }

        public static string ZoneName(ScreenZone zone)
            => zone == ScreenZone.Left ? "左" : (zone == ScreenZone.Center ? "中" : "右");

        public static string ZoneKey(ScreenZone zone)
            => zone == ScreenZone.Left ? "left" : (zone == ScreenZone.Center ? "center" : "right");

        public static string RelationName(ScreenZone a, ScreenZone b, ScreenLayoutConfig layout)
        {
            NormalizeLayout(layout);
            if (a == b) return "同区";
            if (layout.Mode == "left-right") return "对侧";
            bool aCenter = a == ScreenZone.Center;
            bool bCenter = b == ScreenZone.Center;
            if (aCenter || bCenter) return "相邻区";
            return "对侧";
        }

        public static ScreenInteractionSnapshot Build(
            Drawing.Rectangle bounds,
            IReadOnlyList<Drawing.Rectangle>? iconRects,
            int mouseX,
            int mouseY,
            bool hasMouse,
            double anchorX,
            double anchorY,
            ScreenLayoutConfig layout,
            bool iconHover)
        {
            var config = layout != null ? layout.Clone() : new ScreenLayoutConfig();
            NormalizeLayout(config);
            var snapshot = new ScreenInteractionSnapshot
            {
                Mode = config.Mode,
                HasMouse = hasMouse
            };
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                snapshot.SummaryKey = "empty";
                snapshot.SummaryText = "屏幕分区无效";
                return snapshot;
            }
            double ax = Math.Max(0, Math.Min(1, anchorX));
            double ay = Math.Max(0, Math.Min(1, anchorY));
            snapshot.RoleZone = Classify(ax, config);
            var rolePoint = new Drawing.Point(
                bounds.Left + (int)Math.Round(ax * bounds.Width),
                bounds.Top + (int)Math.Round(ay * bounds.Height));

            var points = new List<(Drawing.Point Point, ScreenZone Zone)>();
            if (iconRects != null)
            {
                foreach (var rect in iconRects)
                {
                    if (rect.Width <= 0 || rect.Height <= 0) continue;
                    int cx = rect.Left + rect.Width / 2;
                    int cy = rect.Top + rect.Height / 2;
                    if (cx < bounds.Left || cx >= bounds.Right || cy < bounds.Top || cy >= bounds.Bottom) continue;
                    double nx = (cx - bounds.Left) / (double)bounds.Width;
                    ScreenZone zone = Classify(nx, config);
                    points.Add((new Drawing.Point(cx, cy), zone));
                    if (zone == ScreenZone.Left) snapshot.LeftIconCount++;
                    else if (zone == ScreenZone.Center) snapshot.CenterIconCount++;
                    else snapshot.RightIconCount++;
                }
            }

            if (points.Count > 0)
            {
                var nearestRole = Nearest(points, rolePoint);
                snapshot.HasNearestIconToRole = true;
                snapshot.NearestIconToRole = nearestRole.Point;
                snapshot.NearestIconToRoleZone = nearestRole.Zone;
                snapshot.NearestIconToRoleDistance = Distance(rolePoint, nearestRole.Point);
                snapshot.RoleIconRelation = RelationName(snapshot.RoleZone, nearestRole.Zone, config);
            }
            if (hasMouse)
            {
                double nx = Math.Max(0, Math.Min(0.999999, (mouseX - bounds.Left) / (double)bounds.Width));
                snapshot.MouseZone = (mouseX < bounds.Left || mouseX >= bounds.Right || mouseY < bounds.Top || mouseY >= bounds.Bottom)
                    ? snapshot.RoleZone
                    : Classify(nx, config);
                if (points.Count > 0)
                {
                    var mousePoint = new Drawing.Point(mouseX, mouseY);
                    var nearestMouse = Nearest(points, mousePoint);
                    snapshot.HasNearestIconToMouse = true;
                    snapshot.NearestIconToMouse = nearestMouse.Point;
                    snapshot.NearestIconToMouseZone = nearestMouse.Zone;
                    snapshot.NearestIconToMouseDistance = Distance(mousePoint, nearestMouse.Point);
                    snapshot.MouseIconRelation = RelationName(snapshot.MouseZone, nearestMouse.Zone, config);
                    if (iconHover) snapshot.HoverIconZone = nearestMouse.Zone;
                }
            }
            BuildSummary(snapshot);
            return snapshot;
        }

        private static void NormalizeLayout(ScreenLayoutConfig? layout)
        {
            if (layout == null) return;
            if (string.IsNullOrWhiteSpace(layout.Mode) || layout.Splits == null || layout.Splits.Length == 0)
                layout.Normalize();
            else
            {
                string mode = layout.Mode.Trim().ToLowerInvariant();
                int need = mode == "left-right" ? 1 : 2;
                if (layout.Splits.Length < need) layout.Normalize();
                else if (mode != "left-right" && mode != "left-center-right") layout.Normalize();
            }
        }

        private static (Drawing.Point Point, ScreenZone Zone) Nearest(List<(Drawing.Point Point, ScreenZone Zone)> points, Drawing.Point target)
        {
            var best = points[0];
            double bestDist = double.MaxValue;
            foreach (var item in points)
            {
                double d = Distance(item.Point, target);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = item;
                }
            }
            return best;
        }

        private static double Distance(Drawing.Point a, Drawing.Point b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static void BuildSummary(ScreenInteractionSnapshot s)
        {
            string mode = s.Mode == "left-right" ? "左右" : "左中右";
            string icons = s.Mode == "left-right"
                ? "左" + s.LeftIconCount + "/右" + s.RightIconCount
                : "左" + s.LeftIconCount + "/中" + s.CenterIconCount + "/右" + s.RightIconCount;
            string mouse = s.HasMouse
                ? "鼠标区=" + ZoneName(s.MouseZone) + " 鼠标关系=" + s.MouseIconRelation
                : "鼠标区=无";
            string nearestMouse = s.HasNearestIconToMouse
                ? " 最近(鼠标)=" + ZoneName(s.NearestIconToMouseZone) + "@" + s.NearestIconToMouse.X + "," + s.NearestIconToMouse.Y
                    + " d=" + (int)Math.Round(s.NearestIconToMouseDistance) + "px"
                : "";
            string nearestRole = s.HasNearestIconToRole
                ? " 最近(角色)=" + ZoneName(s.NearestIconToRoleZone) + "@" + s.NearestIconToRole.X + "," + s.NearestIconToRole.Y
                    + " d=" + (int)Math.Round(s.NearestIconToRoleDistance) + "px"
                : "";
            string hover = s.HoverIconZone.HasValue ? " 悬浮图标区=" + ZoneName(s.HoverIconZone.Value) : "";
            s.SummaryKey = s.Mode + "|" + s.RoleZone + "|" + (s.HasMouse ? s.MouseZone.ToString() : "-") + "|"
                + s.MouseIconRelation + "|" + s.RoleIconRelation + "|" + icons + "|"
                + (s.HasNearestIconToMouse ? "m" : "-") + "|"
                + (s.HasNearestIconToRole ? s.NearestIconToRole.X + "," + s.NearestIconToRole.Y : "-") + "|"
                + (s.HoverIconZone.HasValue ? s.HoverIconZone.Value.ToString() : "-");
            s.SummaryText = "屏幕分区[" + mode + "] 角色区=" + ZoneName(s.RoleZone) + " 角色关系=" + s.RoleIconRelation
                + " " + mouse + " 图标=" + icons + nearestMouse + nearestRole + hover;
        }
    }
}
