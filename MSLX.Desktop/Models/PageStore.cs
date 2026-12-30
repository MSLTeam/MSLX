using Material.Icons;
using Material.Icons.Avalonia;
using MSLX.Desktop.Views;
using MSLX.Desktop.Views.CreateInstance;
using MSLX.Desktop.Views.CreateTunnel.MSLFrp;
using MSLX.Desktop.Views.LinkDaemon;
using SukiUI.Controls;
using System.Collections.ObjectModel;

namespace MSLX.Desktop.Models
{
    internal class PageStore
    {
        public static ObservableCollection<SukiSideMenuItem> MainPages { get; set; } = new ObservableCollection<SukiSideMenuItem>
        {
            new SukiSideMenuItem
            {
                Header = T("欢迎"),
                Icon = new MaterialIcon()
                {
                    Kind = MaterialIconKind.HandWave,
                },
                PageContent = new WelcomePage(),
            },
            new() {
                Header = T("主页"),
                Icon = new MaterialIcon()
                {
                    Kind = MaterialIconKind.Home,
                },
                PageContent = new HomePage(),
            },
            new() {
                Header = T("服务器列表"),
                Icon = new MaterialIcon()
                {
                    Kind = MaterialIconKind.ViewList,
                },
                PageContent = new InstanceListPage(),
            },
            new() {
                Header = T("内网映射"),
                Icon = new MaterialIcon()
                {
                    Kind = MaterialIconKind.NavigationVariant,
                },
                PageContent = new TunnelListPage(),
            },
            new() {
                Header = T("点对点联机"),
                Icon = new MaterialIcon()
                {
                    Kind = MaterialIconKind.SwapHorizontalBold,
                },
                PageContent = new PlayerConnectionPage(),
            },
            new() {
                Header = T("设置"),
                Icon = new MaterialIcon()
                {
                    Kind = MaterialIconKind.Settings,
                },
                PageContent = new SettingsPage(),
            },
            new() {
                Header = T("关于"),
                Icon = new MaterialIcon()
                {
                    Kind = MaterialIconKind.Info,
                },
                PageContent =new AboutPage(),
            }
        };

        public static SukiSideMenuItem CreateMCServerMenuItem = new SukiSideMenuItem
        {
            Header = T("创建实例"),
            Icon = new MaterialIcon()
            {
                Kind = MaterialIconKind.AddCircle,
            },
            IsContentMovable = false,
            PageContent = new CreateMCServer()
        };
        private static readonly CreateMSLFrpTunnel CreateMSLFrpTunnelPage = new();
        public static SukiSideMenuItem CreateMSLFrpTunnelMenuItem = new SukiSideMenuItem
        {
            Header = T("添加隧道"),
            Icon = new MaterialIcon()
            {
                Kind = MaterialIconKind.AddCircle,
            },
            IsContentMovable = false,
            PageContent = PageStore.CreateMSLFrpTunnelPage
        };
    }
}
