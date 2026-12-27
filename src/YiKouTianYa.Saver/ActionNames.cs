namespace YiKouTianYa.Saver
{
    /// <summary>actions.json 中代码会按名查找或拦截的动作组名称常量，避免魔法字符串散落各处。</summary>
    internal static class ActionNames
    {
        public const string Rest = "休息";
        public const string SoloListen = "单人听歌";
        public const string TogetherListen = "一起听歌";
        public const string Stretch = "伸懒腰";
        public const string Think = "托腮";

        /// <summary>启动/测试校验必须存在于 actions.json 的动作组。</summary>
        public static readonly string[] Required =
        {
            Rest, SoloListen, TogetherListen, Stretch, Think
        };
    }
}
