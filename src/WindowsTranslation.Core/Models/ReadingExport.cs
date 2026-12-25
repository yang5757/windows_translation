namespace WindowsTranslation.Core.Models;

public static class ReadingExport
{
    public static string Format(TranslatedDocument document, bool translationOnly, bool markdown)
    {
        var paragraphs = new List<string>();
        foreach (var block in document.Blocks.OrderBy(b => b.Source.ReadingOrder))
        {
            if (!block.Source.IsTranslatable) continue;
            var source = block.Source.SourceText;
            var translation = block.ErrorMessage != null
                ? "［本段翻译失败］"
                : block.IsPending
                    ? "［翻译中］"
                    : block.TranslatedText;
            var heading = markdown && block.Source.Kind == DocumentBlockKind.Heading ? "## " : "";
            if (block.IsSkipped || source == translation)
                paragraphs.Add(heading + source);
            else if (translationOnly)
                paragraphs.Add(heading + translation);
            else
                paragraphs.Add(heading + source + Environment.NewLine + (markdown ? Environment.NewLine + "> " : "") + translation);
        }
        return string.Join(Environment.NewLine + Environment.NewLine, paragraphs);
    }
}
