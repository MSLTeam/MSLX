using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using MSLX.Daemon.Controllers.NodesControllers;
using MSLX.Daemon.Hubs;
using MSLX.Daemon.Localization;
using MSLX.Daemon.Middleware;
using MSLX.SDK.Localization;
using MSLX.SDK.Models;

namespace MSLX.Tests;

public class RequestLanguageTests
{
    [Theory]
    [InlineData(null, "en-US,en;q=0.9", "zh-CN", "成功")]
    [InlineData(null, "zh-TW", "zh-CN", "成功")]
    [InlineData("zh-TW", "en-US", "zh-TW", "成功")]
    [InlineData("zh-Hant", "zh-CN", "zh-TW", "成功")]
    [InlineData("zh-Hant-HK", null, "zh-TW", "成功")]
    [InlineData("zh-HK", null, "zh-TW", "成功")]
    [InlineData("zh-MO", null, "zh-TW", "成功")]
    [InlineData("zh-Hans", "zh-TW", "zh-CN", "成功")]
    [InlineData("zh", "zh-TW", "zh-CN", "成功")]
    [InlineData("zh-CN", "en-US", "zh-CN", "成功")]
    [InlineData("EN-us", "zh-CN", "en-US", "Success")]
    [InlineData("en-US", null, "en-US", "Success")]
    [InlineData("und", "en-US", "zh-CN", "成功")]
    [InlineData("en--US", "en-US", "zh-CN", "成功")]
    [InlineData("en-US, zh-CN", "en-US", "zh-CN", "成功")]
    [InlineData("en-US;q=1", "en-US", "zh-CN", "成功")]
    public async Task Protocol_OnlyUsesExplicitLanguage(string? header, string? browserLanguage, string expectedLanguage, string expectedMessage)
    {
        var context = new DefaultHttpContext();
        if (header != null) context.Request.Headers["X-MSLX-Language"] = header;
        if (browserLanguage != null) context.Request.Headers.AcceptLanguage = browserLanguage;
        context.Request.QueryString = new QueryString("?lang=en-US");
        context.Response.Headers.Vary = "Origin";
        var middleware = new RequestLanguageMiddleware(_ =>
        {
            var controller = new SlaveNodeController(NullLogger<SlaveNodeController>.Instance);
            var result = Assert.IsType<OkObjectResult>(controller.Protocol());
            var body = Assert.IsType<ApiResponse<object>>(result.Value);
            Assert.Equal(200, body.Code);
            Assert.Equal(expectedMessage, body.Message);
            return Task.CompletedTask;
        });
        await middleware.InvokeAsync(context);
        Assert.Equal(expectedLanguage, context.Response.Headers.ContentLanguage.ToString());
        var vary = context.Response.Headers.GetCommaSeparatedValues("Vary");
        Assert.Contains("Origin", vary);
        Assert.Contains("X-MSLX-Language", vary);
    }

    [Fact]
    public async Task LegacyPanel_RecognizesImageConflictAndContainerUpdateErrors()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.AcceptLanguage = "en-US";
        await new RequestLanguageMiddleware(_ =>
        {
            Assert.Contains("强制删除", DaemonMessages.T("该镜像{0}，如仍要删除请使用强制删除", "demo"));
            Assert.Contains("容器", DaemonMessages.T("守护进程运行在虚拟容器内，无法通过此方式更新，请使用 Docker Pull 命令更新镜像！"));
            return Task.CompletedTask;
        }).InvokeAsync(context);
    }

    [Theory]
    [InlineData("?lang=en-US", "zh-CN", "en-US", "Command sent.")]
    [InlineData("?lang=zh-Hant", "zh-CN", "zh-TW", "已傳送指令")]
    [InlineData("?lang=und", "en-US", "zh-CN", "命令已发送")]
    [InlineData("?lang=zh-CN&lang=en-US", "en-US", "zh-CN", "命令已发送")]
    [InlineData("", "en-US", "en-US", "Command sent.")]
    public async Task SignalR_UsesExplicitWebSocketLanguage(string query, string header, string expectedLanguage, string expectedMessage)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers["X-MSLX-Language"] = header;
        context.Request.QueryString = new QueryString(query);
        context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new HubMetadata(typeof(InstanceConsoleHub))), null));
        await new RequestLanguageMiddleware(_ =>
        {
            Assert.Equal(expectedMessage, DaemonMessages.T("命令已发送"));
            return Task.CompletedTask;
        }).InvokeAsync(context);
        Assert.Equal(expectedLanguage, context.Response.Headers.ContentLanguage.ToString());
    }

    [Fact]
    public async Task ConcurrentRequests_IsolateLanguageAndPreserveFormatting()
    {
        var culture = CultureInfo.CurrentCulture;
        var uiCulture = CultureInfo.CurrentUICulture;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Invoke(string language, string expected, string validation)
        {
            var context = new DefaultHttpContext();
            context.Request.Headers["X-MSLX-Language"] = language;
            await new RequestLanguageMiddleware(async _ =>
            {
                await release.Task;
                Assert.Equal(culture, CultureInfo.CurrentCulture);
                Assert.Equal(expected, DaemonMessages.T("创建实例 {0}", "中文{0}"));
                Assert.Equal(validation, SdkMessages.T("用户名不能为空"));
                Assert.Equal("未知键: 1", SdkMessages.T("未知键: {0}", 1));
            }).InvokeAsync(context);
        }
        var en = Invoke("en-US", "Create instance 中文{0}", "Username is required.");
        var tw = Invoke("zh-TW", "建立執行個體 中文{0}", "使用者名稱不得為空");
        var zh = Invoke("zh-CN", "创建实例 中文{0}", "用户名不能为空");
        release.SetResult();
        await Task.WhenAll(en, tw, zh);
        Assert.Equal(uiCulture, CultureInfo.CurrentUICulture);
        Assert.Equal("用户名不能为空", SdkMessages.T("用户名不能为空"));
    }

    [Fact]
    public void AdditionalResources_AreDiscoveredAndLoadedOncePerModule()
    {
        var resources = new TestResources(new()
        {
            ["Localization/fr.json"] = """{"示例 {0}":"FR {0}","仅通用包":"FR"}""",
            ["Localization/fr-CA.json"] = """{"示例 {0}":"CA {0}"}""",
            ["Localization/ja-JP.json"] = """{"示例 {0}":"JP {0}"}""",
            ["Resources/other.json"] = "[]"
        });
        var catalog = new MessageCatalog(resources);
        var empty = new MessageCatalog(new TestResources(new()));
        Assert.Equal(["zh-CN", "fr", "fr-CA", "ja-JP"], catalog.Languages);
        Assert.Equal("fr-CA", catalog.NormalizeLanguage("FR_ca"));
        Assert.Equal("fr", catalog.NormalizeLanguage("fr-BE"));
        Assert.Equal("ja-JP", catalog.NormalizeLanguage("ja"));
        Assert.Null(catalog.SupportedLanguage("de-DE"));
        Assert.Equal("zh-CN", catalog.NormalizeLanguage("de-DE"));
        Assert.Equal("zh-CN", catalog.NormalizeLanguage("zh-Hant"));
        Assert.Equal(0, resources.Opened);
        using (MessageCatalog.UseLanguage("fr-CA"))
        {
            Assert.Equal("CA 1", catalog.T("示例 {0}", 1));
            Assert.Equal("仅通用包", catalog.T("仅通用包"));
            Assert.Equal("示例 2", empty.T("示例 {0}", 2));
            Assert.Equal("CA 3", catalog.T("示例 {0}", 3));
            Assert.True(catalog.TryTranslate("示例 {0}", out var hit));
            Assert.Equal("CA {0}", hit);
            Assert.False(catalog.TryTranslate("不存在的键", out var miss));
            Assert.Equal("不存在的键", miss);
            Assert.Equal(1, resources.Opened);
        }
        Assert.False(catalog.TryTranslate("示例 {0}", out var defaultMiss));
        Assert.Equal("示例 {0}", defaultMiss);
        Assert.Equal("示例 4", catalog.T("示例 {0}", 4));
    }

    [Fact]
    public void PluginI18n_SupportsDefaultDotNamingCustomSourceAndDictionaries()
    {
        var resources = new TestResources(new()
        {
            ["MSLX.Plugin.Sample.Localization.zh-CN.json"] = """{"Hello {0}":"你好 {0}","Only zh":"仅中文"}""",
            ["MSLX.Plugin.Sample.Localization.zh-TW.json"] = """{"Hello {0}":"哈囉 {0}"}""",
            ["MSLX.Plugin.Sample.Localization.ignored.json"] = "{}"
        });
        var cachedA = MSLX.SDK.MSLX.I18n.ForAssembly(resources, "en-US");
        var cachedB = MSLX.SDK.MSLX.I18n.ForAssembly(resources, "en-US");
        Assert.Same(cachedA, cachedB);
        Assert.Equal("en-US", cachedA.DefaultLanguageTag);
        Assert.Equal(["en-US", "zh-CN", "zh-TW"], cachedA.Languages);

        using (MSLX.SDK.MSLX.I18n.UseLanguage("zh-CN"))
        {
            Assert.Equal("你好 World", cachedA.T("Hello {0}", "World"));
            Assert.Equal("仅中文", cachedA.T("Only zh"));
        }
        using (MSLX.SDK.MSLX.I18n.UseLanguage("zh-HK"))
        {
            Assert.Equal("哈囉 World", cachedA.T("Hello {0}", "World"));
            Assert.Equal("Only zh", cachedA.T("Only zh"));
        }
        using (MSLX.SDK.MSLX.I18n.UseLanguage("en-GB"))
        {
            Assert.Equal("Hello World", cachedA.T("Hello {0}", "World"));
        }

        var inline = MSLX.SDK.MSLX.I18n.FromDictionaries(new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["en-US"] = new Dictionary<string, string> { ["你好 {0}"] = "Hi {0}" },
            ["zh-TW"] = new Dictionary<string, string> { ["你好 {0}"] = "您好 {0}" }
        });
        using (MSLX.SDK.MSLX.I18n.UseLanguage("en"))
            Assert.Equal("Hi MSLX", inline.T("你好 {0}", "MSLX"));
        using (MSLX.SDK.MSLX.I18n.UseLanguage("zh-Hant"))
            Assert.Equal("您好 MSLX", inline.T("你好 {0}", "MSLX"));
    }

    private sealed class TestResources(Dictionary<string, string> resources) : Assembly
    {
        public int Opened { get; private set; }
        public override string[] GetManifestResourceNames() => resources.Keys.ToArray();
        public override Stream GetManifestResourceStream(string name)
        {
            Opened++;
            return new MemoryStream(Encoding.UTF8.GetBytes(resources[name]));
        }
    }

    [Fact]
    public void EmbeddedTranslations_PreserveFormatArguments()
    {
        foreach (var assembly in new[] { typeof(MessageCatalog).Assembly, typeof(DaemonMessages).Assembly })
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Localization/") && n.EndsWith(".json")))
        {
            using var stream = assembly.GetManifestResourceStream(name);
            Assert.NotNull(stream);
            var translations = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
            Assert.NotNull(translations);
            Assert.NotEmpty(translations);
            foreach (var (key, value) in translations)
            {
                Assert.False(string.IsNullOrWhiteSpace(value), key);
                Assert.Equal(CompositeFormat.Parse(key).MinimumArgumentCount, CompositeFormat.Parse(value).MinimumArgumentCount);
            }
        }
    }
}
