using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.Events;
using MSLX.SDK.Interfaces;
using MSLX.SDK.IServices;
using MSLX.SDK.Models;
using System.IO.Compression;

using MSLX.Daemon.Services;
using MSLX.SDK.Models.Files;

namespace MSLX.Daemon.Services.InstanceServices;

/// <summary>
/// 实例备份服务：世界存档的保存指令编排、压缩打包、滚动清理。
/// 注册为 DI 单例。
/// </summary>
public class InstanceBackupService : IInstanceBackupService
{
    private readonly ILogger<InstanceBackupService> _logger;
    private readonly IMSLXEvents _events;
    private readonly InstanceStateStore _stateStore;
    private readonly InstanceConsoleService _console;
    private readonly IInstanceLifecycleService _lifecycle;
    private readonly IInstanceConsoleService _consoleService;
    private readonly BackgroundTaskManager _taskManager;

    public InstanceBackupService(
        ILogger<InstanceBackupService> logger,
        IMSLXEvents events,
        InstanceStateStore stateStore,
        InstanceConsoleService console,
        IInstanceLifecycleService lifecycle,
        IInstanceConsoleService consoleService,
        BackgroundTaskManager taskManager)
    {
        _logger = logger;
        _events = events;
        _stateStore = stateStore;
        _console = console;
        _lifecycle = lifecycle;
        _consoleService = consoleService;
        _taskManager = taskManager;
    }


    public bool StartBackupServer(uint instanceId, string userId = "")
    {
        if (_stateStore.Get(instanceId) is { } context && _stateStore.TryBeginWorldOperation(instanceId, restoring: false))
        {
            _ = Task.Run(() => RunBackupAsync(instanceId, context, userId));
            return true;
        }

        return false;
    }

    public Task BackupServer(uint instanceId, ServerContext context, string userId = "")
    {
        if (!_stateStore.TryBeginWorldOperation(instanceId, restoring: false))
        {
            _logger.LogWarning($"[Backup] 忽略备份请求，实例 {instanceId} 正在备份中。");
            _console.RecordLog(instanceId, context, "[MSLX-Backup] 正在备份中，请勿重复操作。");
            return Task.CompletedTask;
        }

        return RunBackupAsync(instanceId, context, userId);
    }

    private async Task RunBackupAsync(uint instanceId, ServerContext context, string userId)
    {
        bool isBedrock = false;
        DateTime backupStartTime = DateTime.Now;
        McServerInfo.ServerInfo? server = null;
        string? bgTaskId = null;
        CancellationToken bgCt = CancellationToken.None;
        string backupPath = "";
        string? temporaryPath = null;

        try
        {
            context.IsBackuping = true;
            server = IConfigBase.ServerList.GetServer(instanceId);
            if (server == null) return;

            string backupDir = BackupArchive.GetDirectory(server);
            string backupFileStem = $"mslx-backup_{backupStartTime:yyyyMMdd_HHmmss}";
            string backupFileName = backupFileStem + ".zip";

            // 注册后台任务
            var (bgTask, token) = _taskManager.CreateTask(
                userId,
                instanceId,
                TaskType.Backup,
                Msg("备份存档: {0}", server.Name),
                backupFileName
            );
            bgTaskId = bgTask.Id;
            bgCt = token;
            _taskManager.UpdateProgress(bgTaskId, 0, Msg("正在准备备份..."));

            var backupStartingArgs = new BackupStartingEventArgs
            {
                InstanceId = instanceId,
                ServerInfo = server,
                BackupDirectory = backupDir,
                Timestamp = backupStartTime
            };
            _events.PublishBackupStarting(backupStartingArgs);
            if (backupStartingArgs.Cancel)
            {
                _console.RecordLog(instanceId, context, $"[MSLX-Backup] 备份已被插件取消: {backupStartingArgs.CancelReason ?? "无"}");
                _logger.LogInformation($"实例 [{instanceId}] 备份已被插件取消: {backupStartingArgs.CancelReason ?? "无"}");
                if (!string.IsNullOrEmpty(bgTaskId))
                {
                    _taskManager.UpdateProgress(bgTaskId, 100, Msg("备份已被插件取消: {0}", backupStartingArgs.CancelReason ?? Msg("无")), TaskState.Canceled);
                }
                return;
            }

            // 拦截基岩版逻辑
            string serverDir = ServerPropertiesPathUtils.ResolveServerDirectory(server);
            if (BackupArchive.HasBedrockExecutable(serverDir) ||
                (!string.Equals(serverDir, server.Base, StringComparison.OrdinalIgnoreCase) &&
                 BackupArchive.HasBedrockExecutable(server.Base)))
            {
                isBedrock = true;
            }

            if (_lifecycle.IsServerRunning(instanceId))
            {
                if (!string.IsNullOrEmpty(bgTaskId))
                {
                    _taskManager.UpdateProgress(bgTaskId, 0, Msg("正在通知服务端保存世界并等待同步..."));
                }

                if (isBedrock)
                {
                    _consoleService.SendCommand(instanceId, "save hold");
                    if (PlatFormServices.GetOs() == "Windows") // Windows下目前输入中文会乱码 暂时这么解决叭
                    {
                        _consoleService.SendCommand(instanceId,
                            "tellraw @a {\"rawtext\":[{\"text\":\"[MSLX] Backup in progress ~\"}]}");
                    }
                    else
                    {
                        _consoleService.SendCommand(instanceId,
                            "tellraw @a {\"rawtext\":[{\"text\":\"§e[§aMSLX§e] §b正在进行服务器存档备份，请勿关闭服务器哦，否则可能造成回档！备份期间不会影响正常游戏~\"}]}");
                    }

                    _console.RecordLog(instanceId, context, "[MSLX-Backup] 正在备份基岩版服务器存档...");
                    await Task.Delay(server.BackupDelay * 1000, bgCt);
                }
                else
                {
                    _consoleService.SendCommand(instanceId, "save-off");
                    await Task.Delay(1000, bgCt);
                    _consoleService.SendCommand(instanceId, "save-all");
                    _consoleService.SendCommand(instanceId,
                        "tellraw @a [{\"text\":\"[\",\"color\":\"yellow\"},{\"text\":\"MSLX\",\"color\":\"green\"},{\"text\":\"]\",\"color\":\"yellow\"},{\"text\":\"正在进行服务器存档备份，请勿关闭服务器哦，否则可能造成回档！备份期间不会影响正常游戏~\",\"color\":\"aqua\"}]");
                    _console.RecordLog(instanceId, context, "[MSLX-Backup] 正在备份服务器存档...");

                    await Task.Delay(server.BackupDelay * 1000, bgCt); // 等待延迟时间进行保存
                }
            }

            // 获取需要备份的内容（兼容 MCDR / 自定义子目录及 server.WorldPath）
            var (foldersToCompress, archiveRootDir) = ResolveWorldFolders(server, serverDir, isBedrock);

            // 确保有文件夹需要备份
            if (foldersToCompress.Count == 0)
            {
                _logger.LogWarning("未找到任何世界存档文件夹（包括主世界、下界、末地），备份失败！");
                if (!string.IsNullOrEmpty(bgTaskId))
                {
                    _taskManager.SetFailed(bgTaskId, Msg("未找到任何世界存档文件夹（包括主世界、下界、末地），备份失败！"));
                }
                _events.PublishBackupFailed(new BackupFailedEventArgs
                {
                    InstanceId = instanceId,
                    ServerInfo = server,
                    ErrorMessage = T("未找到任何世界存档文件夹（包括主世界、下界、末地），备份失败！"),
                    Timestamp = DateTime.Now
                });

                if (_lifecycle.IsServerRunning(instanceId))
                {
                    if (isBedrock)
                    {
                        _consoleService.SendCommand(instanceId, "save resume");
                        if (PlatFormServices.GetOs() == "Windows")
                        {
                            _consoleService.SendCommand(instanceId,
                                "tellraw @a {\"rawtext\":[{\"text\":\"[MSLX] Backup failed !\"}]}");
                        }
                        else
                        {
                            _consoleService.SendCommand(instanceId,
                                "tellraw @a {\"rawtext\":[{\"text\":\"§e[§aMSLX§e] §c备份失败！未找到任何世界存档文件夹！\"}]}");
                        }
                    }
                    else
                    {
                        _consoleService.SendCommand(instanceId, "save-on");
                        _consoleService.SendCommand(instanceId,
                            "tellraw @a [{\"text\":\"[\",\"color\":\"yellow\"},{\"text\":\"MSLX\",\"color\":\"green\"},{\"text\":\"]\",\"color\":\"yellow\"},{\"text\":\"备份失败！未找到任何世界存档文件夹！\",\"color\":\"red\"}]");
                    }
                }

                return;
            }

            Directory.CreateDirectory(backupDir);
            temporaryPath = Path.Combine(backupDir, $".mslx-backup-{Guid.NewGuid():N}.tmp");

            // 扫描并收集文件清单
            if (!string.IsNullOrEmpty(bgTaskId))
            {
                _taskManager.UpdateProgress(bgTaskId, 10, Msg("正在扫描世界存档文件..."));
            }
            var allFilesToBackup = new List<string>();
            void CollectBackupFiles(string currentDir)
            {
                bgCt.ThrowIfCancellationRequested();
                BackupArchive.EnsureNoLinks(server.Base, currentDir);
                if (BackupArchive.IsWithin(currentDir, backupDir) && foldersToCompress.Contains(currentDir))
                    throw Msg("备份目录位于要备份的存档内").AsException(text => new IOException(text));

                foreach (var file in Directory.GetFiles(currentDir))
                {
                    if (!Path.GetFileName(file).Equals("session.lock", StringComparison.OrdinalIgnoreCase))
                    {
                        BackupArchive.EnsureNoLinks(currentDir, file);
                        allFilesToBackup.Add(file);
                    }
                }
                foreach (var subDir in Directory.GetDirectories(currentDir))
                {
                    CollectBackupFiles(subDir);
                }
            }
            foreach (var folderPath in foldersToCompress)
            {
                CollectBackupFiles(folderPath);
            }

            int totalFiles = allFilesToBackup.Count;
            int processedFiles = 0;
            DateTime lastReportTime = DateTime.MinValue;

            // 开始压缩
            _console.RecordLog(instanceId, context, $"[MSLX-Backup] 正在压缩服务器存档 (共 {totalFiles} 个文件)...");
            await using (FileStream zipToOpen = new FileStream(temporaryPath, FileMode.CreateNew))
            {
                using (ZipArchive archive = new ZipArchive(zipToOpen, ZipArchiveMode.Create, leaveOpen: true))
                {
                    foreach (var file in allFilesToBackup)
                    {
                        bgCt.ThrowIfCancellationRequested();

                        string entryName = Path.GetRelativePath(archiveRootDir, file);
                        try
                        {
                            await using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                            {
                                ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                                entry.LastWriteTime = File.GetLastWriteTime(file);
                                using (Stream entryStream = entry.Open())
                                {
                                    await fs.CopyToAsync(entryStream, bgCt);
                                }
                            }
                        }
                        catch (IOException ex)
                        {
                            throw Msg("无法以共享只读模式打开文件 '{0}'。服务器施加了排他锁。错误: {1}", entryName, TaskText.FromException(ex)).AsException(text => new IOException(text, ex));
                        }

                        processedFiles++;
                        if (processedFiles == totalFiles || processedFiles % 15 == 0 || (DateTime.Now - lastReportTime).TotalMilliseconds >= 300)
                        {
                            lastReportTime = DateTime.Now;
                            int prog = 10 + (int)((processedFiles * 85.0) / Math.Max(1, totalFiles));
                            if (!string.IsNullOrEmpty(bgTaskId))
                            {
                                _taskManager.UpdateProgress(bgTaskId, prog, Msg("正在压缩: {0} ({1}/{2})", Path.GetFileName(file), processedFiles, totalFiles));
                            }
                        }
                    }
                }
                zipToOpen.Flush(flushToDisk: true);
            }

            if (!string.IsNullOrEmpty(bgTaskId))
            {
                _taskManager.UpdateProgress(bgTaskId, 96, Msg("正在校验备份..."));
            }
            await BackupArchive.ProcessAsync(temporaryPath, null, bgCt);
            List<string> deleted;
            lock (BackupArchive.CatalogLock)
            {
                int suffix = 0;
                do
                {
                    backupFileName = suffix == 0 ? backupFileStem + ".zip" : $"{backupFileStem}_{suffix}.zip";
                    backupPath = Path.Combine(backupDir, backupFileName);
                    suffix++;
                } while (File.Exists(backupPath) || Directory.Exists(backupPath));

                if (!string.IsNullOrEmpty(bgTaskId))
                    _taskManager.CommitIfNotCanceled(bgTaskId, () => File.Move(temporaryPath, backupPath));
                else
                    File.Move(temporaryPath, backupPath);
                bgTask.TargetName = backupFileName;
                deleted = RollBackups(backupDir, backupPath, server.BackupMaxCount, instanceId);
            }

            foreach (string deletedPath in deleted)
            {
                string deletedName = Path.GetFileName(deletedPath);
                try
                {
                    _events.PublishBackupDeleted(new BackupDeletedEventArgs
                    {
                        InstanceId = instanceId,
                        BackupFilePath = deletedPath,
                        BackupFileName = deletedName,
                        IsAutoRoll = true,
                        Timestamp = DateTime.Now
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "发布旧备份删除事件失败: {Backup}", deletedName);
                }

                _console.RecordLog(instanceId, context, $"[MSLX-Backup] 已删除旧备份：{deletedName}");
            }

            // 输出备份信息
            if (_lifecycle.IsServerRunning(instanceId))
            {
                try
                {
                    FileInfo backupFileInfo = new FileInfo(backupPath);
                    string fileName = backupFileInfo.Name;
                    long fileSizeInBytes = backupFileInfo.Length;
                    string formattedSize;
                    if (fileSizeInBytes > 1024 * 1024 * 1024)
                    {
                        formattedSize = $"{fileSizeInBytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
                    }
                    else if (fileSizeInBytes > 1024 * 1024)
                    {
                        formattedSize = $"{fileSizeInBytes / (1024.0 * 1024.0):F2} MB";
                    }
                    else if (fileSizeInBytes > 1024)
                    {
                        formattedSize = $"{fileSizeInBytes / 1024.0:F2} KB";
                    }
                    else
                    {
                        formattedSize = $"{fileSizeInBytes} Bytes";
                    }

                    string tellrawMessage;

                    if (isBedrock)
                    {
                        tellrawMessage =
                            $"tellraw @a {{\"rawtext\":[{{\"text\":\"§e[§aMSLX§e]§b 服务器存档备份完成！\\n§7文件名: §f{fileName}\\n§7大小: §f{formattedSize}\"}}]}}";

                        _consoleService.SendCommand(instanceId, "save resume");
                    }
                    else
                    {
                        tellrawMessage = $"tellraw @a [";
                        tellrawMessage += "{\"text\":\"[\",\"color\":\"yellow\"},";
                        tellrawMessage += "{\"text\":\"MSLX\",\"color\":\"green\"},";
                        tellrawMessage += "{\"text\":\"]\",\"color\":\"yellow\"},";
                        tellrawMessage += "{\"text\":\" 服务器存档备份完成！\\n\",\"color\":\"aqua\"},";
                        tellrawMessage += $"{{\"text\":\"文件名: \",\"color\":\"gray\"}},";
                        tellrawMessage += $"{{\"text\":\"{fileName}\",\"color\":\"white\"}},";
                        tellrawMessage += $"{{\"text\":\"\\n大小: \",\"color\":\"gray\"}},";
                        tellrawMessage += $"{{\"text\":\"{formattedSize}\",\"color\":\"white\"}}";
                        tellrawMessage += "]";

                        _consoleService.SendCommand(instanceId, "save-on");
                    }

                    if (PlatFormServices.GetOs() == "Windows" && isBedrock)
                    {
                        _consoleService.SendCommand(instanceId,
                            "tellraw @a {\"rawtext\":[{\"text\":\"[MSLX] Backup finished !\"}]}");
                    }
                    else
                    {
                        _consoleService.SendCommand(instanceId, tellrawMessage);
                    }
                }
                catch (Exception ex)
                {
                    _console.RecordLog(instanceId, context, "[MSL备份] 无法获取备份文件信息：" + ex.Message);
                    _logger.LogWarning("无法获取备份文件信息：" + ex.ToString());

                    // 异常
                    if (isBedrock)
                    {
                        _consoleService.SendCommand(instanceId, "save resume");
                        if (PlatFormServices.GetOs() == "Windows")
                        {
                            _consoleService.SendCommand(instanceId,
                                "tellraw @a {\"rawtext\":[{\"text\":\"[MSLX] Backup finished !\"}]}");
                        }
                        else
                        {
                            _consoleService.SendCommand(instanceId,
                                "tellraw @a {\"rawtext\":[{\"text\":\"§e[§aMSLX§e] §b服务器存档备份完成！\"}]}");
                        }
                    }
                    else
                    {
                        _consoleService.SendCommand(instanceId, "save-on");
                        _consoleService.SendCommand(instanceId,
                            "tellraw @a [{\"text\":\"[\",\"color\":\"yellow\"},{\"text\":\"MSLX\",\"color\":\"green\"},{\"text\":\"]\",\"color\":\"yellow\"},{\"text\":\"服务器存档备份完成！\",\"color\":\"aqua\"}]");
                    }
                }
            }

            _console.RecordLog(instanceId, context, $"[MSLX-Backup] 存档备份成功！已保存至：{backupPath}");
            _logger.LogInformation($"[MSLX-Backup] 存档备份成功！已保存至：{backupPath}");

            try
            {
                FileInfo backupFileInfo = new FileInfo(backupPath);
                long fileSize = backupFileInfo.Exists ? backupFileInfo.Length : 0;
                string fmtSize = fileSize switch
                {
                    >= 1073741824 => $"{fileSize / (1024.0 * 1024.0 * 1024.0):F2} GB",
                    >= 1048576 => $"{fileSize / (1024.0 * 1024.0):F2} MB",
                    >= 1024 => $"{fileSize / 1024.0:F2} KB",
                    _ => $"{fileSize} Bytes"
                };

                if (!string.IsNullOrEmpty(bgTaskId))
                {
                    _taskManager.SetSuccess(bgTaskId, Msg("备份完成！大小: {0}", fmtSize));
                }

                _events.PublishBackupCompleted(new BackupCompletedEventArgs
                {
                    InstanceId = instanceId,
                    ServerInfo = server,
                    BackupFilePath = backupPath,
                    BackupFileName = backupFileInfo.Name,
                    FileSizeBytes = fileSize,
                    FormattedSize = fmtSize,
                    Duration = DateTime.Now - backupStartTime,
                    Timestamp = DateTime.Now
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"[MSLX-Backup] 发布 BackupCompleted 事件失败: {ex.Message}");
            }
        }
        catch (OperationCanceledException) when (bgCt.IsCancellationRequested)
        {
            _logger.LogInformation($"[MSLX-Backup] 实例 [{instanceId}] 备份已被用户取消。");
            _console.RecordLog(instanceId, context, "[MSLX-Backup] 备份已被用户取消。");
            if (!string.IsNullOrEmpty(bgTaskId))
            {
                _taskManager.UpdateProgress(bgTaskId, 100, Msg("备份已被用户取消"), TaskState.Canceled);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError($"备份服务器失败 {instanceId}, {ex.Message}");
            _console.RecordLog(instanceId, context, $"[MSLX-Backup] 备份失败：{ex.Message}");
            if (!string.IsNullOrEmpty(bgTaskId))
            {
                _taskManager.SetFailed(bgTaskId, TaskText.FromException(ex));
            }
            _events.PublishBackupFailed(new BackupFailedEventArgs
            {
                InstanceId = instanceId,
                ServerInfo = server,
                ErrorMessage = ex.Message,
                Exception = ex,
                Timestamp = DateTime.Now
            });
        }
        finally
        {
            try
            {
                if (temporaryPath != null) File.Delete(temporaryPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "删除临时备份失败: {Backup}", temporaryPath);
            }

            try
            {
                if (_lifecycle.IsServerRunning(instanceId))
                    _consoleService.SendCommand(instanceId, isBedrock ? "save resume" : "save-on");
            }
            finally
            {
                context.IsBackuping = false;
                _stateStore.EndWorldOperation(instanceId);
            }
        }
    }

    private List<string> RollBackups(string directory, string publishedPath, int maxBackups, uint instanceId)
    {
        var deleted = new List<string>();
        if (maxBackups <= 0) maxBackups = 20;
        try
        {
            var current = IConfigBase.ServerList?.GetServer(instanceId);
            if (current != null &&
                BackupArchive.FindSharedBackupInstance(current, IConfigBase.ServerList!.GetServerList()) is { } shared)
            {
                _logger.LogWarning("实例 {InstanceId} 与实例 {SharedId} 共用备份目录 {Directory}，已跳过自动轮替以避免误删",
                    instanceId, shared.ID, directory);
                return deleted;
            }

            var olderBackups = new DirectoryInfo(directory).GetFiles(BackupArchive.FilePattern)
                .Where(file => file.FullName != publishedPath)
                .OrderBy(file => file.Name, StringComparer.Ordinal)
                .ToList();
            foreach (var file in olderBackups.Take(olderBackups.Count + 1 - maxBackups))
            {
                try
                {
                    file.Delete();
                    deleted.Add(file.FullName);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "删除旧备份失败: {Backup}", file.FullName);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "轮替实例 {InstanceId} 的旧备份失败", instanceId);
        }
        return deleted;
    }

    // 递归压缩方法
    public static async Task CompressFolder(string rootPath, string currentPath, ZipArchive archive)
    {
        string[] files = Directory.GetFiles(currentPath);

        foreach (string file in files)
        {
            // 排除 session.lock
            if (Path.GetFileName(file).Equals("session.lock", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // 计算相对路径 (作为压缩包内的文件名)
            string entryName = Path.GetRelativePath(rootPath, file);

            try
            {
                // 共享只读打开
                await using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    // 在压缩包中创建条目
                    ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);

                    // 最后修改时间
                    entry.LastWriteTime = File.GetLastWriteTime(file);

                    // 文件流复制到压缩包条目流中
                    using (Stream entryStream = entry.Open())
                    {
                        await fs.CopyToAsync(entryStream);
                    }
                }
            }
            catch (IOException ex)
            {
                throw Msg("无法以共享只读模式打开文件 '{0}'。服务器施加了排他锁。错误: {1}", entryName, TaskText.FromException(ex)).AsException(text => new IOException(text, ex));
            }
        }

        // 递归处理子文件夹
        string[] folders = Directory.GetDirectories(currentPath);
        foreach (string folder in folders)
        {
            await CompressFolder(rootPath, folder, archive);
        }
    }

    private (List<string> Folders, string ArchiveRootDir) ResolveWorldFolders(
        McServerInfo.ServerInfo server, string serverDir, bool isBedrock)
    {
        foreach (var candidate in BackupArchive.GetWorldCandidates(server, serverDir, isBedrock, logger: _logger))
        {
            var matched = BackupArchive.GetWorldDirectories(candidate).Where(Directory.Exists).ToList();
            if (matched.Count > 0) return (matched, Path.GetDirectoryName(candidate) ?? serverDir);
        }
        return ([], serverDir);
    }

}
