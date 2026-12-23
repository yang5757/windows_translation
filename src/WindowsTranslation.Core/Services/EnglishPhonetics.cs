using System.IO.Compression;
using System.Text.RegularExpressions;

namespace WindowsTranslation.Core.Services;

public static partial class EnglishPhonetics
{
    private static readonly Lazy<Dictionary<string, string>> Lexicon = new(LoadLexicon);

    [GeneratedRegex("[A-Za-z]+(?:['’][A-Za-z]+)*")]
    private static partial Regex WordPattern();

    public static IReadOnlyList<string> Lookup(string text)
    {
        var words = WordPattern().Matches(text);
        var entries = new List<string>();
        foreach (Match word in words)
        {
            if (Lexicon.Value.TryGetValue(word.Value.Replace('’', '\''), out var ipa))
                entries.Add(words.Count == 1 ? ipa : $"{word.Value} {ipa}");
        }
        return entries;
    }

    private static Dictionary<string, string> LoadLexicon()
    {
        using var data = typeof(EnglishPhonetics).Assembly.GetManifestResourceStream("Pronunciation.en_US.gz")
            ?? throw new FileNotFoundException("未找到英语音标词典。");
        using var gzip = new GZipStream(data, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        var words = new Dictionary<string, string>(126000, StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } line)
        {
            var tab = line.IndexOf('\t');
            if (tab > 0) words[line[..tab]] = line[(tab + 1)..];
        }
        return words;
    }
}
