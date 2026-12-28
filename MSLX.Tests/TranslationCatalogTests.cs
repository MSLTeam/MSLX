using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MSLX.Tests;

public class TranslationCatalogTests
{
    [Theory]
    [InlineData("MSLX.Daemon")]
    [InlineData("MSLX.SDK")]
    [InlineData("MSLX.Desktop")]
    public void TranslationKeysMatchSource(string module)
    {
        var directory = Path.Combine(RepositoryRoot(), module);
        var references = new Dictionary<string, string>(StringComparer.Ordinal);
        var errors = new List<string>();
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order())
        {
            var file = Path.GetRelativePath(directory, path);
            if (file.Split(Path.DirectorySeparatorChar)[0] is "obj" or "bin" or "Frontend") continue;
            if (file.EndsWith(".cs"))
                ReadCode(file, File.ReadAllText(path), references, errors);
            else if (file.EndsWith(".axaml"))
                ReadMarkup(file, XDocument.Load(path, LoadOptions.SetLineInfo), references);
        }

        Assert.NotEmpty(references);
        foreach (var locale in new[] { "en-US", "zh-TW" })
            CheckCatalog(directory, locale, references, errors);
        Assert.True(errors.Count == 0, $"{module}:\n{string.Join('\n', errors)}");
    }

    private static void CheckCatalog(string directory, string locale, Dictionary<string, string> references, List<string> errors)
    {
        var catalog = $"Localization/{locale}.json";
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, catalog)));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in document.RootElement.EnumerateObject())
        {
            var key = entry.Name;
            var value = entry.Value.GetString();
            var location = $"{catalog}: {key}";
            if (!seen.Add(key)) errors.Add($"{location} 重复定义");
            if (!references.ContainsKey(key)) errors.Add($"{location} 未被源码引用");
            // 繁简同形的词条（如“成功”）可以与原文相同。
            if (string.IsNullOrWhiteSpace(value) ||
                (locale == "en-US" && value.Trim() == key.Trim() && Regex.IsMatch(key, @"\p{IsCJKUnifiedIdeographs}")))
                errors.Add($"{location} 缺少翻译");
            else if (!Slots(key).SequenceEqual(Slots(value)))
                errors.Add($"{location} 占位符与原文不一致");
        }

        foreach (var (key, file) in references)
            if (!seen.Contains(key)) errors.Add($"{file}: {catalog} 缺少翻译「{key}」");
    }

    private static string RepositoryRoot([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, ".."));

    private static IEnumerable<string> Slots(string text)
    {
        CompositeFormat.Parse(text);
        return Regex.Matches(text, @"(?<!\{)\{(\d+)").Select(m => m.Groups[1].Value).Order();
    }

    private static void ReadCode(string file, string source, Dictionary<string, string> keys, List<string> errors)
    {
        // 同时覆盖仅在调试版或发布版出现的界面文案。
        var options = new CSharpParseOptions();
        Scan(options);
        if (source.Contains("#if")) Scan(options.WithPreprocessorSymbols("DEBUG"));

        void Scan(CSharpParseOptions parseOptions)
        {
            var root = CSharpSyntaxTree.ParseText(source, parseOptions).GetRoot();
            foreach (var node in root.DescendantNodes())
            {
                var expression = node switch
                {
                    InvocationExpressionSyntax call when call.Expression is IdentifierNameSyntax { Identifier.ValueText: "T" or "Msg" }
                        or MemberAccessExpressionSyntax { Name.Identifier.ValueText: "T" or "Msg" }
                        => call.ArgumentList.Arguments.FirstOrDefault()?.Expression,
                    AttributeArgumentSyntax { NameEquals.Name.Identifier.ValueText: "ErrorMessage" } argument
                        => argument.Expression,
                    _ => null
                };
                if (expression == null) continue;
                var location = $"{file}:{expression.GetLocation().GetLineSpan().StartLinePosition.Line + 1}";
                if (expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression))
                    keys.TryAdd(literal.Token.ValueText, location);
                // 翻译器转发参数；模型校验消息的键由 ErrorMessage 注解提供。
                else if (!(file.StartsWith("Localization" + Path.DirectorySeparatorChar) && expression.ToString() == "key")
                         && !(file == "Program.cs" && expression.ToString() == "firstErrorMessage"))
                    errors.Add($"{location}: 无法核对动态语言键「{expression}」，请使用固定键和占位符");
            }
        }
    }

    private static void ReadMarkup(string file, XDocument document, Dictionary<string, string> keys)
    {
        foreach (var attribute in document.Descendants().Attributes())
        {
            var match = Regex.Match(attribute.Value, """^\{\w+:Translate\s+(['"])(.*)\1\}$""", RegexOptions.Singleline);
            if (!match.Success) continue;
            var key = match.Groups[2].Value.Replace(@"\\", @"\").Replace(@"\'", "'").Replace("\\\"", "\"");
            keys.TryAdd(key, $"{file}:{((IXmlLineInfo)attribute).LineNumber}");
        }
    }
}
