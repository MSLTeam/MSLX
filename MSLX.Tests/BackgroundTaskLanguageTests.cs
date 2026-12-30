using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using MSLX.Daemon.Controllers.FilesControllers;
using MSLX.Daemon.Hubs;
using MSLX.Daemon.Services;
using MSLX.Daemon.Utils.BackgroundTasks;
using MSLX.SDK.IServices;
using MSLX.SDK.Localization;
using MSLX.SDK.Models.Files;
using MSLX.Tests.Fakes;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using static MSLX.Daemon.Localization.DaemonMessages;

namespace MSLX.Tests;

public class BackgroundTaskLanguageTests
{
    private const string UserId = "task-owner";
    private const string FileName = "已完成 {0}.zip";
    private readonly BackgroundTaskManager _tasks = new(NullLogger<BackgroundTaskManager>.Instance, new CreationTaskTracker());

    private JObject ReadTask()
    {
        var controller = new BackgroundTaskController(_tasks)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("UserId", UserId)], "test"))
                }
            }
        };
        var response = Assert.IsType<OkObjectResult>(controller.GetTasks(42));
        var serializer = JsonSerializer.Create(new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver()
        });
        var body = JObject.FromObject(response.Value!, serializer);
        return Assert.IsType<JObject>(Assert.Single(body["data"]!));
    }

    [Fact]
    public async Task ConcurrentReaders_SeeTheirOwnLanguageForTheSameTask()
    {
        using var creator = MessageCatalog.UseLanguage("zh-CN");
        var (task, _) = _tasks.CreateTask(UserId, 42, TaskType.Download, Msg("下载: {0}", FileName), Msg("服务端核心"));
        using (MessageCatalog.UseLanguage("en-US"))
            Assert.Equal("Task queued. Preparing…", (string?)ReadTask()["message"]);

        _tasks.UpdateProgress(task.Id, 42, Msg("下载 {0} 中... {1}% ({2}/s)", Msg("服务端核心"), 42, "1 MB"));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<JObject> ReadAsync(string language)
        {
            using var reader = MessageCatalog.UseLanguage(language);
            await release.Task;
            return ReadTask();
        }

        var english = ReadAsync("en-US");
        var chinese = ReadAsync("zh-CN");
        release.SetResult();
        var responses = await Task.WhenAll(english, chinese);
        var en = responses[0];
        var zh = responses[1];
        Assert.Equal(task.Id, (string?)en["id"]);
        Assert.Equal(task.Id, (string?)zh["id"]);
        Assert.Equal($"Download: {FileName}", (string?)en["title"]);
        Assert.Equal($"下载: {FileName}", (string?)zh["title"]);
        Assert.Equal("Server core", (string?)en["targetName"]);
        Assert.Equal("服务端核心", (string?)zh["targetName"]);
        Assert.Equal("Downloading Server core… 42% (1 MB/s)", (string?)en["message"]);
        Assert.Equal("下载 服务端核心 中... 42% (1 MB/s)", (string?)zh["message"]);
        Assert.Equal(42, (int)en["progress"]!);
        Assert.DoesNotContain(en.Properties(), p => p.Name is "titleText" or "targetNameText" or "messageText");
    }

    [Theory]
    [InlineData(TaskState.Success, "下载完成", "Download complete.")]
    [InlineData(TaskState.Failed, "下载失败: " + FileName, "Download failed: " + FileName)]
    [InlineData(TaskState.Canceled, "任务已取消", "Task canceled.")]
    public void TerminalMessages_FollowTheReader(TaskState state, string chinese, string english)
    {
        using var creator = MessageCatalog.UseLanguage("en-US");
        var (task, token) = _tasks.CreateTask(UserId, 42, TaskType.Download, Msg("下载: {0}", FileName), FileName);
        switch (state)
        {
            case TaskState.Success:
                _tasks.SetSuccess(task.Id, Msg("下载完成"));
                break;
            case TaskState.Failed:
                _tasks.SetFailed(task.Id, Msg("下载失败: {0}", FileName));
                break;
            case TaskState.Canceled:
                Assert.True(_tasks.CancelTask(task.Id, UserId, false));
                Assert.True(token.IsCancellationRequested);
                break;
        }

        Assert.Equal(state, task.State);
        Assert.Equal(english, (string?)ReadTask()["message"]);
        using (MessageCatalog.UseLanguage("zh-CN"))
            Assert.Equal(chinese, (string?)ReadTask()["message"]);
        Assert.Equal(FileName, (string?)ReadTask()["targetName"]);
    }

    [Fact]
    public void UnavailableTranslations_FallBackToTheFormattedSource()
    {
        using var creator = MessageCatalog.UseLanguage("en-US");
        var (task, _) = _tasks.CreateTask(UserId, 42, TaskType.Download, Msg("下载: {0}", FileName), FileName);
        _tasks.UpdateProgress(task.Id, 1, Msg("缺失词条：{0}", FileName));
        Assert.Equal($"缺失词条：{FileName}", (string?)ReadTask()["message"]);
        using (MessageCatalog.UseLanguage(Catalog.NormalizeLanguage("und")))
            Assert.Equal($"下载: {FileName}", (string?)ReadTask()["title"]);
        _tasks.SetSuccess(task.Id);
        Assert.Equal("Completed", (string?)ReadTask()["message"]);
        using (MessageCatalog.UseLanguage("zh-CN"))
            Assert.Equal("已完成", (string?)ReadTask()["message"]);
    }

    [Fact]
    public async Task MissingArchive_UsesTheReadersLanguageWithoutChangingTheExceptionType()
    {
        using var creator = MessageCatalog.UseLanguage("en-US");
        var archive = new ArchiveService(NullLogger<ArchiveService>.Instance);
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.zip");
        var error = await Assert.ThrowsAsync<FileNotFoundException>(() =>
            archive.DecompressAsync(path, Path.GetTempPath(), "utf-8", TestContext.Current.CancellationToken));
        Assert.Equal(path, error.FileName);
        var (task, _) = _tasks.CreateTask(UserId, 42, TaskType.Decompress, Msg("解压: {0}", FileName), FileName);
        _tasks.SetFailed(task.Id, Msg("解压失败: {0}", TaskText.FromException(error)));
        Assert.Equal("Extraction failed: Archive not found.", task.Message);
        using var reader = MessageCatalog.UseLanguage("zh-CN");
        Assert.Equal("解压失败: 压缩文件不存在", task.Message);
        Assert.Equal(FileName, TaskText.FromException(new IOException(FileName)).ToString());
    }

    [Fact]
    public async Task LiveProgress_UsesSubscriberLanguageAndRestoresSenderLanguage()
    {
        using var sender = MessageCatalog.UseLanguage("en-US");
        var messages = new Dictionary<string, string>();
        await TaskProgress.SendAsync(new FakeHubClients(), "42", Msg("创建实例 {0}", FileName), (_, text) =>
        {
            messages.Add(TaskProgress.Group("42"), text);
            return Task.CompletedTask;
        });
        Assert.Equal("en-US", MessageCatalog.CurrentLanguage);
        Assert.Equal($"Create instance {FileName}", messages[TaskProgress.Group("42")]);
        using (MessageCatalog.UseLanguage("zh-TW"))
            Assert.Equal($"建立執行個體 {FileName}", messages[TaskProgress.Group("42")]);
        using var chinese = MessageCatalog.UseLanguage("zh-CN");
        Assert.Equal($"创建实例 {FileName}", messages[TaskProgress.Group("42")]);
    }

    [Fact]
    public async Task DaemonUpdateHub_JoinsLanguageGroupAndRendersJoinedTaskTextPerSubscriber()
    {
        var groups = new RecordingGroupManager();
        var context = new StubHubCallerContext("conn-1");
        using (MessageCatalog.UseLanguage("en-US"))
        {
            var hub = new DaemonUpdateHub { Groups = groups, Context = context };
            await hub.OnConnectedAsync();
        }
        Assert.Equal([("conn-1", $"en-US:{DaemonUpdateHub.UpdateGroupId}")], groups.Added);

        var rendered = new Dictionary<string, string>();
        var text = Msg("正在关闭 {0} 个实例（{1}）", 2, TaskText.Join(Msg("、"), ["#1", "#2"]));
        using (MessageCatalog.UseLanguage("en-US"))
        {
            await TaskProgress.SendAsync(new FakeHubClients(), DaemonUpdateHub.UpdateGroupId, text, (_, msg) =>
            {
                rendered[TaskProgress.Group(DaemonUpdateHub.UpdateGroupId)] = msg;
                return Task.CompletedTask;
            });
        }
        Assert.Equal("Stopping instances (2): #1, #2", rendered[$"en-US:{DaemonUpdateHub.UpdateGroupId}"]);
        Assert.Equal("正在关闭 2 个实例（#1、#2）", rendered[$"zh-CN:{DaemonUpdateHub.UpdateGroupId}"]);
        Assert.Equal("正在關閉 2 個執行個體（#1、#2）", rendered[$"zh-TW:{DaemonUpdateHub.UpdateGroupId}"]);
    }

    private sealed class RecordingGroupManager : Microsoft.AspNetCore.SignalR.IGroupManager
    {
        public List<(string ConnectionId, string GroupName)> Added { get; } = [];
        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            Added.Add((connectionId, groupName));
            return Task.CompletedTask;
        }
        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubHubCallerContext(string connectionId) : Microsoft.AspNetCore.SignalR.HubCallerContext
    {
        public override string ConnectionId => connectionId;
        public override string? UserIdentifier => null;
        public override ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override Microsoft.AspNetCore.Http.Features.IFeatureCollection Features { get; } = new Microsoft.AspNetCore.Http.Features.FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }
    }

    [Fact]
    public void PluginStrings_AreNeverTreatedAsKeysOrFormatStrings()
    {
        IBackgroundTaskManager plugin = _tasks;
        var (task, _) = plugin.CreateTask(UserId, 42, TaskType.Plugin, "服务端核心", FileName);
        plugin.UpdateProgress(task.Id, 33, "下载: {0}");
        using var reader = MessageCatalog.UseLanguage("en-US");
        var data = ReadTask();
        Assert.Equal("服务端核心", (string?)data["title"]);
        Assert.Equal(FileName, (string?)data["targetName"]);
        Assert.Equal("下载: {0}", (string?)data["message"]);
        plugin.SetFailed(task.Id, "任务已取消");
        Assert.Equal("任务已取消", (string?)ReadTask()["message"]);
    }

    [Fact]
    public void PluginTaskText_RendersPerViewerLanguageThroughInterface()
    {
        var pluginCatalog = MSLX.SDK.MSLX.I18n.FromDictionaries(new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["en-US"] = new Dictionary<string, string>
            {
                ["插件备份: {0}"] = "Plugin backup: {0}",
                ["正在处理 {0}%"] = "Processing {0}%",
                ["插件备份完成"] = "Plugin backup complete."
            },
            ["zh-TW"] = new Dictionary<string, string>
            {
                ["插件备份: {0}"] = "外掛備份：{0}",
                ["正在处理 {0}%"] = "正在處理 {0}%",
                ["插件备份完成"] = "外掛備份完成"
            }
        });

        IBackgroundTaskManager plugin = _tasks;
        var (task, _) = plugin.CreateTask(UserId, 42, TaskType.Plugin, pluginCatalog.Msg("插件备份: {0}", "world"), "world.zip");
        plugin.UpdateProgress(task.Id, 50, pluginCatalog.Msg("正在处理 {0}%", 50));

        using (MessageCatalog.UseLanguage("en-US"))
        {
            var data = ReadTask();
            Assert.Equal("Plugin backup: world", (string?)data["title"]);
            Assert.Equal("Processing 50%", (string?)data["message"]);
        }
        using (MessageCatalog.UseLanguage("zh-TW"))
        {
            var data = ReadTask();
            Assert.Equal("外掛備份：world", (string?)data["title"]);
            Assert.Equal("正在處理 50%", (string?)data["message"]);
        }
        plugin.SetSuccess(task.Id, pluginCatalog.Msg("插件备份完成"));
        using (MessageCatalog.UseLanguage("en-US"))
            Assert.Equal("Plugin backup complete.", (string?)ReadTask()["message"]);
        using (MessageCatalog.UseLanguage("zh-CN"))
            Assert.Equal("插件备份完成", (string?)ReadTask()["message"]);
    }
}
