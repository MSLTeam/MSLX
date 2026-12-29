namespace MSLX.SDK.Localization;

// 任务可能由不同语言的客户端轮询。只保存词条和参数，读取时再选语言。
public sealed class TaskText
{
    private readonly MessageCatalog? _catalog;
    private readonly Func<string>? _render;
    private readonly string _text;
    private readonly object?[] _args;

    internal TaskText(MessageCatalog? catalog, string text, object?[] args)
    {
        _catalog = catalog;
        _text = text;
        _args = args;
    }

    private TaskText(Func<string> render)
    {
        _render = render;
        _text = string.Empty;
        _args = [];
    }

    // 插件、文件名和外部进程的原文不可当作语言键或格式串解析。
    public static implicit operator TaskText(string text) => new(null, text, []);

    internal static TaskText Format(string format, params object?[] args) => new(null, format, args);

    public static TaskText Join(TaskText separator, IEnumerable<object?> values)
    {
        var items = values.ToArray();
        return new TaskText(() => string.Join(separator.ToString(), items.Select(item => item?.ToString() ?? string.Empty)));
    }

    public override string ToString() => _render?.Invoke()
        ?? _catalog?.T(_text, _args)
        ?? (_args.Length == 0 ? _text : string.Format(_text, _args));

    internal Exception AsException() => AsException(message => new Exception(message));

    internal TException AsException<TException>(Func<string, TException> factory) where TException : Exception
    {
        var error = factory(ToString());
        error.Data[typeof(TaskText)] = this;
        return error;
    }

    internal static TaskText FromException(Exception error) =>
        error.Data[typeof(TaskText)] as TaskText ?? error.Message;
}
