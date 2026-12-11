using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using MSLX.Daemon.Controllers.InstanceControllers;
using MSLX.Daemon.Hubs;
using MSLX.Daemon.Services;
using MSLX.Daemon.Services.DeployServerService;
using MSLX.Daemon.Utils.BackgroundTasks;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.Models;
using MSLX.SDK.Models.Files;
using MSLX.SDK.Models.Instance;
using MSLX.SDK.Models.Tasks;
using MSLX.Tests.Fakes;
using Newtonsoft.Json.Linq;

namespace MSLX.Tests;

[Collection("GlobalConfig")]
public sealed class InstanceCreationConcurrencyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mslx-creation-").FullName;
    private readonly ServerListConfig _original = IConfigBase.ServerList;
    private readonly ServerListConfig _serverList;

    public InstanceCreationConcurrencyTests()
    {
        _serverList = new ServerListConfig(Path.Combine(_root, "ServerList.json"));
        IConfigBase.ServerList = _serverList;
        _serverList.CreateServer(new McServerInfo.ServerInfo
        {
            ID = 40, Name = "Existing", Base = Path.Combine(_root, "existing"), Core = "server.jar", Java = "java"
        });
    }

    [Fact]
    public async Task ConcurrentImportRequestsReserveDistinctIdsBeforeTheWorkerSavesAnyInstance()
    {
        const int count = 16;
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var queue = new BackgroundTaskQueue<CreateServerTask>(count);
        var tracker = new CreationTaskTracker();
        var tasks = new BackgroundTaskManager(NullLogger<BackgroundTaskManager>.Instance, tracker);
        var controller = new CreateInstanceController(queue, null!, tracker, tasks, new UploadSessionService(cache), null!)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("UserId", "admin")], "test"))
                }
            }
        };

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = Enumerable.Range(0, count).Select(async index =>
        {
            await start.Task;
            var result = Assert.IsType<OkObjectResult>(await controller.CreateServer(MakeImport(index)));
            return Assert.IsType<ApiResponse<JObject>>(result.Value).Data!["serverId"]!.Value<uint>();
        }).ToArray();
        start.SetResult();

        var ids = await Task.WhenAll(requests);
        Assert.Equal(Enumerable.Range(41, count).Select(id => (uint)id), ids.Order());
        Assert.Single(_serverList.GetServerList());

        var pending = tasks.GetUserTasks("admin").ToDictionary(task => task.InstanceId);
        for (int index = 0; index < count; index++)
        {
            var job = await queue.DequeueTaskAsync(TestContext.Current.CancellationToken);
            var id = uint.Parse(job.ServerId);
            var importIndex = int.Parse(job.Request.name["import-".Length..]);
            Assert.Equal(ids[importIndex], id);
            Assert.Equal(job.BackgroundTaskId, pending[id].Id);
        }
    }

    [Fact]
    public async Task OccupiedIdFailsOnlyTheNewTaskWithoutTouchingItsOrTheExistingInstanceDirectory()
    {
        const uint id = 40;
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var queue = new BackgroundTaskQueue<CreateServerTask>();
        var tracker = new CreationTaskTracker();
        var tasks = new BackgroundTaskManager(NullLogger<BackgroundTaskManager>.Instance, tracker);
        var hub = new FakeHubContext<CreationProgressHub>();
        using var worker = new ServerCreationService(NullLogger<ServerCreationService>.Instance, queue, hub,
            cache, null!, tracker, tasks, new UploadSessionService(cache));
        var request = MakeImport(0);
        request.path = Path.Combine(_root, "collision");
        var existing = _serverList.GetServer(id)!;
        Directory.CreateDirectory(existing.Base);
        var marker = Path.Combine(existing.Base, "world-marker.txt");
        File.WriteAllText(marker, "original");
        var (task, _) = tasks.CreateTask("admin", id, TaskType.CreateServer, request.name, request.core);
        await queue.QueueTaskAsync(new CreateServerTask
        {
            ServerId = id.ToString(), Request = request, UserId = "admin", BackgroundTaskId = task.Id
        });

        var cancellationToken = TestContext.Current.CancellationToken;
        await worker.StartAsync(cancellationToken);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            while (tasks.GetTask(task.Id)?.State != TaskState.Failed)
                await Task.Delay(10, deadline.Token);
        }
        finally
        {
            await worker.StopAsync(cancellationToken);
        }

        Assert.Contains("已存在", task.Message);
        Assert.Equal(existing.Name, _serverList.GetServer(id)?.Name);
        Assert.Equal("original", File.ReadAllText(marker));
        Assert.False(Directory.Exists(request.path));
        Assert.Empty(hub.HubClients.GroupProxy.Sent);
    }

    private static CreateServerRequest MakeImport(int index) => new()
    {
        name = $"import-{index}", packageLocalPath = $"/packs/{index}.zip",
        core = "server.jar", minM = 256, maxM = 1024
    };

    public void Dispose()
    {
        IConfigBase.ServerList = _original;
        _serverList.Dispose();
        Directory.Delete(_root, recursive: true);
    }
}
