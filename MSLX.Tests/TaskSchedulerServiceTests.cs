using Microsoft.Extensions.Logging.Abstractions;
using MSLX.Daemon.Services;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.IServices;
using MSLX.SDK.Models;
using MSLX.SDK.Models.Instance;
using MSLX.Tests.Fakes;

namespace MSLX.Tests;

[Collection("GlobalConfig")]
public class TaskSchedulerServiceTests : IDisposable
{
    private readonly string _serverListFile =
        Path.Combine(IConfigBase.GetAppConfigPath(), "ServerList.json");
    private readonly ServerListConfig? _oldServerList;
    private readonly string? _originalServerListJson;
    private readonly string _tempWorkDir;

    private readonly FakeLifecycleService _lifecycle = new();
    private readonly FakeConsoleService _console = new();
    private readonly FakeBackupService _backup = new();
    private readonly FakeMSLXEvents _events = new();
    private readonly TaskSchedulerService _scheduler;

    public TaskSchedulerServiceTests()
    {
        _oldServerList = IConfigBase.ServerList;
        _originalServerListJson = File.Exists(_serverListFile) ? File.ReadAllText(_serverListFile) : null;

        File.WriteAllText(_serverListFile, "[]");
        IConfigBase.ServerList = new ServerListConfig();

        _tempWorkDir = Path.Combine(Path.GetTempPath(), $"mslx-scheduler-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempWorkDir);

        _scheduler = new TaskSchedulerService(
            NullLogger<TaskSchedulerService>.Instance,
            _lifecycle,
            _console,
            _backup,
            _events)
        {
            RestartTickDelay = TimeSpan.Zero,
            RestartPostStopDelay = TimeSpan.Zero
        };
    }

    public void Dispose()
    {
        IConfigBase.ServerList?.Dispose();
        IConfigBase.ServerList = _oldServerList!;

        if (_originalServerListJson != null)
            File.WriteAllText(_serverListFile, _originalServerListJson);
        else if (File.Exists(_serverListFile))
            File.Delete(_serverListFile);

        try { Directory.Delete(_tempWorkDir, true); } catch { }
    }

    private static ScheduleTask CreateTask(string type, uint instanceId = 1, string payload = "", bool runWhenOffline = true)
        => new()
        {
            ID = Guid.NewGuid().ToString("N"),
            Name = $"test-{type}",
            Type = type,
            InstanceId = instanceId,
            Payload = payload,
            Cron = "* * * * *",
            RunWhenOffline = runWhenOffline
        };

    [Fact]
    public async Task ExecuteTaskLogic_StartFails_PublishesFailureWithMessage()
    {
        _lifecycle.StartResult = (false, "该服务器已经在运行中或正在启动中");

        await _scheduler.ExecuteTaskLogic(CreateTask("start"));

        var ev = Assert.Single(_events.ExecutedTasks);
        Assert.False(ev.Success);
        Assert.Equal("该服务器已经在运行中或正在启动中", ev.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteTaskLogic_StartSucceeds_PublishesSuccess()
    {
        _lifecycle.StartResult = (true, "正在启动服务器...");

        await _scheduler.ExecuteTaskLogic(CreateTask("start"));

        var ev = Assert.Single(_events.ExecutedTasks);
        Assert.True(ev.Success);
        Assert.Null(ev.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteTaskLogic_StopFails_PublishesFailure()
    {
        _lifecycle.StopResult = false;

        await _scheduler.ExecuteTaskLogic(CreateTask("stop"));

        var ev = Assert.Single(_events.ExecutedTasks);
        Assert.False(ev.Success);
        Assert.False(string.IsNullOrWhiteSpace(ev.ErrorMessage));
    }

    [Fact]
    public async Task ExecuteTaskLogic_CommandFails_PublishesFailure()
    {
        _console.SendCommandResult = false;

        await _scheduler.ExecuteTaskLogic(CreateTask("command", payload: "say hi"));

        var ev = Assert.Single(_events.ExecutedTasks);
        Assert.False(ev.Success);
        Assert.False(string.IsNullOrWhiteSpace(ev.ErrorMessage));
    }

    [Fact]
    public async Task ExecuteTaskLogic_BackupFails_PublishesFailure()
    {
        _backup.StartBackupResult = false;

        await _scheduler.ExecuteTaskLogic(CreateTask("backup"));

        var ev = Assert.Single(_events.ExecutedTasks);
        Assert.False(ev.Success);
        Assert.False(string.IsNullOrWhiteSpace(ev.ErrorMessage));
    }

    [Fact]
    public async Task ExecuteTaskLogic_UnknownType_PublishesFailure()
    {
        await _scheduler.ExecuteTaskLogic(CreateTask("invalid-type"));

        var ev = Assert.Single(_events.ExecutedTasks);
        Assert.False(ev.Success);
        Assert.Contains("invalid-type", ev.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteTaskLogic_ShellSkippedWhenOffline_PublishesFailure()
    {
        _lifecycle.IsRunningHandler = _ => false;

        await _scheduler.ExecuteTaskLogic(CreateTask("shell", payload: "echo ok", runWhenOffline: false));

        var ev = Assert.Single(_events.ExecutedTasks);
        Assert.False(ev.Success);
        Assert.False(string.IsNullOrWhiteSpace(ev.ErrorMessage));
    }

    [Fact]
    public async Task ExecuteTaskLogic_ShellMissingServerConfig_PublishesFailure()
    {
        await _scheduler.ExecuteTaskLogic(CreateTask("shell", instanceId: 999, payload: "echo ok"));

        var ev = Assert.Single(_events.ExecutedTasks);
        Assert.False(ev.Success);
        Assert.Contains("999", ev.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteTaskLogic_ShellZeroExitCode_PublishesSuccess()
    {
        IConfigBase.ServerList.CreateServer(new McServerInfo.ServerInfo
        {
            ID = 1,
            Name = "ShellTest",
            Core = "Paper",
            Base = _tempWorkDir,
            Java = "java"
        });

        await _scheduler.ExecuteTaskLogic(CreateTask("shell", instanceId: 1, payload: "echo ok"));

        var ev = Assert.Single(_events.ExecutedTasks);
        Assert.True(ev.Success);
        Assert.Null(ev.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteTaskLogic_ShellNonZeroExitCode_PublishesFailure()
    {
        IConfigBase.ServerList.CreateServer(new McServerInfo.ServerInfo
        {
            ID = 1,
            Name = "ShellFailTest",
            Core = "Paper",
            Base = _tempWorkDir,
            Java = "java"
        });

        await _scheduler.ExecuteTaskLogic(CreateTask("shell", instanceId: 1, payload: "echo boom 1>&2 && exit 2"));

        var ev = Assert.Single(_events.ExecutedTasks);
        Assert.False(ev.Success);
        Assert.Contains("2", ev.ErrorMessage);
        Assert.Contains("boom", ev.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteTaskLogic_RestartServerStopsDuringCountdown_PublishesFailure()
    {
        int checks = 0;
        _lifecycle.IsRunningHandler = _ =>
        {
            checks++;
            // 第1次（初始在线检查）返回 true，第2次（倒计时首轮）返回 false 模拟途中停服
            return checks == 1;
        };

        await _scheduler.ExecuteTaskLogic(CreateTask("restart"));

        var ev = Assert.Single(_events.ExecutedTasks);
        Assert.False(ev.Success);
        Assert.Contains("取消", ev.ErrorMessage);
        Assert.Equal(0, _lifecycle.StopCalls);
    }

    [Fact]
    public async Task ExecuteTaskLogic_RestartStopFails_PublishesFailure()
    {
        _lifecycle.IsRunningHandler = _ => true;
        _lifecycle.StopResult = false;

        await _scheduler.ExecuteTaskLogic(CreateTask("restart"));

        var ev = Assert.Single(_events.ExecutedTasks);
        Assert.False(ev.Success);
        Assert.Equal(1, _lifecycle.StopCalls);
        Assert.Equal(0, _lifecycle.StartCalls);
    }

    [Fact]
    public async Task ExecuteTaskLogic_RestartOfflineStartFails_PublishesFailure()
    {
        _lifecycle.IsRunningHandler = _ => false;
        _lifecycle.StartResult = (false, "找不到指定的服务器配置");

        await _scheduler.ExecuteTaskLogic(CreateTask("restart"));

        var ev = Assert.Single(_events.ExecutedTasks);
        Assert.False(ev.Success);
        Assert.Equal("找不到指定的服务器配置", ev.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteTaskLogic_RestartSucceeds_PublishesSuccess()
    {
        bool running = true;
        _lifecycle.IsRunningHandler = _ => running;
        _lifecycle.OnStopServer = _ =>
        {
            running = false;
            return true;
        };
        _lifecycle.OnStartServer = _ =>
        {
            running = true;
            return (true, "正在启动服务器...");
        };

        await _scheduler.ExecuteTaskLogic(CreateTask("restart"));

        var ev = Assert.Single(_events.ExecutedTasks);
        Assert.True(ev.Success);
        Assert.Null(ev.ErrorMessage);
        Assert.Equal(1, _lifecycle.StopCalls);
        Assert.Equal(1, _lifecycle.StartCalls);
    }

    private sealed class FakeLifecycleService : IInstanceLifecycleService
    {
        public Func<uint, bool> IsRunningHandler { get; set; } = _ => false;
        public (bool success, string message) StartResult { get; set; } = (true, "ok");
        public bool StopResult { get; set; } = true;
        public Func<uint, (bool success, string message)>? OnStartServer { get; set; }
        public Func<uint, bool>? OnStopServer { get; set; }
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }

        public bool IsServerRunning(uint instanceId) => IsRunningHandler(instanceId);
        public (int status, string description) GetServerStatus(uint instanceId) => (0, "stopped");
        public bool HasRunningServers() => false;
        public List<string> GetOnlinePlayers(uint instanceId) => new();
        public (bool success, string message) StartServer(uint instanceId, bool isAutoRestart = false, bool skipEulaCheck = false)
        {
            StartCalls++;
            return OnStartServer != null ? OnStartServer(instanceId) : StartResult;
        }
        public Task<bool> AgreeEULA(uint instanceId, bool agree) => Task.FromResult(false);
        public bool StopServer(uint instanceId)
        {
            StopCalls++;
            return OnStopServer != null ? OnStopServer(instanceId) : StopResult;
        }
        public bool ForceKillServer(uint instanceId) => false;
        public Task<(bool success, string message)> RestartServer(uint instanceId) => Task.FromResult((false, "unused"));
        public void StopAllServers() { }
        public TimeSpan GetServerUptime(uint instanceId) => TimeSpan.Zero;
    }

    private sealed class FakeConsoleService : IInstanceConsoleService
    {
        public bool SendCommandResult { get; set; } = true;
        public bool SendCommand(uint instanceId, string command, bool repeatCommandToLog = false) => SendCommandResult;
        public bool SendPtyInput(uint instanceId, string data) => false;
        public bool SendPtyInput(uint instanceId, byte[] data) => false;
        public bool ResizePty(uint instanceId, int cols, int rows) => false;
        public bool IsServerPtyMode(uint instanceId) => false;
        public List<string> GetLogs(uint instanceId) => new();
        public List<string> GetPtyHistory(uint instanceId) => new();
    }

    private sealed class FakeBackupService : IInstanceBackupService
    {
        public bool StartBackupResult { get; set; } = true;
        public bool StartBackupServer(uint instanceId, string userId = "") => StartBackupResult;
    }
}
