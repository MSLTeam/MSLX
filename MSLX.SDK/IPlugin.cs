using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace MSLX.SDK
{
    public interface IPlugin
    {
        // 插件唯一标识 仅支持英文
        string Id { get; }

        // 插件名称
        string Name => T("未命名插件");

        // 插件描述
        string Description => T("这个开发者很懒，什么都没写。");

        // 插件图标 (应该打包在前端资源中)
        string Icon => "https://www.mslmc.cn/logo.png";

        // 插件版本
        string Version => "1.0.0";

        // 主项目最低版本
        string MinSDKVersion => "1.3.8.1";

        // 开发者名称
        string Developer => T("不知道哇！");

        // 开发者主页
        string AuthorUrl => "https://github.com/MSLTeam";

        // 插件项目主页
        string PluginUrl => "https://github.com/MSLTeam";

        /// <summary>
        /// 声明插件是否提供免登录公开页面（如对外公开的世界地图、状态大屏等）。
        /// 默认为 false。若设为 true，在管理员允许公开访问时，未登录访客才可获取本插件的前端入口。
        /// </summary>
        bool HasPublicPages => false;

        Models.Plugins.PluginMultiNodeSupport SupportsMultiNode => Models.Plugins.PluginMultiNodeSupport.NoTest;

        // 初始化 & 结束加载方法
        void OnLoad() { }
        void OnUnload() { }

        /// <summary>
        /// 注册依赖注入服务
        /// 允许插件在此处向全局 IoC 容器注册 Singleton、Scoped 或 Transient 服务
        /// </summary>
        /// <param name="services">依赖注入服务集合</param>
        void OnRegisterServices(IServiceCollection services) { }

        /// <summary>
        /// 环境初始化
        /// </summary>
        /// <param name="serviceProvider">全局依赖注入服务容器</param>
        void OnPluginInitialize(IServiceProvider serviceProvider) { }

        /// <summary>
        /// 注册 ASP.NET Core 路由端点
        /// 允许插件在此处挂载自己的 SignalR Hub、Minimal APIs 等
        /// </summary>
        /// <param name="endpoints">端点路由构建器</param>
        void OnRegisterEndpoints(IEndpointRouteBuilder endpoints) { }
    }
}
