using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace MSLX.SDK.Localization;

/// <summary>
/// 面向插件的国际化门面，按 Assembly 弱引用缓存，确保插件卸载时可正常被 GC 回收。
/// </summary>
public sealed class PluginI18nFacade
{
    private readonly ConditionalWeakTable<Assembly, ConcurrentDictionary<string, MessageCatalog>> _cache = new();

    /// <summary>
    /// 当前异步上下文协商后的语言标签（例如 zh-CN、zh-TW、en-US）。
    /// </summary>
    public string CurrentLanguage => MessageCatalog.CurrentLanguage;

    /// <summary>
    /// 宿主默认源语言标签（zh-CN）。
    /// </summary>
    public string DefaultLanguage => MessageCatalog.DefaultLanguage;

    /// <summary>
    /// 为指定程序集获取或创建缓存的 MessageCatalog。
    /// 支持 Localization/{tag}.json 与 {Namespace}.Localization.{tag}.json 两种嵌入资源命名。
    /// </summary>
    public MessageCatalog ForAssembly(Assembly assembly, string defaultLanguage = MessageCatalog.DefaultLanguage)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var normalizedDefault = CultureInfo.GetCultureInfo(defaultLanguage).Name;
        var byDefault = _cache.GetOrCreateValue(assembly);
        return byDefault.GetOrAdd(normalizedDefault, static (lang, asm) => new MessageCatalog(asm, null, lang), assembly);
    }

    /// <summary>
    /// 为指定类型所在程序集获取或创建缓存的 MessageCatalog。
    /// </summary>
    public MessageCatalog For<T>(string defaultLanguage = MessageCatalog.DefaultLanguage)
        => ForAssembly(typeof(T).Assembly, defaultLanguage);

    /// <summary>
    /// 使用内存字典创建独立的 MessageCatalog（适合词条较少、不想单独维护 JSON 文件的插件）。
    /// </summary>
    public MessageCatalog FromDictionaries(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> catalogs,
        string defaultLanguage = MessageCatalog.DefaultLanguage)
        => MessageCatalog.FromDictionaries(catalogs, defaultLanguage);

    /// <summary>
    /// 在当前异步上下文内临时切换语言，Dispose 时自动恢复。
    /// </summary>
    public IDisposable UseLanguage(string language) => MessageCatalog.UseLanguage(language);
}
