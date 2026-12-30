using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using CliWrap;
using CliWrap.Buffered;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.Interfaces;
using MSLX.SDK.IServices;
using MSLX.SDK.Models;
using MSLX.SDK.Models.Files;

namespace MSLX.Daemon.Services.InstanceServices;

public sealed class BackupOperationRequest
{
    [Required]
    public string FileName { get; set; } = "";
    [Required]
    public string Action { get; set; } = "";
    public string StopMode { get; set; } = "manual";
    public bool KeepCurrent { get; set; } = true;
}

public sealed class InstanceBackupOperations(
    InstanceStateStore state,
    BackgroundTaskManager tasks,
    InstanceConsoleService console,
    IInstanceConsoleService instanceConsole,
    IMSLXEvents events,
    ILogger<InstanceBackupOperations> logger)
{
    internal string? Queue(McServerInfo.ServerInfo server, string archivePath, BackupOperationRequest request, string userId)
    {
        uint id = (uint)server.ID;
        bool inPlace = request.Action == "restore";
        if (inPlace && !state.TryBeginWorldOperation(id, restoring: true))
            return null;

        try
        {
            TaskText title = request.Action switch
            {
                "verify" => Msg("校验备份"),
                "extract" => Msg("恢复到新目录"),
                _ => Msg("恢复原实例")
            };
            var (task, token) = tasks.CreateTask(userId, id,
                request.Action == "verify" ? TaskType.BackupVerify : TaskType.BackupRestore,
                TaskText.Format("{0} · {1}", title, server.Name), request.FileName);
            _ = Task.Run(() => RunAsync(server, archivePath, request, task.Id, token));
            return task.Id;
        }
        catch
        {
            if (inPlace) state.EndWorldOperation(id);
            throw;
        }
    }

    private async Task RunAsync(McServerInfo.ServerInfo server, string archivePath, BackupOperationRequest request,
        string taskId, CancellationToken token)
    {
        uint id = (uint)server.ID;
        TaskText? result = null;
        Exception? failure = null;
        try
        {
            string currentArchivePath = BackupArchive.GetPath(GetCurrentServer(id), request.FileName);
            if (!string.Equals(archivePath, currentArchivePath, StringComparison.Ordinal))
                throw Msg("备份目录已变化，请重新提交任务").AsException(text => new InvalidOperationException(text));

            tasks.UpdateProgress(taskId, 0, Msg("正在读取备份文件..."));
            switch (request.Action)
            {
                case "verify":
                    await BackupArchive.ProcessAsync(archivePath, null, token,
                        percent => tasks.UpdateProgress(taskId, percent, Msg("正在校验 ZIP 文件...")));
                    token.ThrowIfCancellationRequested();
                    result = Msg("备份校验通过 · {0}", request.FileName);
                    break;
                case "extract":
                    result = await ExtractAsync(server, archivePath, taskId);
                    break;
                default:
                    result = await RestoreAsync(server, archivePath, request, taskId);
                    break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            tasks.UpdateProgress(taskId, 0, request.Action == "verify" ? Msg("备份校验已取消") : Msg("任务已取消"), TaskState.Canceled);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "实例 {InstanceId} 的备份任务 {TaskId} 失败", id, taskId);
            failure = ex;
        }
        finally
        {
            if (request.Action == "restore") state.EndWorldOperation(id);
        }
        if (failure != null) tasks.SetFailed(taskId, TaskText.FromException(failure));
        else if (result != null) tasks.SetSuccess(taskId, result);
    }

    private async Task<TaskText> ExtractAsync(McServerInfo.ServerInfo server, string archivePath, string taskId)
    {
        string basePath = Path.GetFullPath(server.Base);
        string outputRoot = Path.Combine(basePath, "mslx-restores");
        if (GetWorldCandidates(server).Any(world => BackupArchive.IsWithin(world, outputRoot) ||
                                                  BackupArchive.IsWithin(outputRoot, world)))
            throw Msg("新目录恢复位置与实例存档重叠，请检查 WorldPath").AsException(text => new InvalidOperationException(text));

        string suffix = Guid.NewGuid().ToString("N");
        string destination = Path.Combine(outputRoot, $"restore-{DateTime.Now:yyyyMMdd_HHmmss}-{suffix}");
        string staging = Path.Combine(outputRoot, $".incoming-{suffix}");
        BackupArchive.EnsureNoLinks(basePath, staging);
        Directory.CreateDirectory(staging);
        try
        {
            await BackupArchive.ProcessAsync(archivePath, staging, CancellationToken.None,
                percent => tasks.UpdateProgress(taskId, percent, Msg("正在校验并解压到暂存目录...")));
            lock (state.GetOperationLock((uint)server.ID))
            {
                if (Path.GetFullPath(GetCurrentServer((uint)server.ID).Base) != basePath)
                    throw Msg("实例目录已变化，请重新提交任务").AsException(text => new InvalidOperationException(text));

                BackupArchive.EnsureNoLinks(basePath, staging);
                Directory.Move(staging, destination);
            }
            return Msg("已恢复到新目录 · {0}", Path.GetRelativePath(basePath, destination));
        }
        finally
        {
            CleanWorkspace(basePath, staging);
        }
    }

    private async Task<TaskText> RestoreAsync(McServerInfo.ServerInfo server, string archivePath,
        BackupOperationRequest request, string taskId)
    {
        uint id = (uint)server.ID;
        bool autoStop = request.StopMode == "auto";
        if (!autoStop && !IsStoppedForRestore(id))
            throw Msg("请先手动停服，或选择自动停服").AsException(text => new InvalidOperationException(text));

        string basePath = Path.GetFullPath(server.Base);
        string? workspace = null;
        string? staging = null;
        string? previous = null;
        List<WorldMove>? moves = null;
        string journal = InstanceStateStore.GetPendingRestorePath(id);
        bool journalWritten = false;
        bool committed = false;
        try
        {
            await BackupArchive.ProcessAsync(archivePath, null, CancellationToken.None,
                percent => tasks.UpdateProgress(taskId, percent * 75 / 100, Msg("正在校验并解压备份...")),
                roots =>
                {
                    var targets = ResolveTargets(server, archivePath, roots);
                    string parent = Path.GetDirectoryName(targets[0])!;
                    workspace = Path.Combine(parent, $"mslx-before-restore-{DateTime.Now:yyyyMMdd_HHmmss}-{Guid.NewGuid():N}");
                    staging = Path.Combine(workspace, "incoming");
                    previous = Path.Combine(workspace, "previous");
                    BackupArchive.EnsureNoLinks(basePath, staging);
                    Directory.CreateDirectory(staging);
                    moves = targets.Select(target => new WorldMove(target,
                        Path.Combine(staging, Path.GetFileName(target)),
                        Path.Combine(previous, Path.GetFileName(target)), Directory.Exists(target))).ToList();
                    return staging;
                });

            var worldMoves = moves ?? throw Msg("备份没有可恢复的世界目录").AsException(text => new InvalidDataException(text));
            if (!ContainsPrimaryWorld(server, worldMoves[0].Incoming))
                throw Msg("备份缺少主世界的 level.dat，请恢复到新目录检查").AsException(text => new InvalidDataException(text));

            tasks.UpdateProgress(taskId, 78, Msg("正在确认实例停服..."));
            await ConfirmStoppedForRestoreAsync(id, server, autoStop);
            tasks.UpdateProgress(taskId, 88, Msg("正在保留并切换存档目录..."));
            var completedMoves = new List<(string Source, string Destination)>();
            lock (state.GetOperationLock(id))
            {
                if (!IsStoppedForRestore(id))
                    throw Msg("实例状态已变化，请重新提交任务").AsException(text => new InvalidOperationException(text));

                var current = GetCurrentServer(id);
                if (BackupArchive.GetPath(current, request.FileName) != archivePath ||
                    !ContainsPrimaryWorld(current, worldMoves[0].Incoming))
                    throw Msg("实例的备份或主世界配置已变化，请重新提交任务").AsException(text => new InvalidOperationException(text));
                var incomingRoots = worldMoves.Select(move => (Path.GetFileName(move.Incoming), true)).ToList();
                var currentTargets = ResolveTargets(current, archivePath, incomingRoots);
                if (!worldMoves.Select(move => move.Live).SequenceEqual(currentTargets) ||
                    worldMoves.Any(move => move.HadOriginal != Directory.Exists(move.Live)))
                    throw Msg("实例存档位置已变化，请重新提交任务").AsException(text => new InvalidOperationException(text));

                BackupArchive.EnsureNoLinks(basePath, staging!);
                BackupArchive.EnsureNoLinks(basePath, previous!);
                foreach (var move in worldMoves)
                    BackupArchive.EnsureNoLinks(staging!, move.Incoming);
                Directory.CreateDirectory(previous!);
                WriteJournal(journal, archivePath, workspace!, worldMoves);
                journalWritten = true;
                try
                {
                    foreach (var move in worldMoves.Where(move => move.HadOriginal))
                        Move(move.Live, move.Previous);
                    foreach (var move in worldMoves)
                        Move(move.Incoming, move.Live);

                    File.Delete(journal);
                    journalWritten = false;
                    committed = true;
                }
                catch (Exception ex)
                {
                    try
                    {
                        foreach (var (source, destination) in completedMoves.AsEnumerable().Reverse())
                            Directory.Move(destination, source);
                        File.Delete(journal);
                        journalWritten = false;
                    }
                    catch (Exception rollbackError)
                    {
                        logger.LogError(rollbackError, "实例 {InstanceId} 的恢复回滚失败，记录: {Journal}", id, journal);
                        throw Msg("存档切换与回滚未完成，请根据 {0} 核对目录后再开服 · {1}", journal, TaskText.FromException(ex)).AsException(text => new IOException(text, ex));
                    }
                    throw Msg("存档切换失败，原目录已恢复 · {0}", TaskText.FromException(ex)).AsException(text => new IOException(text, ex));
                }
            }

            if (request.KeepCurrent && worldMoves.Any(move => move.HadOriginal))
                return Msg("存档已恢复，恢复前的存档位于 {0}。实例已停服。", Path.GetRelativePath(basePath, previous!));

            if (!CleanWorkspace(basePath, workspace!))
                return Msg("存档已恢复。旧目录清理失败，副本仍位于 {0}。实例已停服。", Path.GetRelativePath(basePath, workspace!));
            return Msg("存档已恢复，实例已停服。");

            void Move(string from, string to)
            {
                Directory.Move(from, to);
                completedMoves.Add((from, to));
            }
        }
        finally
        {
            if (!journalWritten && workspace != null)
            {
                if (committed)
                    CleanWorkspace(basePath, staging!);
                else
                    CleanWorkspace(basePath, workspace);
            }
        }
    }

    private List<string> ResolveTargets(McServerInfo.ServerInfo server, string archivePath,
        IReadOnlyList<(string Name, bool Directory)> roots)
    {
        var incompatible = Msg("备份的世界目录无法与实例存档安全匹配，请恢复到新目录");
        string basePath = Path.GetFullPath(server.Base);
        string backupDir = BackupArchive.GetDirectory(server);
        var otherInstances = IConfigBase.ServerList.GetServerList().Where(other => other.ID != server.ID).ToList();
        if (roots.Any(root => !root.Directory) ||
            BackupArchive.FindSharedBackupInstance(server, otherInstances) != null)
            throw incompatible.AsException(text => new InvalidOperationException(text));

        var rootNames = roots.Select(root => root.Name).ToHashSet(StringComparer.Ordinal);
        var candidates = GetWorldCandidates(server, forRestore: true);
        var existing = candidates.FirstOrDefault(candidate =>
            BackupArchive.GetWorldDirectories(candidate).Any(Directory.Exists));
        var matching = candidates.Where(candidate => rootNames.Contains(Path.GetFileName(candidate))).ToList();
        string? main = existing ?? (matching.Count == 1 ? matching[0] : null);
        if (main == null || !rootNames.Contains(Path.GetFileName(main)))
            throw incompatible.AsException(text => new InvalidOperationException(text));

        var worldDirs = BackupArchive.GetWorldDirectories(main);
        var targets = worldDirs.Where(path => rootNames.Contains(Path.GetFileName(path))).ToList();
        if (targets.Count != roots.Count || worldDirs.Except(targets).Any(Directory.Exists))
            throw incompatible.AsException(text => new InvalidOperationException(text));

        foreach (var target in targets)
        {
            BackupArchive.EnsureNoLinks(basePath, target);
            if (string.Equals(basePath, target, BackupArchive.PathComparison) ||
                File.Exists(target) || !Directory.Exists(Path.GetDirectoryName(target)) ||
                BackupArchive.IsWithin(target, archivePath) || BackupArchive.IsWithin(target, backupDir) ||
                otherInstances.Any(other => !string.IsNullOrWhiteSpace(other.Base) &&
                    (BackupArchive.IsWithin(other.Base, target) || BackupArchive.IsWithin(target, other.Base))))
                throw incompatible.AsException(text => new InvalidOperationException(text));
        }

        return targets;
    }

    private bool IsStoppedForRestore(uint instanceId) =>
        !state.IsRestarting(instanceId) && state.Get(instanceId) == null;

    private async Task ConfirmStoppedForRestoreAsync(uint instanceId, McServerInfo.ServerInfo server, bool autoStop)
    {
        var context = state.Get(instanceId);
        if (context != null && autoStop)
        {
            if (context.IsInitializing)
                throw Msg("实例正在启动，请稍后重试").AsException(text => new InvalidOperationException(text));

            var timeout = TimeSpan.FromSeconds(Math.Clamp((long)server.ForceExitDelay, 1, 600) + 5);
            using var deadline = new CancellationTokenSource(timeout);
            bool initiatedStop = false;
            try
            {
                if (!context.IsStopping && !context.IsProcessExited)
                {
                    context.IsStopping = true;
                    initiatedStop = true;
                    bool sent = await Task.Run(() => InstanceLifecycleService.SendStopSignal(
                            instanceId, context, server, events, console, instanceConsole, requireSignal: true))
                        .WaitAsync(deadline.Token);
                    if (!sent && state.Get(instanceId) != null)
                    {
                        context.IsStopping = false;
                        throw Msg("未能发送停服指令，请手动停服后重试").AsException(text => new InvalidOperationException(text));
                    }
                }

                while (state.Get(instanceId) != null)
                    await Task.Delay(250, deadline.Token);
                if (context.StopWasForced)
                    throw Msg("实例被强制停止，请确认当前存档后使用手动停服模式重试").AsException(text => new InvalidOperationException(text));
            }
            catch (OperationCanceledException)
            {
                if (initiatedStop && state.Get(instanceId) == context)
                {
                    lock (context.StateLock)
                    {
                        if (!context.IsProcessExited) context.IsStopping = false;
                    }
                }
                throw Msg("等待实例停服超时，请检查实例状态").AsException(text => new InvalidOperationException(text));
            }
        }

        if (!IsStoppedForRestore(instanceId))
            throw Msg("请等待实例完全停止后再恢复").AsException(text => new InvalidOperationException(text));

        if (server.Java is "docker-java" or "docker-custom")
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            BufferedCommandResult result;
            try
            {
                result = await Cli.Wrap(OperatingSystem.IsWindows() ? "docker.exe" : "docker")
                    .WithArguments(["ps", "--filter", $"name=^/mslx-container-{instanceId}$", "--quiet"])
                    .WithValidation(CommandResultValidation.None).ExecuteBufferedAsync(deadline.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or System.ComponentModel.Win32Exception or IOException)
            {
                throw Msg("无法确认实例容器已停止，请检查 Docker 状态").AsException(text => new InvalidOperationException(text, ex));
            }
            if (result.ExitCode != 0 || !string.IsNullOrWhiteSpace(result.StandardOutput))
                throw Msg("无法确认实例容器已停止，请检查 Docker 状态").AsException(text => new InvalidOperationException(text));
        }
    }

    private List<string> GetWorldCandidates(McServerInfo.ServerInfo server, bool forRestore = false)
    {
        string directory = ServerPropertiesPathUtils.ResolveServerDirectory(server);
        return BackupArchive.GetWorldCandidates(server, directory, IsBedrock(server, directory), forRestore, logger);
    }

    private static bool IsBedrock(McServerInfo.ServerInfo server, string directory) =>
        BackupArchive.HasBedrockExecutable(directory) || BackupArchive.HasBedrockExecutable(server.Base);

    private bool ContainsPrimaryWorld(McServerInfo.ServerInfo server, string incoming)
    {
        if (!IsBedrock(server, ServerPropertiesPathUtils.ResolveServerDirectory(server)))
            return File.Exists(Path.Combine(incoming, "level.dat"));

        var levelName = BackupArchive.TryReadLevelName(server, ServerPropertiesPathUtils.ResolveFullPath(server), logger);
        if (levelName == null)
            return Directory.EnumerateDirectories(incoming).Any(world => File.Exists(Path.Combine(world, "level.dat")));

        return Directory.EnumerateDirectories(incoming).Any(world =>
            Path.GetFileName(world) == levelName && File.Exists(Path.Combine(world, "level.dat")));
    }

    private static McServerInfo.ServerInfo GetCurrentServer(uint id) =>
        IConfigBase.ServerList.GetServer(id) ?? throw Msg("实例已不存在").AsException(text => new InvalidOperationException(text));

    private static void WriteJournal(string path, string archive, string workspace, List<WorldMove> moves)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew))
            {
                JsonSerializer.Serialize(stream, new { Archive = archive, Workspace = workspace, Worlds = moves });
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private bool CleanWorkspace(string root, string path)
    {
        try
        {
            BackupArchive.EnsureNoLinks(root, path);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "清理恢复目录失败: {Path}", path);
            return false;
        }
    }

    private sealed record WorldMove(string Live, string Incoming, string Previous, bool HadOriginal);
}
