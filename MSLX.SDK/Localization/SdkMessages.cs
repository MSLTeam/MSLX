global using static MSLX.SDK.Localization.SdkMessages;

namespace MSLX.SDK.Localization;

public static class SdkMessages
{
    private static readonly MessageCatalog Catalog = new(typeof(SdkMessages).Assembly);

    public static string T(string key, params object?[] args) => Catalog.T(key, args);
    internal static TaskText Msg(string key, params object?[] args) => new(Catalog, key, args);
}
