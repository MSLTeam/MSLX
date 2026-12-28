using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Interactivity;
using MSLX.Desktop.Models;
using MSLX.Desktop.Utils;
using MSLX.Desktop.Utils.API;
using MSLX.Desktop.ViewModels.CreateTunnel.MSLFrp;
using Newtonsoft.Json.Linq;
using SukiUI.Dialogs;
using SukiUI.Toasts;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using static MSLX.Desktop.Models.MSLFrpModel;

namespace MSLX.Desktop.Views.CreateTunnel.MSLFrp;

public partial class MainPage : UserControl
{
    private string _userToken = string.Empty;

    private readonly Dictionary<int, string> _nodeMap = new();
    private CreateMSLFrpTunnel FatherControl { get; set; }

    public class UserInfo
    {
        public string Username { get; set; } = string.Empty;
        public string UserGroup { get; set; } = string.Empty;
        public string UserMaxTunnels { get; set; } = string.Empty;
        public string UserOutdated { get; set; } = string.Empty;
    }

    private UserInfo _userInfo = new();

    // ViewModel
    private MainPageViewModel _vm = new();

    public MainPage(CreateMSLFrpTunnel fatherControl, UserInfo userInfo)
    {
        InitializeComponent();
        _vm = (MainPageViewModel)DataContext!;
        FatherControl = fatherControl;
        _userInfo = userInfo;
        _vm.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(MainPageViewModel.SelectedNode) && _vm.SelectedNode != null)
            {
                if (CreateProtocolCombo.SelectedIndex == 1 && !_vm.SelectedNode.KcpSupport)
                {
                    CreateProtocolCombo.SelectedIndex = 0;
                }
                else if (CreateProtocolCombo.SelectedIndex == 2 && !_vm.SelectedNode.WssSupport)
                {
                    CreateProtocolCombo.SelectedIndex = 0;
                }
            }
        };
        Initialized += OnInitialized;
    }

    // design time constructor
    public MainPage() : this(new CreateMSLFrpTunnel(), new UserInfo()) { }

    // 初始化
    private async void OnInitialized(object? sender, EventArgs e)
    {
        // 设置默认值
        CreateNameBox.Text = $"MSLX_{DateTime.Now:yyMMddHHmmss}";
        CreateLocalIpBox.Text = "127.0.0.1";
        CreateLocalPortBox.Value = 25565;
        var random = new Random();
        CreateRemotePortBox.Value = random.Next(10000, 65535);

        UsernameText.Text = _userInfo.Username;
        UserGroupText.Text = _userInfo.UserGroup;
        UserMaxTunnelsText.Text = _userInfo.UserMaxTunnels;
        UserOutdatedText.Text = _userInfo.UserOutdated;

        await GetNodes();
        await GetTunnels();
    }

    private async Task GetNodes()
    {
        try
        {
            var response = await MSLUserService.GetAsync("/frp/nodeList", new Dictionary<string, string> { ["Authorization"] = $"Bearer {_userToken}" });

            if (response.IsSuccess != true || response.Content == null)
            {
                DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("错误"))
                .WithContent(T("获取节点列表失败"))
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
                return;
            }

            JObject json = JObject.Parse(response.Content);
            if (json["code"]?.Value<int>() != 200)
            {
                DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("获取节点列表失败"))
                .WithContent(json["msg"]?.Value<string>() ?? "Err")
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
                return;
            }

            JToken? data = json["data"];
            if (data == null || !data.HasValues) return;

            _nodeMap.Clear();
            _vm.Nodes.Clear();

            foreach (var nodeItem in data)
            {
                int nodeId = nodeItem["id"]?.Value<int>() ?? 0;
                string nodeName = nodeItem["node"]?.Value<string>() ?? string.Empty;
                _nodeMap[nodeId] = nodeName;

                _vm.Nodes.Add(new Node
                {
                    Id = nodeId,
                    AllowUserGroup = nodeItem["allow_user_group"]?.Value<int>() ?? 0,
                    Type = (nodeItem["allow_user_group"]?.Value<int>() ?? 0) == 0 ? T("免费")
                        : (nodeItem["allow_user_group"]?.Value<int>() ?? 1) == 1 ? T("高级") : T("超级"),
                    Bandwidth = nodeItem["bandwidth"]?.Value<int>() ?? 0,
                    HttpSupport = (nodeItem["http_support"]?.Value<int>() ?? 0) == 1,
                    UdpSupport = (nodeItem["udp_support"]?.Value<int>() ?? 0) == 1,
                    KcpSupport = (nodeItem["kcp_support"]?.Value<int>() ?? 0) == 1,
                    WssSupport = (nodeItem["wss_support"]?.Value<int>() ?? 0) == 1,
                    MaxOpenPort = nodeItem["max_open_port"]?.Value<int>() ?? 0,
                    MinOpenPort = nodeItem["min_open_port"]?.Value<int>() ?? 0,
                    NeedRealName = (nodeItem["need_real_name"]?.Value<int>() ?? 0) == 1,
                    Name = nodeName,
                    IsOnline = nodeItem["status"]?.Value<int>() == 1,
                    Remarks = nodeItem["remarks"]?.Value<string>() ?? string.Empty
                });
            }

            if (_vm.Nodes.Count > 0)
                NodeListBox.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine(ex.Message);
        }
    }

    private async Task GetTunnels()
    {
        try
        {
            var response = await MSLUserService.GetAsync("/frp/getTunnelList", new Dictionary<string, string> { ["Authorization"] = $"Bearer {_userToken}" });

            if (!response.IsSuccess || response.Content == null)
            {
                DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("错误"))
                .WithContent(T("获取隧道列表失败"))
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
                return;
            }

            JObject json = JObject.Parse(response.Content);
            if (json["code"]?.Value<int>() != 200)
            {
                DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("获取隧道列表失败"))
                .WithContent(json["msg"]?.Value<string>() ?? "Err")
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
                return;
            }

            JToken? data = json["data"];
            if (data == null || !data.HasValues) return;

            _vm.Tunnels.Clear();
            foreach (var tunnel in data)
            {
                int nodeId = tunnel["node_id"]?.Value<int>() ?? 0;
                string nodeName = _nodeMap.ContainsKey(nodeId) ? _nodeMap[nodeId] : T("未知节点");
                string protocol = tunnel["protocol"]?.Value<string>()
                    ?? ((tunnel["use_kcp"]?.Value<int>() ?? 0) == 1 ? "kcp" : "tcp");
                _vm.Tunnels.Add(new Tunnel
                {
                    Id = tunnel["id"]?.Value<int>() ?? 0,
                    Name = tunnel["name"]?.Value<string>() ?? string.Empty,
                    Remarks = tunnel["remarks"]?.Value<string>() ?? string.Empty,
                    Status = (tunnel["status"]?.Value<int>() ?? 0) == 0 ? T("隧道未启动") : T("隧道已在线"),
                    LocalPort = tunnel["local_port"]?.Value<int>() ?? 0,
                    RemotePort = tunnel["remote_port"]?.Value<int>() ?? 0,
                    Node = nodeName,
                    Protocol = protocol.ToUpper()
                });
            }

            if (_vm.Tunnels.Count > 0)
                TunnelListBox.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine(ex.Message);
        }
    }

    // 按钮事件
    private async void RefreshTunnels_Click(object? sender, RoutedEventArgs e)
        => await GetTunnels();

    private async void DeleteTunnel_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm.SelectedTunnel == null)
        {
            DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("错误"))
                .WithContent(T("请选择一条隧道！"))
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
            return;
        }
        try
        {
            var response = await MSLUserService.PostAsync(
                "/frp/deleteTunnel",
                HttpService.PostContentType.Json,
                new Dictionary<string, string> { ["id"] = _vm.SelectedTunnel.Id.ToString() }
            );
            JObject json = JObject.Parse(response.Content ?? string.Empty);
            if (json["code"]?.Value<int>() == 200)
            {
                DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("删除隧道"))
                .WithContent(T("隧道删除成功！"))
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
                await GetTunnels();
            }
            else
            {
                DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("删除隧道失败"))
                .WithContent(json["msg"]?.Value<string>() ?? T("未知错误"))
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
            }
        }
        catch (Exception ex)
        {
            DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("删除隧道失败"))
                .WithContent(ex.Message)
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
        }
    }

    private async void UseTunnel_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm.SelectedTunnel == null)
        {
            DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("错误"))
                .WithContent(T("请选择一条隧道！"))
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
            return;
        }
        try
        {
            var response = await MSLUserService.GetAsync("/frp/getTunnelConfig", new Dictionary<string, string> { ["id"] = _vm.SelectedTunnel.Id.ToString() });
            if (!response.IsSuccess || response.Content == null)
            {
                DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("隧道配置失败"))
                .WithContent(T("获取隧道配置失败: {0}", response.StatusCode))
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
                return;
            }
            JObject json = JObject.Parse(response.Content);
            if (json["code"]?.Value<int>() != 200)
            {
                DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("隧道配置失败"))
                .WithContent(json["msg"]?.Value<string>() ?? "Err")
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
                return;
            }
            // Debug.WriteLine(json);
            var frpConfig = json["data"]?.Value<string>();
            if (string.IsNullOrEmpty(frpConfig))
            {
                DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("隧道配置失败"))
                .WithContent(T("配置为空"))
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
                return;
            }
            await DaemonAPIService.PostApiAsync("/api/frp/add", null, HttpService.PostContentType.Json, new Dictionary<string, string>
            {
                {"name",_vm.SelectedTunnel.Name },
                {"provider","MSLFrp" },
                {"config",frpConfig },
                {"format","toml" }
            });
            DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Success)
                .WithTitle(T("成功"))
                .WithContent(T("隧道配置已发送到守护进程！"))
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
            if (SideMenuHelper.Current.SideMenu.Items.Contains(PageStore.CreateMSLFrpTunnelMenuItem))
            {
                SideMenuHelper.Current.NavigateTo<TunnelListPage>();
                SideMenuHelper.Current.NavigateRemove(this);
                return;
            }
        }
        catch (Exception ex)
        {
            DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("隧道配置失败"))
                .WithContent(ex.Message)
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
        }
    }

    // 节点列表页按钮事件
    private async void RefreshNodes_Click(object? sender, RoutedEventArgs e)
        => await GetNodes();

    private async void CreateTunnel_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm.SelectedNode == null)
        {
            DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("错误"))
                .WithContent(T("请选择一个节点！"))
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
            return;
        }
        try
        {
            int typeIndex = CreateTypeCombo.SelectedIndex;
            string type = typeIndex == 0 ? "tcp" : typeIndex == 1 ? "udp" : typeIndex == 2 ? "http" : "https";

            int protocolIndex = CreateProtocolCombo.SelectedIndex;
            string protocol = protocolIndex == 1 ? "kcp" : protocolIndex == 2 ? "wss" : "tcp";

            if (protocol == "kcp" && !_vm.SelectedNode.KcpSupport)
            {
                protocol = "tcp";
            }
            else if (protocol == "wss" && !_vm.SelectedNode.WssSupport)
            {
                protocol = "tcp";
            }

            var response = await MSLUserService.PostAsync(
                "/frp/addTunnel",
                HttpService.PostContentType.Json,
                new Dictionary<string, object>
                {
                    ["name"] = CreateNameBox.Text ?? string.Empty,
                    ["local_ip"] = CreateLocalIpBox.Text ?? "127.0.0.1",
                    ["local_port"] = ((int)(CreateLocalPortBox.Value ?? 25565)).ToString(),
                    ["remote_port"] = ((int)(CreateRemotePortBox.Value ?? 0)).ToString(),
                    ["id"] = _vm.SelectedNode.Id.ToString(),
                    ["type"] = type,
                    ["remarks"] = $"Create By MSLX {Assembly.GetExecutingAssembly().GetName().Version}",
                    ["protocol"] = protocol,
                    ["use_kcp"] = protocol == "kcp"
                }
            );
            JObject json = JObject.Parse(response?.Content ?? string.Empty);
            if (json["code"]?.Value<int>() == 200)
            {
                DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Success)
                .WithTitle(T("成功"))
                .WithContent(T("隧道创建成功！"))
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
                await GetTunnels();
                MainTabControl.SelectedIndex = 0; // 切回"我的隧道"Tab
            }
            else
            {
                DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("创建隧道失败"))
                .WithContent(json["msg"]?.Value<string>() ?? T("未知错误"))
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
            }
        }
        catch (Exception ex)
        {
            DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("创建隧道失败"))
                .WithContent(ex.Message)
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
        }
    }

    // 退出登录
    private async void ExitLogin_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var response = await MSLUserService.GetAsync("/user/logout", new Dictionary<string, string> { ["Authorization"] = $"Bearer {_userToken}" });
            JObject json = JObject.Parse(response?.Content ?? string.Empty);
            if (json["code"]?.Value<int>() == 200)
            {
                ConfigService.Config.WriteConfigKey("MSLUserToken", string.Empty);
                DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("退出登录"))
                .WithContent(T("退出登录成功！"))
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
                _userToken = string.Empty;
                FatherControl.ShowLoginPage();
            }
        }
        catch (Exception ex)
        {
            DialogService.ToastManager.CreateToast()
                .OfType(NotificationType.Error)
                .WithTitle(T("退出登录失败"))
                .WithContent(ex.Message)
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
        }
    }

    private void OpenWebsite_Click(object? sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("https://user.mslmc.net") { UseShellExecute = true });
    }
}
