using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace MSLX.SDK.Localization;

public sealed class MessageCatalog
{
    public const string DefaultLanguage = "zh-CN";
    private const string ResourcePrefix = "Localization/";
    private static readonly AsyncLocal<string?> RequestedLanguage = new();
    private readonly string _defaultLanguage;
    private readonly Dictionary<string, Lazy<Dictionary<string, string>>> _resources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string>? _language;

    public static string CurrentLanguage => RequestedLanguage.Value ?? DefaultLanguage;
    public string DefaultLanguageTag => _defaultLanguage;
    public IReadOnlyList<string> Languages { get; }

    public MessageCatalog(Assembly assembly, Func<string>? language = null, string defaultLanguage = DefaultLanguage)
    {
        _language = language;
        _defaultLanguage = CultureInfo.GetCultureInfo(defaultLanguage).Name;
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!TryExtractLanguageTag(name, out var tag)) continue;
            if (tag == _defaultLanguage || _resources.ContainsKey(tag)) continue;
            _resources.Add(tag, new Lazy<Dictionary<string, string>>(() =>
            {
                using var stream = assembly.GetManifestResourceStream(name)
                    ?? throw new InvalidOperationException(name);
                return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
                    ?? throw new InvalidDataException(name);
            }));
        }
        Languages = Array.AsReadOnly<string>([_defaultLanguage, .. _resources.Keys.Order(StringComparer.Ordinal)]);
    }

    private MessageCatalog(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> catalogs,
        Func<string>? language,
        string defaultLanguage)
    {
        _language = language;
        _defaultLanguage = CultureInfo.GetCultureInfo(defaultLanguage).Name;
        foreach (var (rawTag, entries) in catalogs)
        {
            var tag = CultureInfo.GetCultureInfo(rawTag).Name;
            if (tag == _defaultLanguage) continue;
            var copy = new Dictionary<string, string>(entries, StringComparer.Ordinal);
            _resources[tag] = new Lazy<Dictionary<string, string>>(() => copy);
        }
        Languages = Array.AsReadOnly<string>([_defaultLanguage, .. _resources.Keys.Order(StringComparer.Ordinal)]);
    }

    public static MessageCatalog FromDictionaries(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> catalogs,
        string defaultLanguage = DefaultLanguage,
        Func<string>? language = null)
        => new(catalogs, language, defaultLanguage);

    private static readonly HashSet<string> KnownCultures = new(
        CultureInfo.GetCultures(CultureTypes.AllCultures)
            .Select(c => c.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name)),
        StringComparer.OrdinalIgnoreCase);

    private static bool TryExtractLanguageTag(string resourceName, out string tag)
    {
        tag = string.Empty;
        if (!resourceName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return false;

        string rawTag;
        if (resourceName.StartsWith(ResourcePrefix, StringComparison.Ordinal))
        {
            rawTag = resourceName[ResourcePrefix.Length..^5];
        }
        else
        {
            const string dotMarker = ".Localization.";
            var idx = resourceName.IndexOf(dotMarker, StringComparison.Ordinal);
            if (idx < 0) return false;
            rawTag = resourceName[(idx + dotMarker.Length)..^5];
        }

        if (string.IsNullOrWhiteSpace(rawTag) || rawTag.Contains('/') || rawTag.Contains('\\'))
            return false;

        var candidate = rawTag.Replace('_', '-');
        var isStructuredTag = System.Text.RegularExpressions.Regex.IsMatch(
            candidate,
            @"\A[A-Za-z]{2,3}(?:-[A-Za-z]{4}|-(?:[A-Za-z]{2}|\d{3}))+\z");
        if (!KnownCultures.Contains(candidate) && !isStructuredTag)
            return false;

        try
        {
            tag = CultureInfo.GetCultureInfo(candidate).Name;
            return !string.IsNullOrWhiteSpace(tag);
        }
        catch (CultureNotFoundException)
        {
            return false;
        }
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
                (_resources.ContainsKey("zh-TW") || _defaultLanguage.Equals("zh-TW", StringComparison.OrdinalIgnoreCase)))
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

    public string NormalizeLanguage(string? language) => SupportedLanguage(language) ?? _defaultLanguage;

    public bool TryTranslate(string key, out string translation)
    {
        var language = _language?.Invoke() ?? CurrentLanguage;
        var resolved = NormalizeLanguage(language);
        if (resolved != _defaultLanguage &&
            _resources.TryGetValue(resolved, out var resource) &&
            resource.Value.TryGetValue(key, out var value) &&
            !string.IsNullOrWhiteSpace(value))
        {
            translation = value;
            return true;
        }

        translation = key;
        return false;
    }

    public string T(string key, params object?[] args)
    {
        TryTranslate(key, out var template);
        return args.Length == 0 ? template : string.Format(CultureInfo.CurrentCulture, template, args);
    }

    public TaskText Msg(string key, params object?[] args) => new(this, key, args);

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
