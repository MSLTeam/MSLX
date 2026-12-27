using System.ComponentModel.DataAnnotations;

namespace MSLX.SDK.Models.Files;

public enum TaskType
{
    Compress,
    Decompress,
    Download,
    Export,
    Plugin,
    CreateServer,
    UpdateServer,
    Backup,
    NodeSync,
    BackupVerify,
    BackupRestore
}

public enum TaskState
{
    Pending,
    Running,
    Success,
    Failed,
    Canceled
}

public class BackgroundTaskItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string UserId { get; set; } = string.Empty;
    public uint InstanceId { get; set; }
    public TaskType Type { get; set; }
    internal Localization.TaskText TitleText { get; set; } = string.Empty;
    public string Title { get => TitleText.ToString(); set => TitleText = value; }
    internal Localization.TaskText TargetNameText { get; set; } = string.Empty;
    public string TargetName { get => TargetNameText.ToString(); set => TargetNameText = value; }
    public TaskState State { get; set; } = TaskState.Pending;
    public int Progress { get; set; } = 0;
    internal Localization.TaskText MessageText { get; set; } = string.Empty;
    public string Message { get => MessageText.ToString(); set => MessageText = value; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? FinishedAt { get; set; }
    public List<Models.Node.NodeSyncItemResult>? SyncResults { get; set; }
}
