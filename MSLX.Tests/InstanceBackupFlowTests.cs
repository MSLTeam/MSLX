using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Hosting;
using MSLX.Daemon.Hubs;
using MSLX.Daemon.Services;
using MSLX.Daemon.Services.InstanceServices;
using MSLX.Daemon.Utils.BackgroundTasks;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.Models;
using MSLX.SDK.Models.Files;
using MSLX.Tests.Fakes;
using Newtonsoft.Json.Linq;
using System.IO.Compression;

namespace MSLX.Tests;

/// <summary>
/// 备份主流程测试：通过假命令通道断言 save-off → save-all → 压缩 → save-on 的指令顺序。
/// 注意：IConfigBase.ServerList 是静态全局配置，测试会向测试输出目录下的
/// DaemonData/Configs/ServerList.json 播种，每个用例结束后恢复原文件内容与静态字段。
/// </summary>
[Collection("GlobalConfig")]
public class InstanceBackupFlowTests : IDisposable
{
    private readonly string _tempRoot =
        Path.Combine(Path.GetTempPath(), $"mslx-backupflow-test-{Guid.NewGuid():N}");

    private readonly string _serverListFile =
        Path.Combine(IConfigBase.GetAppConfigPath(), "ServerList.json");

    private ServerListConfig? _oldServerList;
    private ServerListConfig? _seededConfig;
    private string? _originalServerListJson;

    private (InstanceBackupService svc, FakeCommandChannel mc, FakeMSLXEvents events, InstanceConsoleService console)
        CreateSut(BackgroundTaskManager? tasks = null)
    {
        var events = new FakeMSLXEvents();
        var mc = new FakeCommandChannel();
        var console = new InstanceConsoleService(new FakeHubContext<InstanceConsoleHub>(), events);
        var svc = new InstanceBackupService(
            NullLogger<InstanceBackupService>.Instance,
            events,
            new InstanceStateStore(),
            console,
            mc, mc,
            tasks ?? new BackgroundTaskManager(NullLogger<BackgroundTaskManager>.Instance, new CreationTaskTracker()));
        return (svc, mc, events, console);
    }

    private void SeedServer(McServerInfo.ServerInfo server) => SeedServers(server);

    private void SeedServers(params McServerInfo.ServerInfo[] servers)
    {
        _oldServerList = IConfigBase.ServerList;
        _originalServerListJson = File.Exists(_serverListFile) ? File.ReadAllText(_serverListFile) : null;

        _seededConfig = new ServerListConfig();
        _seededConfig.WriteServerList(new JArray(servers.Select(JObject.FromObject)));
        IConfigBase.ServerList = _seededConfig;
    }

    public void Dispose()
    {
        // 恢复失败必须"响"：静默失败意味着静态配置/配置文件被污染，会影响后续测试
        try { IConfigBase.ServerList = _oldServerList!; }
        catch (Exception ex) { Console.WriteLine($"[测试清理] 恢复 IConfigBase.ServerList 失败: {ex}"); }

        try { _seededConfig?.Dispose(); }
        catch (Exception ex) { Console.WriteLine($"[测试清理] 释放播种配置失败: {ex}"); }

        try
        {
            if (_originalServerListJson != null) File.WriteAllText(_serverListFile, _originalServerListJson);
            else if (File.Exists(_serverListFile)) File.Delete(_serverListFile);
        }
        catch (Exception ex) { Console.WriteLine($"[测试清理] 恢复 ServerList.json 失败: {ex}"); }

        try { Directory.Delete(_tempRoot, true); }
        catch (Exception ex) { Console.WriteLine($"[测试清理] 删除临时目录失败: {ex}"); }
    }

    private static McServerInfo.ServerInfo MakeServer(int id, string baseDir) => new()
    {
        ID = id,
        Name = $"test-{id}",
        Base = baseDir,
        Java = "java",
        Core = "server.jar",
        BackupDelay = 0,
        BackupPath = "MSLX://Backup/Instance"
    };

    [Fact]
    public async Task Backup_FailureAfterOpeningZipAtRetentionLimitKeepsOldBackup()
    {
        string baseDir = Path.Combine(_tempRoot, "srv");
        string world = Path.Combine(baseDir, "world");
        Directory.CreateDirectory(world);
        var server = MakeServer(990011, baseDir);
        server.BackupMaxCount = 1;
        string old = WriteBackup(server, "world/level.dat");
        byte[] oldContent = File.ReadAllBytes(old);

        string source = Path.Combine(world, "level.dat");
        File.WriteAllText(source, "new");
        File.SetLastWriteTime(source, new DateTime(1979, 1, 1));
        SeedServer(server);
        var (svc, mc, events, _) = CreateSut();
        mc.Running = false;

        await svc.BackupServer((uint)server.ID, new ServerContext());

        Assert.Single(events.FailedBackups);
        Assert.Equal(oldContent, File.ReadAllBytes(Assert.Single(Directory.GetFiles(BackupArchive.GetDirectory(server)))));

        File.SetLastWriteTime(source, DateTime.Now);
        await svc.BackupServer((uint)server.ID, new ServerContext());

        string published = Assert.Single(Directory.GetFiles(BackupArchive.GetDirectory(server)));
        Assert.Equal(published, Assert.Single(events.CompletedBackups).BackupFilePath);
        Assert.False(File.Exists(old));
    }

    [Fact]
    public async Task Backup_CanceledAtCompressionWithFullRetentionPreservesOldZip()
    {
        string baseDir = Path.Combine(_tempRoot, "srv");
        string world = Path.Combine(baseDir, "world");
        Directory.CreateDirectory(world);
        File.WriteAllText(Path.Combine(world, "level.dat"), "new");
        var server = MakeServer(990016, baseDir);
        server.BackupMaxCount = 1;
        string old = WriteBackup(server, "world/level.dat");
        SeedServer(server);
        var tasks = new BackgroundTaskManager(NullLogger<BackgroundTaskManager>.Instance, new CreationTaskTracker());
        var (svc, mc, events, _) = CreateSut(tasks);
        mc.Running = false;
        events.OnLog = item =>
        {
            if (!item.LogLine.Contains("正在压缩服务器存档")) return;
            var task = Assert.Single(tasks.GetUserTasks("backup-test"));
            Assert.True(tasks.CancelTask(task.Id, "backup-test", isAdmin: false));
        };

        await svc.BackupServer((uint)server.ID, new ServerContext(), "backup-test");

        Assert.Equal(old, Assert.Single(Directory.GetFiles(BackupArchive.GetDirectory(server))));
        Assert.Equal(TaskState.Canceled, Assert.Single(tasks.GetUserTasks("backup-test")).State);
        Assert.Empty(events.CompletedBackups);
    }

    [Theory]
    [InlineData("java", true)]
    [InlineData("mcdr", false)]
    [InlineData("bedrock", true)]
    public async Task Restore_ReplacesWorldsAndHonorsKeepCurrent(string layout, bool keepCurrent)
    {
        string baseDir = Path.Combine(_tempRoot, "srv");
        var server = MakeServer(990012, baseDir);
        var (parent, world) = layout switch
        {
            "mcdr" => (Path.Combine(baseDir, "server"), "custom"),
            "bedrock" => (baseDir, "worlds"),
            _ => (baseDir, "world")
        };
        string level = layout == "bedrock" ? "Bedrock level/level.dat" : "level.dat";
        if (layout == "mcdr")
        {
            Directory.CreateDirectory(parent);
            File.WriteAllText(Path.Combine(parent, "server.properties"), "level-name=custom");
            server.ServerPropertiesPath = "server/server.properties";
        }
        if (layout == "bedrock")
        {
            Directory.CreateDirectory(parent);
            File.WriteAllText(Path.Combine(parent, "bedrock_server"), "");
            File.WriteAllText(Path.Combine(parent, "server.properties"), "level-name=Bedrock level");
        }
        string live = Path.Combine(parent, world, level);
        Directory.CreateDirectory(Path.GetDirectoryName(live)!);
        File.WriteAllText(live, "old");
        string zip = WriteBackup(server, world + "/" + level);
        SeedServer(server);
        var (operations, tasks, _, _, _) = CreateOperations();

        var task = await RunOperation(operations, tasks, server, zip, "restore", keepCurrent: keepCurrent);

        Assert.Equal(TaskState.Success, task.State);
        Assert.Equal(TaskType.BackupRestore, task.Type);
        Assert.Equal("backup data", File.ReadAllText(live));
        var retained = Directory.GetDirectories(parent, "mslx-before-restore-*");
        if (keepCurrent)
        {
            string old = Path.Combine(Assert.Single(retained), "previous", world, level);
            Assert.Equal("old", File.ReadAllText(old));
            Assert.Contains(Path.GetRelativePath(baseDir, Path.Combine(retained[0], "previous")), task.Message);
        }
        else Assert.Empty(retained);
        Assert.False(File.Exists(InstanceStateStore.GetPendingRestorePath((uint)server.ID)));
    }

    [Fact]
    public async Task Restore_AutoStopAndPartialSwitchFailurePutAllOriginalWorldsBack()
    {
        string baseDir = Path.Combine(_tempRoot, "srv");
        var server = MakeServer(990013, baseDir);
        foreach (string name in new[] { "world", "world_nether" })
        {
            Directory.CreateDirectory(Path.Combine(baseDir, name));
            File.WriteAllText(Path.Combine(baseDir, name, "level.dat"), "old " + name);
        }
        string zip = WriteBackup(server, "world/level.dat", "world_nether/level.dat");
        SeedServer(server);
        var (operations, tasks, state, lifecycle, console) = CreateOperations();
        uint id = (uint)server.ID;
        state.Set(id, new ServerContext());
        console.OnCommand = command =>
        {
            if (command != "stop") return;
            Assert.False(lifecycle.StartServer(id).success);
            Assert.False(state.TryBeginWorldOperation(id, restoring: false));
            string workspace = Assert.Single(Directory.GetDirectories(baseDir, "mslx-before-restore-*"));
            Directory.Delete(Path.Combine(workspace, "incoming", "world_nether"), recursive: true);
            state.Remove(id);
        };

        var result = await RunOperation(operations, tasks, server, zip, "restore", stopMode: "auto");

        Assert.Equal(TaskState.Failed, result.State);
        Assert.Contains("原目录已恢复", result.Message);
        Assert.Equal(new[] { "stop" }, console.Commands);
        Assert.Equal("old world", File.ReadAllText(Path.Combine(baseDir, "world", "level.dat")));
        Assert.Equal("old world_nether", File.ReadAllText(Path.Combine(baseDir, "world_nether", "level.dat")));
        Assert.False(File.Exists(InstanceStateStore.GetPendingRestorePath(id)));
    }

    [Fact]
    public async Task Restore_ExtractsExternalBackupAndRefusesCorruptedCrc()
    {
        string baseDir = Path.Combine(_tempRoot, "srv");
        Directory.CreateDirectory(baseDir);
        var server = MakeServer(990014, baseDir);
        server.BackupPath = Path.Combine(_tempRoot, "external-backups");
        string zip = WriteBackup(server, "world/level.dat");
        SeedServer(server);
        var (operations, tasks, _, _, _) = CreateOperations();

        var extracted = await RunOperation(operations, tasks, server, zip, "extract");
        Assert.Equal(TaskState.Success, extracted.State);
        string published = Assert.Single(Directory.GetDirectories(Path.Combine(baseDir, "mslx-restores")));
        Assert.Equal("backup data", File.ReadAllText(Path.Combine(published, "world", "level.dat")));

        byte[] bytes = File.ReadAllBytes(zip);
        var centralDirectory = bytes.AsSpan().IndexOf(new byte[] { 0x50, 0x4b, 0x01, 0x02 });
        Assert.True(centralDirectory >= 0);
        bytes[centralDirectory + 16] ^= 1;
        File.WriteAllBytes(zip, bytes);

        var verification = await RunOperation(operations, tasks, server, zip, "verify");
        Assert.Equal(TaskType.BackupVerify, verification.Type);
        Assert.Equal(TaskState.Failed, verification.State);
        Assert.Contains("CRC32", verification.Message);
        var failedExtract = await RunOperation(operations, tasks, server, zip, "extract");
        Assert.Equal(TaskState.Failed, failedExtract.State);
        Assert.Single(Directory.GetDirectories(Path.Combine(baseDir, "mslx-restores")));
    }

    [Fact]
    public async Task Restore_ManualModeRequiresStopAndPendingJournalBlocksStart()
    {
        string baseDir = Path.Combine(_tempRoot, "srv");
        Directory.CreateDirectory(baseDir);
        var server = MakeServer(990015, baseDir);
        string zip = WriteBackup(server, "world/level.dat");
        SeedServer(server);
        var (operations, tasks, state, lifecycle, console) = CreateOperations();
        uint id = (uint)server.ID;
        state.Set(id, new ServerContext());

        var result = await RunOperation(operations, tasks, server, zip, "restore");
        Assert.Equal(TaskState.Failed, result.State);
        Assert.Empty(console.Commands);
        Assert.False(Directory.Exists(Path.Combine(baseDir, "world")));

        state.Remove(id);
        string journal = InstanceStateStore.GetPendingRestorePath(id);
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        File.WriteAllText(journal, "{}");
        try
        {
            var start = lifecycle.StartServer(id);
            Assert.False(start.success);
            Assert.Contains(journal, start.message);
            Assert.False(state.TryBeginWorldOperation(id, restoring: true));
        }
        finally
        {
            File.Delete(journal);
        }
    }

    [Fact]
    public async Task Restore_AutoStopTimeoutDoesNotTouchOriginalDirectories()
    {
        string baseDir = Path.Combine(_tempRoot, "srv");
        string world = Path.Combine(baseDir, "world");
        Directory.CreateDirectory(world);
        File.WriteAllText(Path.Combine(world, "level.dat"), "original");
        var server = MakeServer(990017, baseDir);
        server.ForceExitDelay = 0;
        string zip = WriteBackup(server, "world/level.dat");
        SeedServer(server);
        var (operations, tasks, state, _, console) = CreateOperations();
        uint id = (uint)server.ID;
        var context = new ServerContext();
        state.Set(id, context);

        var result = await RunOperation(operations, tasks, server, zip, "restore", stopMode: "auto");

        Assert.Equal(TaskState.Failed, result.State);
        Assert.Contains("停服超时", result.Message);
        Assert.Same(context, state.Get(id));
        Assert.False(context.IsStopping);
        Assert.Equal(new[] { "stop" }, console.Commands);
        Assert.Equal("original", File.ReadAllText(Path.Combine(world, "level.dat")));
        Assert.Empty(Directory.GetDirectories(baseDir, "mslx-before-restore-*"));
    }

    [Theory]
    [InlineData("../world/level.dat", "world/level.dat")]
    [InlineData("/world/level.dat", "world/region/file")]
    [InlineData("world/level.dat", "world/LEVEL.DAT")]
    public async Task BackupArchive_RejectsUnsafeOrConflictingPathsBeforeExtraction(string first, string second)
    {
        string baseDir = Path.Combine(_tempRoot, "srv");
        string path = WriteBackup(MakeServer(990018, baseDir), first, second);
        string extractTo = Path.Combine(baseDir, "output");

        await Assert.ThrowsAsync<InvalidDataException>(() => BackupArchive.ProcessAsync(path, extractTo,
            TestContext.Current.CancellationToken));

        Assert.False(Directory.Exists(extractTo));
    }

    private static string WriteBackup(McServerInfo.ServerInfo server, params string[] entries)
    {
        var directory = BackupArchive.GetDirectory(server);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "mslx-backup_20000101_000000.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (string name in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write("backup data");
        }
        return path;
    }

    private static (InstanceBackupOperations Operations, BackgroundTaskManager Tasks, InstanceStateStore State,
        InstanceLifecycleService Lifecycle, FakeCommandChannel Commands) CreateOperations()
    {
        var events = new FakeMSLXEvents();
        var commands = new FakeCommandChannel();
        var state = new InstanceStateStore();
        var hub = new FakeHubContext<InstanceConsoleHub>();
        var console = new InstanceConsoleService(hub, events);
        var tasks = new BackgroundTaskManager(NullLogger<BackgroundTaskManager>.Instance, new CreationTaskTracker());
        var lifecycle = new InstanceLifecycleService(NullLogger<InstanceLifecycleService>.Instance, hub,
            new TestLifetime(), null!, events, state, console, null!, null!, commands);
        return (new InstanceBackupOperations(state, tasks, console, commands, events,
            NullLogger<InstanceBackupOperations>.Instance), tasks, state, lifecycle, commands);
    }

    private static async Task<BackgroundTaskItem> RunOperation(InstanceBackupOperations operations,
        BackgroundTaskManager tasks, McServerInfo.ServerInfo server, string zip, string action,
        string stopMode = "manual", bool keepCurrent = true)
    {
        string? id = operations.Queue(server, zip, new BackupOperationRequest
        {
            Action = action,
            FileName = Path.GetFileName(zip),
            StopMode = stopMode,
            KeepCurrent = keepCurrent
        }, "test");
        Assert.NotNull(id);
        var task = Assert.Single(tasks.GetUserTasks("test"), task => task.Id == id);
        for (int attempt = 0; attempt < 500 && task.State is TaskState.Pending or TaskState.Running; attempt++)
            await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(task.State is TaskState.Success or TaskState.Failed, task.Message);
        return task;
    }

    private sealed class TestLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }

    [Fact]
    public async Task Backup_RunningJavaServer_ExecutesSaveSequenceAndProducesZip()
    {
        // 准备一个有 world 存档的实例目录
        string baseDir = Path.Combine(_tempRoot, "srv");
        Directory.CreateDirectory(Path.Combine(baseDir, "world"));
        File.WriteAllText(Path.Combine(baseDir, "world", "level.dat"), "data");

        SeedServer(MakeServer(990001, baseDir));
        var (svc, mc, events, console) = CreateSut();
        mc.Running = true;
        var context = new ServerContext();

        await svc.BackupServer(990001, context);

        // 指令顺序：save-off → save-all →（压缩）→ save-on
        var cmds = mc.Commands;
        int iOff = cmds.IndexOf("save-off");
        int iAll = cmds.IndexOf("save-all");
        int iOn = cmds.IndexOf("save-on");
        Assert.True(iOff >= 0 && iAll > iOff && iOn > iAll,
            $"指令顺序错误: {string.Join(", ", cmds)}");
        Assert.Equal("save-on", cmds[^1]); // finally 兜底恢复自动保存

        // 产物：zip 存在且包含存档文件
        var zips = Directory.GetFiles(Path.Combine(baseDir, "mslx-backups"), "mslx-backup_*.zip");
        Assert.Single(zips);
        using (var zip = ZipFile.OpenRead(zips[0]))
        {
            Assert.Contains(zip.Entries, e => e.FullName.EndsWith("level.dat"));
        }

        // 事件：完成一次，无失败
        Assert.Single(events.CompletedBackups);
        Assert.Empty(events.FailedBackups);

        // 控制台日志包含成功提示
        Assert.Contains(console.GetLogs(context), l => l.Contains("存档备份成功"));
    }

    [Fact]
    public async Task Backup_StoppedServer_SendsNoCommandsButStillProducesZip()
    {
        string baseDir = Path.Combine(_tempRoot, "srv");
        Directory.CreateDirectory(Path.Combine(baseDir, "world"));
        File.WriteAllText(Path.Combine(baseDir, "world", "level.dat"), "data");

        SeedServer(MakeServer(990002, baseDir));
        var (svc, mc, events, console) = CreateSut();
        mc.Running = false;

        await svc.BackupServer(990002, new ServerContext());

        // 服务器未运行：不发送任何游戏内指令
        Assert.Empty(mc.Commands);

        // 仍然完成压缩
        var zips = Directory.GetFiles(Path.Combine(baseDir, "mslx-backups"), "mslx-backup_*.zip");
        Assert.Single(zips);
        Assert.Single(events.CompletedBackups);
        Assert.Empty(events.FailedBackups);
    }

    [Fact]
    public async Task Backup_NoWorldFolders_PublishesFailedAndResumesSave()
    {
        // 没有任何 world/world_nether/world_the_end 目录
        string baseDir = Path.Combine(_tempRoot, "srv");
        Directory.CreateDirectory(baseDir);

        SeedServer(MakeServer(990003, baseDir));
        var (svc, mc, events, console) = CreateSut();
        mc.Running = true;

        await svc.BackupServer(990003, new ServerContext());

        // 失败事件发布，无完成事件；该失败来源不带异常对象（与 catch 路径区分）
        Assert.Single(events.FailedBackups);
        Assert.Null(events.FailedBackups[0].Exception);
        Assert.Contains("未找到任何世界存档文件夹", events.FailedBackups[0].ErrorMessage);
        Assert.Empty(events.CompletedBackups);

        // 未产出 zip
        string backupDir = Path.Combine(baseDir, "mslx-backups");
        Assert.False(Directory.Exists(backupDir) &&
                     Directory.GetFiles(backupDir, "mslx-backup_*.zip").Length > 0);

        // 运行中的服务器：save-off/save-all 已发送，失败后恢复 save-on，且 finally 兜底再发一次
        int iOff = mc.Commands.IndexOf("save-off");
        int iOn = mc.Commands.IndexOf("save-on");
        Assert.True(iOff >= 0 && iOn > iOff,
            $"失败后应恢复自动保存: {string.Join(", ", mc.Commands)}");
        Assert.Equal("save-on", mc.Commands[^1]);
    }

    [Fact]
    public async Task Backup_CancelledByPlugin_NoCommandsNoZipNoCompletion()
    {
        string baseDir = Path.Combine(_tempRoot, "srv");
        Directory.CreateDirectory(Path.Combine(baseDir, "world"));
        File.WriteAllText(Path.Combine(baseDir, "world", "level.dat"), "data");

        SeedServer(MakeServer(990004, baseDir));
        var (svc, mc, events, console) = CreateSut();
        mc.Running = true;
        events.CancelNextBackupStarting = true; // 模拟插件在 BackupStarting 事件中取消

        await svc.BackupServer(990004, new ServerContext());

        // 取消后：零压缩、无完成/失败事件；唯一的指令是 finally 兜底发送的 save-on
        //（恢复自动保存的兜底不区分取消/失败/成功，此处固化该行为）
        Assert.Equal(new[] { "save-on" }, mc.Commands);
        Assert.Single(events.StartedBackups);
        Assert.True(events.StartedBackups[0].Cancel);
        Assert.Empty(events.CompletedBackups);
        Assert.Empty(events.FailedBackups);
        Assert.False(Directory.Exists(Path.Combine(baseDir, "mslx-backups")));
    }

    [Fact]
    public async Task Backup_McdrServerWithWorldInSubdir_SucceedsAndKeepsNormalZipHierarchy()
    {
        string baseDir = Path.Combine(_tempRoot, "mcdr-srv");
        string serverDir = Path.Combine(baseDir, "server");
        Directory.CreateDirectory(Path.Combine(serverDir, "world", "region"));
        File.WriteAllText(Path.Combine(serverDir, "server.properties"), "level-name=world\n");
        File.WriteAllText(Path.Combine(serverDir, "world", "level.dat"), "data");
        File.WriteAllText(Path.Combine(serverDir, "world", "region", "r.0.0.mca"), "chunk");

        var server = MakeServer(990005, baseDir);
        server.Java = "none";
        server.Core = "none";
        server.Args = "python -m mcdreforged start";
        server.ServerPropertiesPath = "server/server.properties";
        server.WorldPath = "server/world";
        SeedServer(server);

        var (svc, mc, events, _) = CreateSut();
        mc.Running = true;

        await svc.BackupServer(990005, new ServerContext());

        Assert.Single(events.CompletedBackups);
        Assert.Empty(events.FailedBackups);
        var zips = Directory.GetFiles(Path.Combine(baseDir, "mslx-backups"), "mslx-backup_*.zip");
        Assert.Single(zips);
        using var zip = ZipFile.OpenRead(zips[0]);
        var entryNames = zip.Entries.Select(e => e.FullName.Replace('\\', '/')).ToList();
        Assert.Contains("world/level.dat", entryNames);
        Assert.Contains("world/region/r.0.0.mca", entryNames);
        Assert.DoesNotContain(entryNames, n => n.StartsWith("server/", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Backup_McdrServerWithCustomLevelName_UsesServerPropertiesLevelName()
    {
        string baseDir = Path.Combine(_tempRoot, "mcdr-custom-level");
        string serverDir = Path.Combine(baseDir, "server");
        Directory.CreateDirectory(Path.Combine(serverDir, "survival"));
        File.WriteAllText(Path.Combine(serverDir, "server.properties"), "level-name=survival\n");
        File.WriteAllText(Path.Combine(serverDir, "survival", "level.dat"), "custom");

        var server = MakeServer(990006, baseDir);
        server.Java = "none";
        server.ServerPropertiesPath = "server/server.properties";
        server.WorldPath = "server/world";
        SeedServer(server);

        var (svc, _, events, _) = CreateSut();
        await svc.BackupServer(990006, new ServerContext());

        Assert.Single(events.CompletedBackups);
        var zipPath = Assert.Single(Directory.GetFiles(Path.Combine(baseDir, "mslx-backups"), "mslx-backup_*.zip"));
        using var zip = ZipFile.OpenRead(zipPath);
        Assert.Contains(zip.Entries, e => e.FullName.Replace('\\', '/') == "survival/level.dat");
    }

    [Fact]
    public async Task Backup_McdrServerWithoutProperties_FallsBackToWorldPath()
    {
        string baseDir = Path.Combine(_tempRoot, "mcdr-no-props");
        string serverDir = Path.Combine(baseDir, "server");
        Directory.CreateDirectory(Path.Combine(serverDir, "world"));
        File.WriteAllText(Path.Combine(serverDir, "world", "level.dat"), "data");

        var server = MakeServer(990007, baseDir);
        server.Java = "none";
        server.ServerPropertiesPath = "server/server.properties";
        server.WorldPath = "server/world";
        SeedServer(server);

        var (svc, _, events, _) = CreateSut();
        await svc.BackupServer(990007, new ServerContext());

        Assert.Single(events.CompletedBackups);
        var zipPath = Assert.Single(Directory.GetFiles(Path.Combine(baseDir, "mslx-backups"), "mslx-backup_*.zip"));
        using var zip = ZipFile.OpenRead(zipPath);
        Assert.Contains(zip.Entries, e => e.FullName.Replace('\\', '/') == "world/level.dat");
    }

    [Fact]
    public async Task Backup_SharedCustomBackupDirectory_SkipsRotationOfOtherInstanceBackups()
    {
        string sharedBackupDir = Path.Combine(_tempRoot, "shared-backups");
        string baseDir1 = Path.Combine(_tempRoot, "srv1");
        string baseDir2 = Path.Combine(_tempRoot, "srv2");
        Directory.CreateDirectory(Path.Combine(baseDir1, "world"));
        File.WriteAllText(Path.Combine(baseDir1, "world", "level.dat"), "data");

        var server1 = MakeServer(990019, baseDir1);
        server1.BackupPath = sharedBackupDir;
        server1.BackupMaxCount = 1;
        var server2 = MakeServer(990020, baseDir2);
        server2.BackupPath = sharedBackupDir;
        string otherBackup = WriteBackup(server2, "world/level.dat");

        SeedServers(server1, server2);
        var (svc, mc, events, _) = CreateSut();
        mc.Running = false;

        await svc.BackupServer((uint)server1.ID, new ServerContext());

        Assert.Single(events.CompletedBackups);
        Assert.True(File.Exists(otherBackup));
        Assert.Equal(2, Directory.GetFiles(sharedBackupDir, "mslx-backup_*.zip").Length);
    }

    [Fact]
    public void CommitIfNotCanceled_MissingTask_ThrowsInvalidOperationExceptionInsteadOfCancellation()
    {
        var tasks = new BackgroundTaskManager(NullLogger<BackgroundTaskManager>.Instance, new CreationTaskTracker());
        bool executed = false;

        Assert.Throws<InvalidOperationException>(() => tasks.CommitIfNotCanceled("nonexistent", () => executed = true));
        Assert.False(executed);
    }

    [Fact]
    public void ForceKillServer_WithoutLiveProcess_CleansStateAndReturnsTrue()
    {
        var (_, _, state, lifecycle, _) = CreateOperations();
        uint id = 990021;
        state.Set(id, new ServerContext { IsInitializing = true });

        Assert.True(lifecycle.ForceKillServer(id));
        Assert.Null(state.Get(id));
    }

    [Fact]
    public void BackupArchive_IsWithin_RespectsPlatformCaseSensitivity()
    {
        string parent = Path.Combine(_tempRoot, "ServerBase");
        string mismatchedCaseChild = Path.Combine(_tempRoot, "serverbase", "mslx-backups", "a.zip");

        bool expected = OperatingSystem.IsWindows();
        Assert.Equal(expected, BackupArchive.IsWithin(parent, mismatchedCaseChild));
    }
}
