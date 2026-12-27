global using static MSLX.Desktop.Localization.DesktopI18n;

using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Markup.Xaml;
using MSLX.Desktop.Utils;
using MSLX.SDK.Localization;

namespace MSLX.Desktop.Localization;

public static class DesktopI18n
{
    public static string Language { get; private set; } = MessageCatalog.DefaultLanguage;

    private static readonly MessageCatalog Messages = new(typeof(App).Assembly, () => Language);

    internal static IReadOnlyList<string> Languages => Messages.Languages;

    internal static string LanguageName(string tag) => tag switch
    {
        "zh-CN" => "简体中文",
        "zh-TW" => "繁體中文",
        "en-US" => "English",
        _ => CultureInfo.GetCultureInfo(tag).NativeName
    };

    internal static IDisposable BeginSession()
    {
        var preference = ConfigService.Config.ReadConfigKey("Language")?.ToString();
        Language = Messages.NormalizeLanguage(string.IsNullOrWhiteSpace(preference)
            ? CultureInfo.CurrentUICulture.Name
            : preference);
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo(Language);
        return MessageCatalog.UseLanguage(Language);
    }

    internal static string T(string key, params object?[] args) => Messages.T(key, args);
}

public sealed class TranslateExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => T(key);
}
