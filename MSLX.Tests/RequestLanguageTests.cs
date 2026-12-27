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
    [InlineData(null, "zh-CN", "成功")]
    [InlineData("*", "zh-CN", "成功")]
    [InlineData("en-US;q=0", "zh-CN", "成功")]
    [InlineData("en-US;q=0.1, zh-CN;q=0.9", "zh-CN", "成功")]
    [InlineData("EN-us;q=0.8, zh-CN;q=0.3", "en-US", "Success")]
    public async Task Protocol_UsesPreferredSupportedLanguage(string? header, string expectedLanguage, string expectedMessage)
    {
        var context = new DefaultHttpContext();
        if (header != null) context.Request.Headers.AcceptLanguage = header;
        context.Request.QueryString = new QueryString("?lang=en-US");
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
        Assert.Contains("Accept-Language", context.Response.Headers.Vary.ToString());
    }

    [Fact]
    public async Task SignalR_UsesExplicitWebSocketLanguage()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.AcceptLanguage = "zh-CN";
        context.Request.QueryString = new QueryString("?lang=en-US");
        context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new HubMetadata(typeof(InstanceConsoleHub))), null));
        await new RequestLanguageMiddleware(_ =>
        {
            Assert.Equal("Command sent.", DaemonMessages.T("命令已发送"));
            return Task.CompletedTask;
        }).InvokeAsync(context);
        Assert.Equal("en-US", context.Response.Headers.ContentLanguage.ToString());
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
            context.Request.Headers.AcceptLanguage = language;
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
        var zh = Invoke("zh-CN", "创建实例 中文{0}", "用户名不能为空");
        release.SetResult();
        await Task.WhenAll(en, zh);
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
        Assert.Equal(0, resources.Opened);
        using (MessageCatalog.UseLanguage("fr-CA"))
        {
            Assert.Equal("CA 1", catalog.T("示例 {0}", 1));
            Assert.Equal("仅通用包", catalog.T("仅通用包"));
            Assert.Equal("示例 2", empty.T("示例 {0}", 2));
            Assert.Equal("CA 3", catalog.T("示例 {0}", 3));
            Assert.Equal(1, resources.Opened);
        }
        Assert.Equal("示例 4", catalog.T("示例 {0}", 4));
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
