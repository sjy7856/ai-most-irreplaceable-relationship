#nullable enable
using System;
using System.Collections.Generic;

namespace YiKouTianYa.Saver
{
    /// <summary>
    /// 鼠标绕角色头部画圆手势检测：在头部锚点周围的有效半径带内，滑动窗口（约 2.2 秒）累计绕角达到 220° 即判定画圆；
    /// 顺时针为 +1、逆时针为 -1。检测命中后窗口保留，由调用方动作真正触发后调用 MarkTriggered 进入 8 秒冷却；
    /// 若动作暂时不可用（例如正在加载素材），下一采样可再次命中，不会丢手势。
    /// </summary>
    internal sealed class ThinkCircleDetector
    {
        public const int WindowMs = 2200;
        public const int MinSweepDegrees = 220;
        public const int CooldownMs = 1500;
        public const int MinSamples = 8;
        public const int CandidateRetryMs = 120;

        private const int GapResetMs = 500;
        private const int OutOfBandGraceMs = 450;
        private const double MaxStepDegrees = 75.0;
        private const double MinRadiusRatio = 0.03;
        private const double MaxRadiusRatio = 0.75;
        private const double MinRadiusPx = 40.0;

        private struct Sample
        {
            public int Tick;
            public double Angle;
        }

        private readonly List<Sample> _samples = new List<Sample>();
        private int _sign;
        private int _lastTick;
        private int _lastCandidateTick;
        private int _invalidSinceTick;
        private int _lastTriggerTick;
        private bool _hasTriggered;

        public void Reset()
        {
            _samples.Clear();
            _sign = 0;
            _invalidSinceTick = 0;
        }

        /// <summary>喂入一个鼠标移动点；达到绕圆条件时返回 true 并输出方向（+1 顺时针 / -1 逆时针）与命中时的鼠标角度（度，正右为 0° 顺时针）。</summary>
        public bool TryDetect(int x, int y, int nowTick, double centerX, double centerY, int screenHeight, out int direction, out double angleDegrees)
        {
            direction = 0;
            angleDegrees = 0;
            if (_hasTriggered && unchecked(nowTick - _lastTriggerTick) < CooldownMs)
            {
                Reset();
                return false;
            }
            double minR = Math.Max(MinRadiusPx, screenHeight * MinRadiusRatio);
            double maxR = Math.Max(minR + 80.0, screenHeight * MaxRadiusRatio);
            double dx = x - centerX;
            double dy = y - centerY;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < minR || dist > maxR)
            {
                // 手绘圆圈半径会波动（也可能短暂掠过头部锚点附近）：短时间越界只跳过，
                // 连续越界超过宽限时间才清空，避免完整圆圈被个别越界点打断。
                if (_invalidSinceTick == 0) _invalidSinceTick = nowTick;
                else if (unchecked(nowTick - _invalidSinceTick) >= OutOfBandGraceMs) Reset();
                return false;
            }
            _invalidSinceTick = 0;
            double angle = Math.Atan2(dy, dx) * 180.0 / Math.PI;
            if (_samples.Count > 0)
            {
                int gap = unchecked(nowTick - _lastTick);
                if (gap > GapResetMs) Reset();
            }
            if (_samples.Count > 0)
            {
                double delta = NormalizeDelta(angle - _samples[_samples.Count - 1].Angle);
                if (Math.Abs(delta) > MaxStepDegrees)
                {
                    Reset();
                }
                else
                {
                    int candSign = delta > 2.0 ? 1 : (delta < -2.0 ? -1 : 0);
                    if (candSign != 0)
                    {
                        if (_sign == 0) _sign = candSign;
                        else if (_sign != candSign && Math.Abs(SweepDegrees()) > 45.0)
                        {
                            // 反向转动：已形成明显弧段后换向视为重新画圆，从当前点重新累计
                            Reset();
                        }
                    }
                }
            }
            _samples.Add(new Sample { Tick = nowTick, Angle = angle });
            _lastTick = nowTick;
            while (_samples.Count > 1 && unchecked(nowTick - _samples[0].Tick) > WindowMs) _samples.RemoveAt(0);
            if (_samples.Count > 200) _samples.RemoveRange(0, _samples.Count - 200);
            if (_samples.Count < MinSamples) return false;
            int span = unchecked(nowTick - _samples[0].Tick);
            if (span < 250) return false;
            double sum = SweepDegrees();
            if (Math.Abs(sum) < MinSweepDegrees) return false;
            if (_lastCandidateTick != 0 && unchecked(nowTick - _lastCandidateTick) < CandidateRetryMs) return false;
            _lastCandidateTick = nowTick;
            direction = _sign != 0 ? _sign : (sum >= 0 ? 1 : -1);
            angleDegrees = angle;
            return true;
        }

        /// <summary>动作触发成功后调用：进入冷却并清空采样窗口。</summary>
        public void MarkTriggered(int nowTick)
        {
            _hasTriggered = true;
            _lastTriggerTick = nowTick;
            _lastCandidateTick = nowTick;
            Reset();
        }

        private double SweepDegrees()
        {
            double sum = 0;
            for (int i = 1; i < _samples.Count; i++)
            {
                double d = NormalizeDelta(_samples[i].Angle - _samples[i - 1].Angle);
                if (Math.Abs(d) > MaxStepDegrees) return 0;
                sum += d;
            }
            return sum;
        }

        private static double NormalizeDelta(double d)
        {
            while (d > 180.0) d -= 360.0;
            while (d < -180.0) d += 360.0;
            return d;
        }
    }
}
