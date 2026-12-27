global using static MSLX.Daemon.Localization.DaemonMessages;

using MSLX.SDK.Localization;

namespace MSLX.Daemon.Localization;

internal static class DaemonMessages
{
    internal static readonly MessageCatalog Catalog = new(typeof(DaemonMessages).Assembly);

    internal static string T(string key, params object?[] args) => Catalog.T(key, args);

    internal static string CurrentLanguage => MessageCatalog.CurrentLanguage;
}
