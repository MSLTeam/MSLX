using System.Collections.Concurrent;
using MSLX.SDK.Models.Files;
using MSLX.SDK.IServices;
using MSLX.Daemon.Utils.BackgroundTasks;

namespace MSLX.Daemon.Services;

public class BackgroundTaskManager : IBackgroundTaskManager
{
    private readonly ConcurrentDictionary<string, BackgroundTaskItem> _tasks = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _ctsMap = new();
    private readonly ILogger<BackgroundTaskManager> _logger;
    private readonly CreationTaskTracker _taskTracker;
    private readonly Timer _cleanupTimer;

    public BackgroundTaskManager(ILogger<BackgroundTaskManager> logger, CreationTaskTracker taskTracker)
    {
        _logger = logger;
        _taskTracker = taskTracker;
        _cleanupTimer = new Timer(CleanupExpiredTasks, null, TimeSpan.FromMinutes(10), TimeSpan.FromHours(1));
    }

    public (BackgroundTaskItem, CancellationToken) CreateTask(string userId, uint instanceId, TaskType type, string title, string targetName)
        => CreateTask(userId, instanceId, type, (TaskText)title, targetName);

    internal (BackgroundTaskItem, CancellationToken) CreateTask(string userId, uint instanceId, TaskType type, TaskText title, TaskText targetName)
    {
        var task = new BackgroundTaskItem
        {
            UserId = userId,
            InstanceId = instanceId,
            Type = type,
            TitleText = title,
            TargetNameText = targetName,
            State = TaskState.Pending,
            MessageText = Msg("任务已排队，准备开始..."),
            CreatedAt = DateTime.Now
        };

        var cts = new CancellationTokenSource();
        _tasks[task.Id] = task;
        _ctsMap[task.Id] = cts;

        return (task, cts.Token);
    }

    public void UpdateProgress(string taskId, int progress, string message, TaskState state = TaskState.Running)
        => UpdateProgress(taskId, progress, (TaskText)message, state);

    internal void UpdateProgress(string taskId, int progress, TaskText message, TaskState state = TaskState.Running)
    {
        if (_tasks.TryGetValue(taskId, out var task))
        {
            lock (task)
            {
                if (task.State == TaskState.Canceled) return;
                task.Progress = progress;
                task.MessageText = message;
                task.State = state;
                if (state == TaskState.Canceled)
                {
                    task.FinishedAt = DateTime.Now;
                    if (_ctsMap.TryRemove(taskId, out var cts)) cts.Dispose();
                }
            }
        }
    }

    public void SetSuccess(string taskId, string? message = null)
        => SetSuccess(taskId, message == null ? Msg("已完成") : (TaskText)message);

    internal void SetSuccess(string taskId, TaskText message)
    {
        if (_tasks.TryGetValue(taskId, out var task))
        {
            lock (task)
            {
                if (task.State == TaskState.Canceled) return;
                task.Progress = 100;
                task.MessageText = message;
                task.FinishedAt = DateTime.Now;
                task.State = TaskState.Success;
                if (_ctsMap.TryRemove(taskId, out var cts)) cts.Dispose();
            }
        }
    }

    public void SetFailed(string taskId, string error)
        => SetFailed(taskId, (TaskText)error);

    internal void SetFailed(string taskId, TaskText error)
    {
        if (_tasks.TryGetValue(taskId, out var task))
        {
            lock (task)
            {
                if (task.State == TaskState.Canceled) return;
                task.MessageText = error;
                task.FinishedAt = DateTime.Now;
                task.State = TaskState.Failed;
                if (_ctsMap.TryRemove(taskId, out var cts)) cts.Dispose();
            }
        }
    }

    internal void CommitIfNotCanceled(string taskId, Action publish)
    {
        if (!_tasks.TryGetValue(taskId, out var task)) throw new InvalidOperationException(T("后台任务已不存在"));
        lock (task)
        {
            if (task.State == TaskState.Canceled) throw new OperationCanceledException();
            publish();
            if (_ctsMap.TryRemove(taskId, out var cts)) cts.Dispose();
        }
    }

    public bool CancelTask(string taskId, string userId, bool isAdmin)
    {
        if (_tasks.TryGetValue(taskId, out var task))
        {
            if (!isAdmin && task.UserId != userId)
                return false;

            CancellationTokenSource? cancellation;
            lock (task)
            {
                if (task.Type == TaskType.BackupRestore ||
                    task.State is not (TaskState.Pending or TaskState.Running) ||
                    !_ctsMap.TryRemove(taskId, out cancellation))
                    return false;

                task.MessageText = Msg("任务已取消");
                task.FinishedAt = DateTime.Now;
                task.State = TaskState.Canceled;
            }

            using (cancellation) cancellation.Cancel();
            if (task.Type == TaskType.CreateServer && task.InstanceId > 0)
                _taskTracker.TryCancel(task.InstanceId.ToString(), false);

            return true;
        }
        return false;
    }

    public BackgroundTaskItem? GetTask(string taskId)
    {
        _tasks.TryGetValue(taskId, out var task);
        return task;
    }

    public IEnumerable<BackgroundTaskItem> GetUserTasks(string userId, uint? instanceId = null)
    {
        var query = _tasks.Values.Where(t => t.UserId == userId || string.IsNullOrEmpty(t.UserId));
        if (instanceId.HasValue)
        {
            query = query.Where(t => t.InstanceId == instanceId.Value);
        }
        return query.OrderByDescending(t => t.CreatedAt);
    }

    public bool DeleteTask(string taskId, string userId, bool isAdmin)
    {
        if (_tasks.TryGetValue(taskId, out var task))
        {
            if (!isAdmin && !string.IsNullOrEmpty(task.UserId) && task.UserId != userId)
                return false;

            if (task.State == TaskState.Success || task.State == TaskState.Failed || task.State == TaskState.Canceled)
            {
                _tasks.TryRemove(taskId, out _);
                return true;
            }
        }
        return false;
    }

    public void ClearFinished(string userId)
    {
        var finishedTasks = _tasks.Values.Where(t => (t.UserId == userId || string.IsNullOrEmpty(t.UserId)) && (t.State == TaskState.Success || t.State == TaskState.Failed || t.State == TaskState.Canceled)).ToList();
        foreach (var task in finishedTasks)
        {
            _tasks.TryRemove(task.Id, out _);
        }
    }

    private void CleanupExpiredTasks(object? state)
    {
        var threshold = DateTime.Now.AddHours(-2);
        var expiredTasks = _tasks.Values
            .Where(t => t.FinishedAt.HasValue && t.FinishedAt.Value < threshold)
            .ToList();

        foreach (var task in expiredTasks)
        {
            _tasks.TryRemove(task.Id, out _);
            _logger.LogInformation($"[Task Manager] 已自动清理过期任务: {task.Id}");
        }
    }
}
