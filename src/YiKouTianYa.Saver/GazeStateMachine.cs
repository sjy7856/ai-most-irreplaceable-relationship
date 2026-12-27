using System;
using System.Collections.Generic;

namespace YiKouTianYa.Saver
{
    internal enum GazeMode
    {
        None,
        Standing,
        Thinking
    }

    /// <summary>注视状态机：单点维护当前/待定模式与角度、过渡帧进度，避免各 Window 分部类散落修改状态。</summary>
    internal sealed class GazeStateMachine
    {
        public GazeMode Mode { get; private set; } = GazeMode.None;
        public string State { get; private set; } = "";
        public GazeMode PendingMode { get; private set; } = GazeMode.None;
        public string PendingState { get; private set; } = "";

        public bool TransitionActive { get; private set; }
        public GazeMode TransitionTargetMode { get; private set; } = GazeMode.None;
        public IReadOnlyList<string> TransitionFrames { get; private set; } = Array.Empty<string>();
        public int TransitionIndex { get; private set; } = -1;

        public bool HasGaze => Mode != GazeMode.None || State.Length > 0;
        public bool HasPending => PendingMode != GazeMode.None;

        public void Reset()
        {
            Mode = GazeMode.None;
            State = "";
            PendingMode = GazeMode.None;
            PendingState = "";
            CancelTransition();
        }

        public void ClearPending()
        {
            PendingMode = GazeMode.None;
            PendingState = "";
        }

        public void Schedule(GazeMode mode, string state)
        {
            PendingMode = mode;
            PendingState = state ?? "";
        }

        /// <summary>提交待定状态到当前状态；返回是否存在待定项，并输出旧模式与是否变化。</summary>
        public bool CommitPending(out GazeMode oldMode, out bool changed)
        {
            oldMode = Mode;
            changed = false;
            if (PendingMode == GazeMode.None) return false;
            changed = Mode != PendingMode || !string.Equals(State, PendingState, StringComparison.Ordinal);
            Mode = PendingMode;
            State = PendingState ?? "";
            return true;
        }

        public void StartTransition(GazeMode targetMode, IReadOnlyList<string> frames)
        {
            TransitionActive = true;
            TransitionTargetMode = targetMode;
            TransitionFrames = frames;
            TransitionIndex = 0;
        }

        /// <summary>推进到下一帧；返回下一帧路径，finished=true 表示过渡已播完。</summary>
        public string? AdvanceTransition(out bool finished)
        {
            finished = false;
            if (!TransitionActive)
            {
                finished = true;
                return null;
            }
            TransitionIndex++;
            if (TransitionIndex >= 0 && TransitionIndex < TransitionFrames.Count)
                return TransitionFrames[TransitionIndex];
            TransitionActive = false;
            TransitionTargetMode = GazeMode.None;
            finished = true;
            return null;
        }

        public void CancelTransition()
        {
            TransitionActive = false;
            TransitionTargetMode = GazeMode.None;
            TransitionFrames = Array.Empty<string>();
            TransitionIndex = -1;
        }
    }
}
