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
}
