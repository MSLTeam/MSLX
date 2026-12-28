using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using MSLX.Daemon.Services;
using MSLX.Daemon.Services.DeployServerService;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.IServices;
using MSLX.SDK.Models;
using MSLX.SDK.Models.Instance;
using Newtonsoft.Json;

namespace MSLX.Daemon.Controllers.InstanceControllers;

[Route("api/instance")]
[ApiController]
public class InstanceExportController : ControllerBase
{
    private readonly IJavaScannerService _javaScannerService;
    private readonly BackgroundTaskManager _taskManager;

    public InstanceExportController(IMemoryCache memoryCache, IJavaScannerService javaScannerService, BackgroundTaskManager taskManager)
    {
        _javaScannerService = javaScannerService;
        _taskManager = taskManager;
    }

    [HttpPost("{id}/export")]
    public IActionResult ExportInstance(uint id, [FromBody] ExportInstanceRequest request)
    {
        var server = IConfigBase.ServerList.GetServer(id);
        if (server == null)
            return NotFound(ApiResponseService.NotFound(T("实例不存在")));

        if (!IConfigBase.UserList.HasResourcePermission(User?.FindFirst("UserId")?.Value ?? "", "server", (int)id))
            return NotFound(ApiResponseService.NotFound());

        var mslxPacksDir = Path.Combine(server.Base, "mslx-packs");
        if (!Directory.Exists(mslxPacksDir)) Directory.CreateDirectory(mslxPacksDir);

        var timestamp = DateTime.Now.ToString("yyyy-MMdd-HHmm");
        var safeName = string.Join("_", server.Name.Split(Path.GetInvalidFileNameChars()));
        var exportPath = Path.Combine(mslxPacksDir, $"mslx-pack-{safeName}-{timestamp}-{Guid.NewGuid():N}.zip");
        
        var userId = User?.FindFirst("UserId")?.Value ?? "";
        var (taskItem, cancellationToken) = _taskManager.CreateTask(userId, id, MSLX.SDK.Models.Files.TaskType.Export, Msg("打包服务端 {0}", server.Name), Path.GetFileName(exportPath));
        var taskId = taskItem.Id;

        _ = Task.Run(async () =>
        {
            var temporaryPath = exportPath + ".tmp";
            try
            {
                await WritePackAsync(server, request, temporaryPath,
                    (progress, message) => _taskManager.UpdateProgress(taskId, progress, message), cancellationToken);
                _taskManager.CommitIfNotCanceled(taskId, () => System.IO.File.Move(temporaryPath, exportPath));
                _taskManager.SetSuccess(taskId, Msg("打包完成！"));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested ||
                                                     taskItem.State == MSLX.SDK.Models.Files.TaskState.Canceled)
            {
                // 取消接口已更新任务状态。
            }
            catch (Exception ex)
            {
                _taskManager.SetFailed(taskId, TaskText.FromException(ex));
            }
            finally
            {
                if (System.IO.File.Exists(temporaryPath))
                    System.IO.File.Delete(temporaryPath);
            }
        });

        return Ok(ApiResponseService.Success(new { taskId = taskId }));
    }

    internal async Task WritePackAsync(McServerInfo.ServerInfo server, ExportInstanceRequest request,
        string exportPath, Action<int, TaskText> report, CancellationToken cancellationToken)
    {
        var serverDirRel = ServerPropertiesPathUtils.ResolveServerDirectoryRelative(server);
        var excludes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var exclude in request.Excludes ?? [])
        {
            switch (exclude)
            {
                case "mods":
                    excludes.Add(ServerPropertiesPathUtils.NormalizeRelativePath(server.ModsPath, "mods", Msg("模组目录路径无效")));
                    break;
                case "plugins":
                    excludes.Add(ServerPropertiesPathUtils.NormalizeRelativePath(server.PluginsPath, "plugins", Msg("插件目录路径无效")));
                    break;
                case "world":
                    excludes.Add(ServerPropertiesPathUtils.NormalizeRelativePath(server.WorldPath, "world", Msg("地图目录路径无效")));
                    break;
                case "logs":
                case "config":
                case "crash-reports":
                case "versions":
                    excludes.Add(exclude);
                    if (!string.IsNullOrEmpty(serverDirRel))
                    {
                        excludes.Add($"{serverDirRel}/{exclude}");
                    }
                    break;
                default:
                    excludes.Add(exclude);
                    break;
            }
        }

        var javaVersion = await ResolveJavaVersionAsync(server);
        cancellationToken.ThrowIfCancellationRequested();

        using var archive = ZipFile.Open(exportPath, ZipArchiveMode.Create, Encoding.GetEncoding("GBK"));
        var files = Directory.GetFiles(server.Base, "*", SearchOption.AllDirectories);
        int processed = 0;
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            processed++;

            var relativePath = Path.GetRelativePath(server.Base, file).Replace(Path.DirectorySeparatorChar, '/');
            if (relativePath.StartsWith("mslx-packs/", StringComparison.OrdinalIgnoreCase) ||
                relativePath.Equals(ServerPackArchive.MetadataFileName, StringComparison.OrdinalIgnoreCase) ||
                excludes.Any(exclude => relativePath.Equals(exclude, StringComparison.OrdinalIgnoreCase) ||
                                        relativePath.StartsWith(exclude + "/", StringComparison.OrdinalIgnoreCase)))
                continue;

            archive.CreateEntryFromFile(file, relativePath);
            report((int)(processed * 99L / files.Length), Msg("正在打包 {0}", Path.GetFileName(file)));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var customMetadata = new
        {
            version = 1,
            config = new
            {
                java = javaVersion,
                core = server.Core,
                args = server.Args,
                minM = server.MinM,
                maxM = server.MaxM
            }
        };
        var metaEntry = archive.CreateEntry(ServerPackArchive.MetadataFileName);
        using var writer = new StreamWriter(metaEntry.Open(), Encoding.UTF8);
        writer.Write(JsonConvert.SerializeObject(customMetadata, Formatting.Indented));
    }

    private async Task<string?> ResolveJavaVersionAsync(McServerInfo.ServerInfo server)
    {
        const string managedJavaPrefix = "MSLX://Java/";
        var java = server.Java;
        if (string.IsNullOrWhiteSpace(java) || java == "none") return null;
        if (java.StartsWith(managedJavaPrefix, StringComparison.OrdinalIgnoreCase))
            return ReadJavaMajor(java[managedJavaPrefix.Length..]);

        if (java is "docker-java" or "docker-custom")
        {
            var image = DockerImageResolver.Resolve(server.DockerImage);
            var preset = DockerImageResolver.GetPresetImages().FirstOrDefault(
                preset => preset.Image.Equals(image, StringComparison.OrdinalIgnoreCase));
            return preset == null ? null : preset.Pseudo[DockerImageResolver.PseudoPrefix.Length..];
        }

        try
        {
            var candidates = await _javaScannerService.ScanJavaAsync();
            var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var match = candidates.FirstOrDefault(candidate => candidate.Path.Equals(java, pathComparison));
            return ReadJavaMajor(match?.Version);
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadJavaMajor(string? version)
    {
        var match = Regex.Match(version ?? "", @"^(?:1\.)?([1-9][0-9]*)(?=$|[.+_\-])");
        return match.Success ? match.Groups[1].Value : null;
    }
}
