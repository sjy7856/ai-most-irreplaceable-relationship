using System.Linq;

namespace YiKouTianYa.Saver
{
    /// <summary>听歌动作素材清单单一来源：运行时（DesktopWindow.Listen）、套餐白名单（PlanCatalog）与一致性测试共用。</summary>
    internal static class ListenAssets
    {
        public static readonly string[] SoloFrames =
        {
            "listen_seq/单人听歌_01_从屏幕下方拿出耳机.png",
            "listen_seq/单人听歌_02_双手举起双耳机.png",
            "listen_seq/单人听歌_03_戴左耳耳机.png",
            "listen_seq/单人听歌_04_戴右耳耳机.png",
            "listen_seq/单人听歌_05_双耳听歌.png",
            "listen_seq/单人听歌_06_睁眼看向屏幕.png"
        };

        public static readonly string[] SoloVariants =
        {
            "listen_seq/单人听歌_05a_闭眼轻晃.png",
            "listen_seq/单人听歌_05b_闭眼轻点头.png",
            "listen_seq/单人听歌_05c_闭眼微笑.png"
        };

        public static readonly string[] TogetherFrames =
        {
            "listen_seq/一起听歌_01_摘下右耳耳机.png",
            "listen_seq/一起听歌_02_递出右耳耳机.png",
            "listen_seq/一起听歌_03_右手递出耳机.png",
            "listen_seq/一起听歌_04_递出后放下右手.png",
            "listen_seq/一起听歌_05_只戴左耳听歌.png",
            "listen_seq/一起听歌_06_摘下左耳耳机待机.png"
        };

        public static readonly string[] TogetherVariants =
        {
            "listen_seq/一起听歌_05a_闭眼聆听.png",
            "listen_seq/一起听歌_05b_闭眼轻晃.png",
            "listen_seq/一起听歌_05c_闭眼浅笑.png"
        };

        /// <summary>7 张听歌注视帧，顺序必须与 DesktopWindow.Listen 的 a11/a09/a07/a13/a15/a01/a03 映射一致。</summary>
        public static readonly string[] GazeFiles =
        {
            "listen_gaze/一起听歌注视_a11_左上.png",
            "listen_gaze/一起听歌注视_a09_正左.png",
            "listen_gaze/一起听歌注视_a07_左下.png",
            "listen_gaze/一起听歌注视_a13_正上.png",
            "listen_gaze/一起听歌注视_a15_右上.png",
            "listen_gaze/一起听歌注视_a01_正右.png",
            "listen_gaze/一起听歌注视_a03_右下.png"
        };

        public static readonly string[] AllPlanFiles =
            SoloFrames
                .Concat(SoloVariants)
                .Concat(TogetherFrames)
                .Concat(TogetherVariants)
                .Concat(GazeFiles)
                .ToArray();
    }
}
