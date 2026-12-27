global using static MSLX.Daemon.Localization.DaemonMessages;
global using TaskText = MSLX.SDK.Localization.TaskText;

using MSLX.SDK.Localization;

namespace MSLX.Daemon.Localization;

internal static class DaemonMessages
{
    internal const string LanguageHeader = "X-MSLX-Language";
    internal static readonly MessageCatalog Catalog = new(typeof(DaemonMessages).Assembly);

    internal static string T(string key, params object?[] args) => Catalog.T(key, args);
    internal static TaskText Msg(string key, params object?[] args) => new(Catalog, key, args);

    internal static string CurrentLanguage => MessageCatalog.CurrentLanguage;
}
