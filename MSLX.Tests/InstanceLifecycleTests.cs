using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MSLX.Daemon.Controllers;
using MSLX.Daemon.Hubs;
using MSLX.Daemon.Services.EventService;
using MSLX.Daemon.Services.InstanceServices;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.Models;
using MSLX.Tests.Fakes;
using Newtonsoft.Json.Linq;
using System.Diagnostics;

namespace MSLX.Tests;

[Collection("GlobalConfig")]
public class InstanceLifecycleTests : IDisposable
{
    private readonly string _tempDirectory = Directory.CreateTempSubdirectory("mslx-lifecycle-").FullName;

    public void Dispose() => Directory.Delete(_tempDirectory, recursive: true);

    [Theory]
    [InlineData(null, true, 10)]
    [InlineData(8, true, 8)]
    [InlineData(60, true, 60)]
    [InlineData(120, true, 60)]
    [InlineData(120, false, 120)]
    public void GracefulStopTimeout_UsesInstanceSettings(int? configuredSeconds, bool stoppingDaemon, int expectedSeconds)
    {
        Assert.Equal(expectedSeconds,
            InstanceLifecycleService.GetGracefulStopTimeoutSeconds(configuredSeconds, stoppingDaemon));
    }

    [Theory(Timeout = 20_000)]
    [InlineData("panel")]
    [InlineData("shutdown")]
    [InlineData("update")]
    public async Task Stop_WaitsForCustomCommandToFinish(string stopMethod)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "This test uses /bin/sh.");

        using var serverList = new ServerListConfig(Path.Combine(_tempDirectory, "ServerList.json"));
        const uint instanceId = 990019;
        const uint peerId = 990020;
        bool stopAll = stopMethod != "panel";
        CreateServer(serverList, instanceId, "stop-test");
        if (stopAll)
            CreateServer(serverList, peerId, "stop-peer");

        using var host = new HostBuilder().ConfigureServices(services => services.AddSignalR()).Build();
        var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
        var events = new MSLXEventBus(NullLogger<MSLXEventBus>.Instance);
        var state = new InstanceStateStore();
        var hub = host.Services.GetRequiredService<IHubContext<InstanceConsoleHub>>();
        var console = new InstanceConsoleService(hub, events);
        var input = new InstanceInputService(NullLogger<InstanceInputService>.Instance, events, state, console);
        var lifecycle = new InstanceLifecycleService(NullLogger<InstanceLifecycleService>.Instance,
            hub, lifetime, null!, events, state, console, host.Services, null!, input);

        using var process = stopAll ? StartProcess("first", "second") : StartProcess();
        using var peer = stopAll ? StartProcess("second", "first") : null;
        var context = new ServerContext { Process = process };
        var peerContext = new ServerContext { Process = peer };
        state.Set(instanceId, context);
        if (peer != null)
            state.Set(peerId, peerContext);

        var originalServerList = IConfigBase.ServerList;
        IConfigBase.ServerList = serverList;
        var cancellationToken = TestContext.Current.CancellationToken;
        try
        {
            if (stopMethod == "shutdown")
            {
                lifetime.StopApplication();
                Assert.True(process.HasExited);
            }
            else if (stopMethod == "update")
            {
                var updateHub = new FakeHubContext<DaemonUpdateHub>();
                var controller = new AppInfoController(updateHub, lifetime, lifecycle);
                await controller.StopInstancesForUpdateAsync(100);

                Assert.True(process.HasExited);
                Assert.Equal(MSLX.Daemon.Localization.DaemonMessages.Catalog.Languages.Count, updateHub.HubClients.GroupProxy.Sent.Count);
                foreach (var message in updateHub.HubClients.GroupProxy.Sent)
                {
                    Assert.Equal("UpdateProgress", message.Method);
                    var payload = JObject.FromObject(Assert.Single(message.Args)!);
                    Assert.Equal("preparing", (string?)payload["stage"]);
                    var status = (string?)payload["status"];
                    Assert.Contains($"stop-test (#{instanceId})", status);
                    Assert.Contains($"stop-peer (#{peerId})", status);
                }
            }
            else
            {
                Assert.True(lifecycle.StopServer(instanceId));
                await process.WaitForExitAsync(cancellationToken);
                while (!context.IsProcessExited)
                    await Task.Delay(10, cancellationToken);
            }

            Assert.Equal(0, process.ExitCode);
            Assert.False(context.StopWasForced);
            if (peer != null)
            {
                Assert.True(peer.HasExited);
                Assert.Equal(0, peer.ExitCode);
                Assert.False(peerContext.StopWasForced);
            }
        }
        finally
        {
            IConfigBase.ServerList = originalServerList;
            await KillIfRunningAsync(process);
            if (peer != null)
                await KillIfRunningAsync(peer);
        }
    }

    private void CreateServer(ServerListConfig serverList, uint id, string name) =>
        serverList.CreateServer(new McServerInfo.ServerInfo
        {
            ID = (int)id,
            Name = name,
            Base = _tempDirectory,
            Java = "none",
            Core = "",
            StopCommand = "shutdown-now",
            ForceExitDelay = 10
        });

    private Process StartProcess(params string[] markers)
    {
        var startInfo = new ProcessStartInfo("/bin/sh")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            WorkingDirectory = _tempDirectory
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("""
            IFS= read -r command && [ "$command" = shutdown-now ] || exit 1
            if [ "$#" -eq 2 ]; then
                touch "$1"
                while [ ! -f "$2" ]; do sleep 0.05; done
            fi
            sleep 6
            """);
        startInfo.ArgumentList.Add("mslx-stop-test");
        foreach (string marker in markers)
            startInfo.ArgumentList.Add(marker);
        return Process.Start(startInfo)!;
    }

    private static async Task KillIfRunningAsync(Process process)
    {
        if (process.HasExited)
            return;
        process.Kill(entireProcessTree: true);
        await process.WaitForExitAsync(CancellationToken.None);
    }
}
