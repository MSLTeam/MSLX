namespace MSLX.SDK.Models.Tasks
{
    /// <summary>
    /// 用于在 IMemoryCache 中存储的最终状态对象
    /// </summary>
    public class CacheableStatus
    {
        internal Localization.TaskText MessageText { get; set; } = string.Empty;
        public string Message { get => MessageText.ToString(); set => MessageText = value; }
        public double? Progress { get; set; }
    }
}
