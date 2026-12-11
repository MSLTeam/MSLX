using Microsoft.AspNetCore.Hosting.Server;
using MSLX.SDK.Models;
using Newtonsoft.Json.Linq;

namespace MSLX.Daemon.Utils.ConfigUtils
{
    public class ServerListConfig : IDisposable
    {
        private readonly string _serverListPath;
        private JArray _serverListCache;
        private int _lastGeneratedServerId;
        private readonly ReaderWriterLockSlim _configLock = new ReaderWriterLockSlim();
        private readonly ReaderWriterLockSlim _serverListLock = new ReaderWriterLockSlim();
        // private readonly ILogger _logger;

        public ServerListConfig() : this(Path.Combine(IConfigBase.GetAppConfigPath(), "ServerList.json"))
        {
        }

        internal ServerListConfig(string serverListPath)
        {
            // _logger = ApplicationLogging.CreateLogger<ServerListConfig>();
            _serverListPath = serverListPath;
            InitializeFile(_serverListPath, "[]");
            _serverListCache = IConfigBase.LoadJson<JArray>(_serverListPath);
        }

        private void InitializeFile(string path, string defaultContent)
        {
            var dir = Path.GetDirectoryName(path);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir!);

            if (!File.Exists(path))
            {
                File.WriteAllText(path, defaultContent);
            }
        }

        public JArray ReadServerList()
        {
            _serverListLock.EnterReadLock();
            try
            {
                return (JArray)_serverListCache.DeepClone();
            }
            finally
            {
                _serverListLock.ExitReadLock();
            }
        }

        public List<McServerInfo.ServerInfo> GetServerList()
        {
            _serverListLock.EnterReadLock();
            try
            {
                return [.. _serverListCache.Select(s => s.ToObject<McServerInfo.ServerInfo>()!)];
            }
            finally
            {
                _serverListLock.ExitReadLock();
            }
        }

        public void WriteServerList(JArray content)
        {
            _serverListLock.EnterWriteLock();
            try
            {
                _serverListCache = (JArray)content.DeepClone();
                IConfigBase.SaveJson(_serverListPath, _serverListCache);
            }
            finally
            {
                _serverListLock.ExitWriteLock();
            }
        }

        public bool CreateServer(McServerInfo.ServerInfo server)
        {
            _serverListLock.EnterWriteLock();
            try
            {
                if (_serverListCache.Any(s => s["ID"]?.Value<uint>() == server.ID))
                {
                    return false;
                }

                var serverObject = JObject.FromObject(server);
                _serverListCache.Add(serverObject);

                IConfigBase.SaveJson(_serverListPath, _serverListCache);
                return true;
            }
            finally
            {
                _serverListLock.ExitWriteLock();
            }
        }

        public bool DeleteServer(uint serverId, bool deleteFiles = false)
        {
            _serverListLock.EnterWriteLock();
            try
            {
                var target = _serverListCache
                    .FirstOrDefault(s => s["ID"]?.Value<uint>() == serverId);

                if (target == null) return false;

                _serverListCache.Remove(target);
                IConfigBase.SaveJson(_serverListPath, _serverListCache);
                if (deleteFiles)
                {
                    var basePath = target["Base"]?.Value<string>();
                    if (!string.IsNullOrEmpty(basePath) && Directory.Exists(basePath))
                    {
                        try
                        {
                            // Windows 系统尝试移动到回收站，其他系统直接删除
                            if (OperatingSystem.IsWindows())
                            {
                                FileUtils.MoveToRecycleBin(basePath);
                            }
                            else
                            {
                                Directory.Delete(basePath, true);
                            }
                        }
                        catch { }
                    }
                }

                // 联动删除该服务器关联的所有定时任务
                IConfigBase.TaskList?.DeleteTasksByInstanceId(serverId);

                return true;
            }
            finally
            {
                _serverListLock.ExitWriteLock();
            }
        }

        public bool UpdateServer(McServerInfo.ServerInfo updatedServer, IReadOnlyList<string>? tags = null)
        {
            _serverListLock.EnterWriteLock();
            try
            {
                var next = (JArray)_serverListCache.DeepClone();
                var target = next
                    .FirstOrDefault(s => s["ID"]?.Value<uint>() == updatedServer.ID);

                if (target == null) return false;

                var replacement = JObject.FromObject(updatedServer);
                // Unrelated edits may have read the instance before its tags changed.
                replacement["Tags"] = tags == null
                    ? (target["Tags"] as JArray)?.DeepClone() ?? new JArray()
                    : new JArray(tags.Where(tag => !string.IsNullOrWhiteSpace(tag))
                        .Select(tag => tag.Trim()).Distinct(StringComparer.Ordinal));
                target.Replace(replacement);
                IConfigBase.SaveJsonAtomically(_serverListPath, next);
                _serverListCache = next;
                return true;
            }
            finally
            {
                _serverListLock.ExitWriteLock();
            }
        }

        public McServerInfo.ServerInfo? GetServer(uint serverId)
        {
            _serverListLock.EnterReadLock();
            try
            {
                return _serverListCache
                    .FirstOrDefault(s => s["ID"]?.Value<uint>() == serverId)
                    ?.ToObject<McServerInfo.ServerInfo>();
            }
            finally
            {
                _serverListLock.ExitReadLock();
            }
        }

        public uint GenerateServerId()
        {
            _serverListLock.EnterWriteLock();
            try
            {
                var highestSavedId = _serverListCache.Select(s => s["ID"]!.Value<int>()).DefaultIfEmpty().Max();
                // 创建请求先拿到 ID 再入队，后台写入配置前也要保留这些 ID。
                _lastGeneratedServerId = checked(Math.Max(highestSavedId, _lastGeneratedServerId) + 1);
                return (uint)_lastGeneratedServerId;
            }
            finally
            {
                _serverListLock.ExitWriteLock();
            }
        }

        public void Dispose()
        {
            _configLock?.Dispose();
            _serverListLock?.Dispose();
        }
    }
}
