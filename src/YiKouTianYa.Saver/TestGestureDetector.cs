#nullable enable
using System;
using System.Collections.Generic;
using Drawing = System.Drawing;

namespace YiKouTianYa.Saver
{
    /// <summary>
    /// 测试动作鼠标手势识别：
    /// 1) 沿角色所在屏幕四条边顺时针走完一圈（起始边/角任意）；
    /// 2) 在屏幕上画叉（单笔连画或两笔分开画，起始端点/先画哪一斜线任意）。
    /// 命中后进入冷却并清空采样，避免重复触发。
    /// </summary>
    internal sealed class TestGestureDetector
    {
        public enum GestureKind
        {
            None,
            BorderClockwise,
            XShape
        }

        public const int CooldownMs = 3000;

        // 边框手势：边缘容差带、允许短暂离开边缘带、完成一圈的时间与路径长度要求
        private const double MinBorderBandPx = 24.0;
        private const double MaxBorderBandRatio = 0.04;
        private const int BorderGraceMs = 420;
        private const int BorderMinMs = 800;
        private const int BorderMaxMs = 20000;
        private const double BorderMinPerimeterRatio = 0.60;
        private const double BorderMaxStepPx = 800.0;

        // 画叉手势：轨迹分段、直线度、对角线方向与交叉点要求
        private const int XGapResetMs = 1500;
        private const int XStrokePauseMs = 260;
        private const int XStrokeWindowMs = 4500;
        private const int XStrokeGapMs = 1500;
        private const double XMinStrokePx = 150.0;
        private const double XMinStrokeRatio = 0.18;
        private const double XMinStepPx = 3.0;
        private const double XMaxStepPx = 600.0;
        private const double XTurnAngleDeg = 55.0;
        private const double XMinTurnStrokePx = 45.0;
        private const double XMinDiagonalDeg = 15.0;
        private const double XMaxDiagonalDeg = 75.0;

        private sealed class XStroke
        {
            public double X0, Y0, X1, Y1;
            public double PathLen;
            public int StartTick;
            public int EndTick;
        }

        private bool _cooldownSet;
        private int _cooldownUntilTick;

        // 边框手势状态：0=上 1=右 2=下 3=左，顺时针顺序 0→1→2→3→0
        private int _borderEdge = -1;
        private int _borderTransitions;
        private int _borderStartTick;
        private double _borderDist;
        private int _borderOutSince;
        private bool _bHasLast;
        private double _bLastX, _bLastY;

        // 画叉手势状态
        private readonly List<XStroke> _xStrokes = new List<XStroke>();
        private XStroke? _xCurrent;
        private bool _xHasLast;
        private double _xLastX, _xLastY;
        private int _xLastTick;

        private Drawing.Rectangle _lastBounds;

        public void Reset()
        {
            ResetBorder();
            ResetX();
        }

        private void ResetBorder()
        {
            _borderEdge = -1;
            _borderTransitions = 0;
            _borderStartTick = 0;
            _borderDist = 0;
            _borderOutSince = 0;
            _bHasLast = false;
        }

        private void ResetX()
        {
            _xStrokes.Clear();
            _xCurrent = null;
            _xHasLast = false;
        }

        /// <summary>喂入一个鼠标移动点；命中手势时返回 true 并输出类型，同时进入冷却。</summary>
        public bool Feed(Drawing.Rectangle bounds, int x, int y, int nowTick, out GestureKind kind)
        {
            kind = GestureKind.None;
            if (bounds.Width <= 0 || bounds.Height <= 0) return false;
            if (_cooldownSet && unchecked(nowTick - _cooldownUntilTick) < 0) return false;
            if (!bounds.Equals(_lastBounds))
            {
                Reset();
                _lastBounds = bounds;
            }
            bool hitBorder = FeedBorder(bounds, x, y, nowTick);
            bool hitX = FeedX(bounds, x, y, nowTick);
            if (!hitBorder && !hitX) return false;
            kind = hitBorder ? GestureKind.BorderClockwise : GestureKind.XShape;
            _cooldownSet = true;
            _cooldownUntilTick = unchecked(nowTick + CooldownMs);
            ResetBorder();
            ResetX();
            return true;
        }

        // ===== 屏幕边框顺时针一圈 =====

        private bool FeedBorder(Drawing.Rectangle bounds, int x, int y, int nowTick)
        {
            double band = Math.Max(MinBorderBandPx, Math.Min(bounds.Width, bounds.Height) * MaxBorderBandRatio);
            double lx = x - bounds.Left;
            double ly = y - bounds.Top;
            double dTop = ly;
            double dRight = bounds.Width - 1 - lx;
            double dBottom = bounds.Height - 1 - ly;
            double dLeft = lx;
            double min = Math.Min(Math.Min(dTop, dRight), Math.Min(dBottom, dLeft));
            if (min > band)
            {
                // 手绘边框会在角部短暂切入内侧：短暂离开边缘带只忽略，超时才清空本轮
                if (_borderEdge >= 0)
                {
                    if (_borderOutSince == 0) _borderOutSince = nowTick;
                    else if (unchecked(nowTick - _borderOutSince) >= BorderGraceMs) ResetBorder();
                }
                _bHasLast = false;
                return false;
            }
            _borderOutSince = 0;
            int edge;
            if (dRight <= dTop && dRight <= dBottom && dRight <= dLeft) edge = 1;
            else if (dBottom <= dTop && dBottom <= dLeft) edge = 2;
            else if (dLeft <= dTop) edge = 3;
            else edge = 0;

            double step = 0;
            if (_bHasLast)
            {
                double dx = x - _bLastX;
                double dy = y - _bLastY;
                step = Math.Sqrt(dx * dx + dy * dy);
            }
            _bHasLast = true;
            _bLastX = x;
            _bLastY = y;

            if (_borderEdge < 0 || step > BorderMaxStepPx)
            {
                _borderEdge = edge;
                _borderTransitions = 0;
                _borderStartTick = nowTick;
                _borderDist = 0;
                return false;
            }
            if (edge == _borderEdge)
            {
                _borderDist += step;
            }
            else if (edge == (_borderEdge + 1) % 4)
            {
                _borderEdge = edge;
                _borderTransitions++;
                _borderDist += step;
            }
            else
            {
                // 反向或跳边：从当前边重新累计，逆时针绕圈不会命中
                _borderEdge = edge;
                _borderTransitions = 0;
                _borderStartTick = nowTick;
                _borderDist = 0;
                return false;
            }
            int elapsed = unchecked(nowTick - _borderStartTick);
            if (elapsed > BorderMaxMs)
            {
                _borderEdge = edge;
                _borderTransitions = 0;
                _borderStartTick = nowTick;
                _borderDist = 0;
                return false;
            }
            if (_borderTransitions >= 4 && elapsed >= BorderMinMs)
            {
                double perimeter = 2.0 * (bounds.Width + bounds.Height);
                if (_borderDist >= perimeter * BorderMinPerimeterRatio) return true;
            }
            return false;
        }

        // ===== 屏幕上画叉 =====

        private bool FeedX(Drawing.Rectangle bounds, int x, int y, int nowTick)
        {
            if (_xHasLast)
            {
                int gap = unchecked(nowTick - _xLastTick);
                if (gap > XGapResetMs)
                {
                    ResetX();
                }
                else if (gap > XStrokePauseMs && _xCurrent != null)
                {
                    // 停顿视为抬笔/换笔：结束当前段，等下一点开新段
                    FinishCurrentStroke(nowTick);
                }
            }
            if (_xCurrent == null)
            {
                _xCurrent = new XStroke
                {
                    X0 = x, Y0 = y, X1 = x, Y1 = y,
                    StartTick = nowTick, EndTick = nowTick, PathLen = 0
                };
                _xHasLast = true;
                _xLastX = x;
                _xLastY = y;
                _xLastTick = nowTick;
                return false;
            }
            double dx = x - _xLastX;
            double dy = y - _xLastY;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < XMinStepPx)
            {
                // 微小抖动：刷新时间，避免被误判为停顿
                _xLastTick = nowTick;
                return false;
            }
            if (dist > XMaxStepPx)
            {
                ResetX();
                return false;
            }
            double cx = _xCurrent.X1 - _xCurrent.X0;
            double cy = _xCurrent.Y1 - _xCurrent.Y0;
            double chord = Math.Sqrt(cx * cx + cy * cy);
            if (chord >= XMinTurnStrokePx)
            {
                double dot = cx * dx + cy * dy;
                double cos = dot / (chord * dist);
                if (cos < -1.0) cos = -1.0;
                else if (cos > 1.0) cos = 1.0;
                double turn = Math.Acos(cos) * 180.0 / Math.PI;
                if (turn >= XTurnAngleDeg)
                {
                    // 方向急转：结束上一段，从转折点开始新段（再把当前点作为新段第一步）
                    double tx = _xLastX;
                    double ty = _xLastY;
                    FinishCurrentStroke(nowTick);
                    _xCurrent = new XStroke
                    {
                        X0 = tx, Y0 = ty, X1 = tx, Y1 = ty,
                        StartTick = nowTick, EndTick = nowTick, PathLen = 0
                    };
                }
            }
            _xCurrent.X1 = x;
            _xCurrent.Y1 = y;
            _xCurrent.PathLen += dist;
            _xCurrent.EndTick = nowTick;
            _xLastX = x;
            _xLastY = y;
            _xLastTick = nowTick;
            return TryMatchX(bounds, nowTick);
        }

        private void FinishCurrentStroke(int nowTick)
        {
            if (_xCurrent != null)
            {
                double chord = StrokeChord(_xCurrent);
                if (chord >= 30.0) _xStrokes.Add(_xCurrent);
                _xCurrent = null;
            }
            ExpireXStrokes(nowTick);
        }

        private void ExpireXStrokes(int nowTick)
        {
            for (int i = _xStrokes.Count - 1; i >= 0; i--)
            {
                if (unchecked(nowTick - _xStrokes[i].EndTick) > XStrokeWindowMs) _xStrokes.RemoveAt(i);
            }
            while (_xStrokes.Count > 4) _xStrokes.RemoveAt(0);
        }

        private static double StrokeChord(XStroke s)
        {
            double dx = s.X1 - s.X0;
            double dy = s.Y1 - s.Y0;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private bool TryMatchX(Drawing.Rectangle bounds, int nowTick)
        {
            ExpireXStrokes(nowTick);
            var strokes = new List<XStroke>(_xStrokes);
            if (_xCurrent != null) strokes.Add(_xCurrent);
            if (strokes.Count < 2) return false;
            double minLen = Math.Max(XMinStrokePx, Math.Min(bounds.Width, bounds.Height) * XMinStrokeRatio);
            for (int i = 0; i < strokes.Count; i++)
            {
                for (int j = i + 1; j < strokes.Count; j++)
                {
                    if (TryMatchStrokes(strokes[i], strokes[j], minLen, nowTick)) return true;
                }
            }
            return false;
        }

        private static bool TryMatchStrokes(XStroke a, XStroke b, double minLen, int nowTick)
        {
            int gap = unchecked(b.StartTick - a.EndTick);
            if (gap < 0 || gap > XStrokeGapMs) return false;
            if (unchecked(nowTick - a.StartTick) > XStrokeWindowMs) return false;
            double la = StrokeChord(a);
            double lb = StrokeChord(b);
            if (la < minLen || lb < minLen) return false;
            // 直线度：轨迹长度明显大于两端距离说明不是直线段
            if (a.PathLen > la * 1.35 + 25.0 || b.PathLen > lb * 1.35 + 25.0) return false;
            double adx = a.X1 - a.X0, ady = a.Y1 - a.Y0;
            double bdx = b.X1 - b.X0, bdy = b.Y1 - b.Y0;
            double aAng = Math.Atan2(Math.Abs(ady), Math.Abs(adx)) * 180.0 / Math.PI;
            double bAng = Math.Atan2(Math.Abs(bdy), Math.Abs(bdx)) * 180.0 / Math.PI;
            if (aAng < XMinDiagonalDeg || aAng > XMaxDiagonalDeg) return false;
            if (bAng < XMinDiagonalDeg || bAng > XMaxDiagonalDeg) return false;
            // 两条斜线方向必须相反：一条“\”，一条“/”
            int aDiag = (adx * ady >= 0) ? 1 : -1;
            int bDiag = (bdx * bdy >= 0) ? 1 : -1;
            if (aDiag == bDiag) return false;
            // 未定向归一化后求夹角，叉形夹角约 45°~135°
            if (adx < 0) { adx = -adx; ady = -ady; }
            if (bdx < 0) { bdx = -bdx; bdy = -bdy; }
            double dot = adx * bdx + ady * bdy;
            double denomLen = la * lb;
            if (denomLen <= 1e-6) return false;
            double cos = dot / denomLen;
            if (cos < -1.0) cos = -1.0;
            else if (cos > 1.0) cos = 1.0;
            double angle = Math.Acos(cos) * 180.0 / Math.PI;
            if (angle < 45.0 || angle > 135.0) return false;
            // 两段线段必须真实相交且交点在两段内部（避免两段只是延长线相交）
            double rx = a.X1 - a.X0, ry = a.Y1 - a.Y0;
            double sx = b.X1 - b.X0, sy = b.Y1 - b.Y0;
            double denom = rx * sy - ry * sx;
            if (Math.Abs(denom) < 1e-6) return false;
            double px = b.X0 - a.X0, py = b.Y0 - a.Y0;
            double t = (px * sy - py * sx) / denom;
            double u = (px * ry - py * rx) / denom;
            if (t < 0.05 || t > 0.95 || u < 0.05 || u > 0.95) return false;
            return true;
        }
    }
}
