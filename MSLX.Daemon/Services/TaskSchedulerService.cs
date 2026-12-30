using Cronos;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.Events;
using MSLX.SDK.Interfaces;
using MSLX.SDK.IServices;
using MSLX.SDK.Models.Instance;

namespace MSLX.Daemon.Services
{
    public class TaskSchedulerService : BackgroundService
    {
        private readonly ILogger<TaskSchedulerService> _logger;
        private readonly IInstanceLifecycleService _lifecycleService;
        private readonly IInstanceConsoleService _consoleService;
        private readonly IInstanceBackupService _backupService;
        private readonly IMSLXEvents _events;
        private DateTime _lastCheckDateUtc = DateTime.MinValue.Date;

        internal TimeSpan RestartTickDelay { get; set; } = TimeSpan.FromSeconds(1);
        internal TimeSpan RestartPostStopDelay { get; set; } = TimeSpan.FromSeconds(2);

        public TaskSchedulerService(
            ILogger<TaskSchedulerService> logger,
            IInstanceLifecycleService lifecycleService,
            IInstanceConsoleService consoleService,
            IInstanceBackupService backupService,
            IMSLXEvents events)
        {
            _logger = logger;
            _lifecycleService = lifecycleService;
            _consoleService = consoleService;
            _backupService = backupService;
            _events = events;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("[MSLX-Scheduler] 定时任务调度器已启动");

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));

            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken))
                {
                    try
                    {
                        await ProcessTasksAsync();
                    }
                    catch (Exception ex)
                    {
                        // 捕获业务逻辑异常，保证调度器不挂
                        _logger.LogError(ex, "调度器循环发生异常");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 正常退出
            }

            _logger.LogInformation(">>> [MSLX-Scheduler] 定时任务调度器已停止");
        }

        private async Task ProcessTasksAsync()
        {
            // 使用 UTC 时间作为系统当前时间的基准
            var nowUtc = DateTime.UtcNow;
            
            var tasks = IConfigBase.TaskList.GetTaskList().Where(t => t.Enable).ToList();

            foreach (var task in tasks)
            {
                if (ShouldRun(task, nowUtc))
                {
                    // 更新最后运行时间
                    IConfigBase.TaskList.UpdateLastRunTime(task.ID, nowUtc);

                    // 丢到线程池执行
                    _ = Task.Run(async () => await ExecuteTaskLogic(task));
                }
            }

            // MSLX定时任务（按天）
            if (_lastCheckDateUtc != nowUtc.Date)
            {
                _lastCheckDateUtc = nowUtc.Date;
                _ = Task.Run(() =>
                {
                    _logger.LogInformation("[MSLX-Scheduler] 正在执行每日实例过期性安全巡检...");

                    var serverList = IConfigBase.ServerList.GetServerList();

                    foreach (var server in serverList)
                    {
                        uint instanceId = (uint)server.ID;

                        if (server.ExpireTime.HasValue && server.ExpireTime.Value <= nowUtc)
                        {
                            if (_lifecycleService.IsServerRunning(instanceId))
                            {
                                _logger.LogWarning($"[MSLX-Guard] 检测到运行中的实例 [{server.Name} (ID: {instanceId})] 已过期，正在执行下线...");
                                _consoleService.SendCommand(instanceId, "say [MSLX] 该服务器租约已到期，系统即将关闭此实例。");
                                _lifecycleService.StopServer(instanceId);
                            }
                        }
                    }
                });
            }


        }

        private bool ShouldRun(ScheduleTask task, DateTime nowUtc)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(task.Cron)) return false;

                // 解析 Cron 表达式（自动兼容标准 5 位与秒级 6 位）
                var parts = task.Cron.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var format = parts.Length > 5 ? CronFormat.IncludeSeconds : CronFormat.Standard;
                CronExpression expression = CronExpression.Parse(task.Cron, format);

                // 处理 LastRunTime 的时区问题，确保它是 UTC
                DateTime fromTimeUtc = task.LastRunTime.HasValue 
                    ? (task.LastRunTime.Value.Kind == DateTimeKind.Unspecified
                        ? DateTime.SpecifyKind(task.LastRunTime.Value, DateTimeKind.Utc)
                        : task.LastRunTime.Value.ToUniversalTime())
                    : nowUtc.AddMinutes(-1);

                // 获取下一次运行时间
                DateTime? nextRunUtc = expression.GetNextOccurrence(fromTimeUtc, TimeZoneInfo.Local);

                if (nextRunUtc.HasValue)
                {
                    // 判断是否到了运行时间 (全部用 UTC 比较)
                    if (nextRunUtc.Value <= nowUtc && nextRunUtc.Value > fromTimeUtc)
                    {
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"任务 [{task.Name}] Cron 表达式解析失败: {ex.Message}");
            }
            return false;
        }

        internal async Task ExecuteTaskLogic(ScheduleTask task)
        {
            _logger.LogInformation($"正在执行定时任务: [{task.Name}] ({task.Type}) -> Instance: {task.InstanceId}");

            var executingArgs = new TaskExecutingEventArgs
            {
                TaskId = task.ID,
                TaskName = task.Name,
                TaskType = task.Type,
                InstanceId = task.InstanceId,
                Timestamp = DateTime.Now
            };
            _events.PublishTaskExecuting(executingArgs);
            if (executingArgs.Cancel)
            {
                _logger.LogInformation($"[MSLX-Scheduler] 任务 [{task.Name}] 已被插件拦截取消执行。");
                return;
            }

            try
            {
                var (success, errorMessage) = (task.Type ?? string.Empty).ToLower() switch
                {
                    "command" => _consoleService.SendCommand(task.InstanceId, task.Payload)
                        ? (true, (string?)null)
                        : (false, T("向实例 {0} 发送命令失败", task.InstanceId)),

                    "start" => FormatStartResult(
                        _lifecycleService.StartServer(task.InstanceId),
                        T("启动实例 {0} 失败", task.InstanceId)),

                    "stop" => _lifecycleService.StopServer(task.InstanceId)
                        ? (true, (string?)null)
                        : (false, T("停止实例 {0} 失败", task.InstanceId)),

                    "restart" => await HandleRestartAsync(task.InstanceId, task.Payload),

                    "backup" => _backupService.StartBackupServer(task.InstanceId)
                        ? (true, (string?)null)
                        : (false, T("启动实例 {0} 备份失败", task.InstanceId)),

                    "shell" => await ExecuteShellTaskAsync(task),

                    _ => HandleUnknownTaskType(task.Type ?? string.Empty)
                };

                _events.PublishTaskExecuted(new TaskExecutedEventArgs
                {
                    TaskId = task.ID,
                    TaskName = task.Name,
                    TaskType = task.Type ?? string.Empty,
                    InstanceId = task.InstanceId,
                    Success = success,
                    ErrorMessage = errorMessage,
                    Timestamp = DateTime.Now
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"任务 [{task.Name}] 执行失败");
                _events.PublishTaskExecuted(new TaskExecutedEventArgs
                {
                    TaskId = task.ID,
                    TaskName = task.Name,
                    TaskType = task.Type ?? string.Empty,
                    InstanceId = task.InstanceId,
                    Success = false,
                    ErrorMessage = ex.Message,
                    Timestamp = DateTime.Now
                });
            }
        }

        private async Task<(bool success, string? errorMessage)> ExecuteShellTaskAsync(ScheduleTask task)
        {
            if (!task.RunWhenOffline && !_lifecycleService.IsServerRunning(task.InstanceId))
            {
                _logger.LogInformation($"任务 [{task.Name}] 取消执行：实例 {task.InstanceId} 处于离线状态，且配置为未运行时不执行。");
                return (false, T("实例 {0} 未运行且未启用离线执行，已跳过", task.InstanceId));
            }

            var serverInfo = IConfigBase.ServerList.GetServer(task.InstanceId);
            if (serverInfo == null || string.IsNullOrWhiteSpace(serverInfo.Base))
            {
                _logger.LogWarning($"任务 [{task.Name}] 执行失败: 实例 ID {task.InstanceId} 不存在或工作路径为空");
                return (false, T("实例 ID {0} 不存在或工作路径为空", task.InstanceId));
            }

            bool isWindows = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows);
            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = isWindows ? "cmd.exe" : "/bin/bash",
                Arguments = isWindows ? $"/c \"{task.Payload}\"" : $"-c \"{task.Payload.Replace("\"", "\\\"")}\"",
                WorkingDirectory = serverInfo.Base,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = System.Diagnostics.Process.Start(startInfo);
            if (process == null)
            {
                _logger.LogWarning($"任务 [{task.Name}] 执行失败: 无法启动 Shell 进程");
                return (false, T("无法启动 Shell 进程"));
            }

            _logger.LogInformation($"任务 [{task.Name}] 执行指令于: {serverInfo.Base}");

            // 并发读取标准输出和错误输出，避免缓冲区写满导致 WaitForExitAsync 死锁
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            await stdoutTask;
            string stderr = (await stderrTask).Trim();

            if (process.ExitCode != 0)
            {
                string detail = string.IsNullOrEmpty(stderr)
                    ? T("Shell 命令退出码为 {0}", process.ExitCode)
                    : T("Shell 命令退出码为 {0}: {1}", process.ExitCode, stderr.Length > 500 ? stderr[..500] : stderr);
                _logger.LogWarning($"任务 [{task.Name}] 执行失败: {detail}");
                return (false, detail);
            }

            return (true, null);
        }

        private static (bool success, string? errorMessage) FormatStartResult(
            (bool success, string message) result,
            string fallbackError)
        {
            if (result.success)
            {
                return (true, null);
            }

            return (false, string.IsNullOrWhiteSpace(result.message) ? fallbackError : result.message);
        }

        private (bool success, string? errorMessage) HandleUnknownTaskType(string taskType)
        {
            _logger.LogWarning($"未知的任务类型: {taskType}");
            return (false, T("未知的任务类型: {0}", taskType));
        }

        private static Task DelayIfPositiveAsync(TimeSpan delay)
            => delay > TimeSpan.Zero ? Task.Delay(delay) : Task.CompletedTask;

        private async Task<(bool success, string? errorMessage)> HandleRestartAsync(uint instanceId, string payload)
        {
            // 如果服务器没开，直接开
            if (!_lifecycleService.IsServerRunning(instanceId))
            {
                return FormatStartResult(
                    _lifecycleService.StartServer(instanceId),
                    T("重启前实例未运行，尝试启动实例 {0} 失败", instanceId));
            }

            // 发送倒计时/提示信息
            if (!string.IsNullOrWhiteSpace(payload))
            {
                _consoleService.SendCommand(instanceId, $"say [计划任务] {payload}");
            }
            _consoleService.SendCommand(instanceId, FormatRestartBroadcast(60));

            // 60秒内阶段性通知即将重启
            for (int i = 60; i > 0; i--)
            {
                if (!_lifecycleService.IsServerRunning(instanceId))
                {
                    _logger.LogInformation($"[MSLX-Scheduler] 实例 {instanceId} 在重启倒计时期间已停止，取消重启操作。");
                    return (false, T("实例 {0} 在重启倒计时期间已停止，重启操作已取消", instanceId));
                }

                if (i == 30 || i == 10 || i == 5)
                {
                    _consoleService.SendCommand(instanceId, FormatRestartBroadcast(i));
                }

                await DelayIfPositiveAsync(RestartTickDelay);
            }

            _consoleService.SendCommand(instanceId, "tellraw @a [{\"text\":\"[\",\"color\":\"yellow\"},{\"text\":\"MSLX\",\"color\":\"green\"},{\"text\":\"]\",\"color\":\"yellow\"},{\"text\":\"服务器即将重启...\",\"color\":\"aqua\"}]");
            await DelayIfPositiveAsync(RestartTickDelay); // 确保发包给客户端

            // 执行停止
            bool stopped = _lifecycleService.StopServer(instanceId);
            if (!stopped)
            {
                return (false, T("重启过程中停止实例 {0} 失败", instanceId));
            }

            // 等待进程完全退出
            int retry = 0;
            while (_lifecycleService.IsServerRunning(instanceId) && retry < 30)
            {
                await DelayIfPositiveAsync(RestartTickDelay);
                retry++;
            }

            // 额外缓冲 2s
            await DelayIfPositiveAsync(RestartPostStopDelay);

            // 启动
            var startResult = FormatStartResult(
                _lifecycleService.StartServer(instanceId),
                T("重启后启动实例 {0} 失败", instanceId));
            if (!startResult.success)
            {
                return startResult;
            }

            _logger.LogInformation($"任务触发的重启已完成: Instance {instanceId}");
            return (true, null);
        }

        private static string FormatRestartBroadcast(int seconds)
        {
            return $"tellraw @a [{{\"text\":\"[\",\"color\":\"yellow\"}},{{\"text\":\"MSLX\",\"color\":\"green\"}},{{\"text\":\"]\",\"color\":\"yellow\"}},{{\"text\":\"服务器将在 {seconds} 秒后重启\",\"color\":\"aqua\"}}]";
        }
    }
}
