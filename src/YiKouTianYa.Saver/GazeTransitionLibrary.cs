using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace YiKouTianYa.Saver
{
    /// <summary>注视过渡帧库：加载 gaze_transition 下托腮↔不托腮固定顺序帧，与窗口渲染解耦。</summary>
    internal sealed class GazeTransitionLibrary
    {
        private static readonly string[] ToStandingNames = { "不托腮_01_手离开下巴.png", "不托腮_02_手放低.png" };
        private static readonly string[] ToThinkingNames = { "托腮_01_手抬起.png", "托腮_02_手靠近下巴.png" };

        public IReadOnlyList<string> ToStanding { get; }
        public IReadOnlyList<string> ToThinking { get; }

        private GazeTransitionLibrary(IReadOnlyList<string> toStanding, IReadOnlyList<string> toThinking)
        {
            ToStanding = toStanding;
            ToThinking = toThinking;
        }

        public static GazeTransitionLibrary Load(string mediaDir, Action<string>? log = null, Func<string, bool>? allow = null)
        {
            string dir = Path.Combine(mediaDir, "gaze_transition");
            List<string> standing = Resolve(dir, ToStandingNames, allow);
            List<string> thinking = Resolve(dir, ToThinkingNames, allow);
            if (standing.Count > 0 || thinking.Count > 0)
                log?.Invoke("注视过渡帧 toStanding=" + standing.Count + " toThinking=" + thinking.Count);
            return new GazeTransitionLibrary(standing, thinking);
        }

        private static List<string> Resolve(string dir, string[] names, Func<string, bool>? allow)
            => names.Select(n => Path.Combine(dir, n))
                .Where(p => File.Exists(p) && (allow == null || allow(p))).ToList();

        public IReadOnlyList<string> FramesFor(GazeMode targetMode)
            => targetMode == GazeMode.Standing ? ToStanding : ToThinking;

        public IEnumerable<string> AllFrames => ToStanding.Concat(ToThinking);
    }
}
