using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace MSLX.SDK.Localization;

public sealed class MessageCatalog
{
    public const string DefaultLanguage = "zh-CN";
    private const string ResourcePrefix = "Localization/";
    private static readonly AsyncLocal<string?> RequestedLanguage = new();
    private readonly Dictionary<string, Lazy<Dictionary<string, string>>> _resources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string>? _language;

    public static string CurrentLanguage => RequestedLanguage.Value ?? DefaultLanguage;
    public IReadOnlyList<string> Languages { get; }

    public MessageCatalog(Assembly assembly, Func<string>? language = null)
    {
        _language = language;
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal) ||
                !name.EndsWith(".json", StringComparison.Ordinal)) continue;
            var tag = CultureInfo.GetCultureInfo(name[ResourcePrefix.Length..^5]).Name;
            if (tag == DefaultLanguage) continue;
            _resources.Add(tag, new Lazy<Dictionary<string, string>>(() =>
            {
                using var stream = assembly.GetManifestResourceStream(name)
                    ?? throw new InvalidOperationException(name);
                return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
                    ?? throw new InvalidDataException(name);
            }));
        }
        Languages = Array.AsReadOnly<string>([DefaultLanguage, .. _resources.Keys.Order(StringComparer.Ordinal)]);
    }

    public string? SupportedLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language) || language.Length > 85) return null;
        var tag = language.Trim().Replace('_', '-');
        // 繁体标签应先匹配繁体资源，不能按通用 zh 前缀选中简体。
        if (tag.StartsWith("zh-", StringComparison.OrdinalIgnoreCase))
        {
            var exact = Languages.FirstOrDefault(item => item.Equals(tag, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
            if (tag.Split('-')[1].ToLowerInvariant() is "hant" or "tw" or "hk" or "mo" &&
                _resources.ContainsKey("zh-TW"))
                return "zh-TW";
        }
        // 先匹配完整标签，逐级去掉区域等子标签后再选择同语种资源。
        while (true)
        {
            var prefix = tag + "-";
            var match = Languages.FirstOrDefault(item => item.Equals(tag, StringComparison.OrdinalIgnoreCase))
                ?? Languages.FirstOrDefault(item => item.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;
            var split = tag.LastIndexOf('-');
            if (split < 1) return null;
            tag = tag[..split];
        }
    }

    public string NormalizeLanguage(string? language) => SupportedLanguage(language) ?? DefaultLanguage;

    public string T(string key, params object?[] args)
    {
        var language = _language?.Invoke() ?? CurrentLanguage;
        var template = key;
        if (language != DefaultLanguage &&
            (_resources.TryGetValue(language, out var resource) ||
             _resources.TryGetValue(NormalizeLanguage(language), out resource)) &&
            resource.Value.TryGetValue(key, out var translation) &&
            !string.IsNullOrWhiteSpace(translation))
            template = translation;
        return args.Length == 0 ? template : string.Format(CultureInfo.CurrentCulture, template, args);
    }

    // 只切换当前异步上下文的界面语言，保留数字和日期的原有格式。
    public static IDisposable UseLanguage(string language)
    {
        var scope = new LanguageScope(RequestedLanguage.Value, CultureInfo.CurrentUICulture);
        var culture = CultureInfo.GetCultureInfo(language);
        RequestedLanguage.Value = culture.Name;
        CultureInfo.CurrentUICulture = culture;
        return scope;
    }

    private sealed class LanguageScope(string? previous, CultureInfo previousCulture) : IDisposable
    {
        public void Dispose()
        {
            RequestedLanguage.Value = previous;
            CultureInfo.CurrentUICulture = previousCulture;
        }
    }
}
