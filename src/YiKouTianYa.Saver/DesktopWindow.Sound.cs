#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Media;

namespace YiKouTianYa.Saver
{
    // 动作音效：显示指定动作帧时通过系统默认播放设备（扬声器/耳机）播放对应音效：
    // 击掌_04_胸前击掌 → clap.wav；咳嗽_02_第一次咳嗽 → cough.wav（完整两声咳嗽，第二声与 咳嗽_03_第二次咳嗽 对齐）；
    // 伸懒腰_01_收回手准备 → stretch.wav（完整懒腰音效约 3.97 秒，14 帧按波形节奏对齐播放）。
    internal sealed partial class DesktopWindow
    {
        private static readonly Dictionary<string, string> ActionSoundByFrame = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["击掌_04_胸前击掌.png"] = "clap.wav",
            ["咳嗽_02_第一次咳嗽.png"] = "cough.wav",
            ["伸懒腰_01_收回手准备.png"] = "stretch.wav"
        };

        private readonly Dictionary<string, SoundPlayer> _actionSoundPlayers = new Dictionary<string, SoundPlayer>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _missingSoundLogged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>当前正在播放的动作音效文件名（空=没有）：用于判断切帧时是否需要停止懒腰音效。</summary>
        private string _currentActionSoundWav = "";

        private void PlayActionSoundIfNeeded(string clipPath)
        {
            try
            {
                string frameName = Path.GetFileName(clipPath);
                // 懒腰音效较长：只在当前确实在播放 stretch.wav、且切到非伸懒腰帧（动作打断/结束）时停止。
                // SoundPlayer.Stop() 底层是全局 PlaySound(null)，若在咳嗽/击掌声播放期间误调用会直接截断当前音效。
                if (clipPath.Replace('\\', '/').IndexOf("/stretch_seq/", StringComparison.OrdinalIgnoreCase) < 0
                    && string.Equals(_currentActionSoundWav, "stretch.wav", StringComparison.OrdinalIgnoreCase))
                    StopActionSound("stretch.wav");
                if (!ActionSoundByFrame.TryGetValue(frameName, out string? wavName)) return;
                string path = Path.Combine(_config.ResolveMediaDir(), "audio", wavName);
                if (!File.Exists(path))
                {
                    if (_missingSoundLogged.Add(wavName))
                        Log.Info(ScreenTag() + " 未找到动作音效 file=" + path);
                    return;
                }
                if (!_actionSoundPlayers.TryGetValue(path, out SoundPlayer? player))
                {
                    player = new SoundPlayer(path);
                    player.Load();
                    _actionSoundPlayers[path] = player;
                }
                player.Play();
                _currentActionSoundWav = wavName;
                string label = wavName.StartsWith("cough", StringComparison.OrdinalIgnoreCase) ? "播放咳嗽声"
                    : (wavName.StartsWith("stretch", StringComparison.OrdinalIgnoreCase) ? "播放懒腰音效" : "播放击掌声");
                Log.Info(ScreenTag() + " " + label + " file=" + wavName);
            }
            catch (Exception ex)
            {
                Log.Error("播放动作音效失败", ex);
            }
        }

        private void StopActionSound(string wavName)
        {
            if (_actionSoundPlayers.Count == 0) return;
            try
            {
                string path = Path.Combine(_config.ResolveMediaDir(), "audio", wavName);
                if (_actionSoundPlayers.TryGetValue(path, out SoundPlayer? player)) player.Stop();
                if (string.Equals(_currentActionSoundWav, wavName, StringComparison.OrdinalIgnoreCase))
                    _currentActionSoundWav = "";
            }
            catch { }
        }

        private void DisposeActionSounds()
        {
            foreach (var player in _actionSoundPlayers.Values)
            {
                try { player.Stop(); player.Dispose(); } catch { }
            }
            _actionSoundPlayers.Clear();
            _currentActionSoundWav = "";
        }
    }
}
