using System.Text;
using System.Text.RegularExpressions;
using SkiaSharp;
using WindowsTranslation.Capture.Ocr;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.Capture.Layout;

public sealed partial class SkiaLayoutAnalyzer : ILayoutAnalyzer
{
    private const int MinImageRegionWidth = 80;
    private const int MinImageRegionHeight = 60;
    private const long MinImageRegionArea = 6400;
    private const int MaxImageRegions = 8;

    [GeneratedRegex(@"^(?:[•●◦▪▸■·]s*|[-*—]s+)(.+)$")]
    private static partial Regex BulletPrefixRegex();

    [GeneratedRegex(@"^(?:d{1,3}[.)、]s+|(d{1,3})s*|[①-⑳]s*|[a-zA-Z][.)]s+)(.+)$")]
    private static partial Regex NumberedListRegex();

    private sealed record NormalizedLine(string Text, PixelRect Bounds, float Confidence);

    private sealed class BlockCandidate
    {
        public List<NormalizedLine> Lines { get; } = [];
        public PixelRect Bounds { get; set; }
        public int ColumnGroupId { get; set; }
        public double AverageLineHeight => Lines.Count == 0 ? 16.0 : Lines.Average(l => (double)l.Bounds.Height);
    }

    public async Task<(OcrResult Ocr, LayoutDocument Layout)> RecognizeAndAnalyzeAsync(
        IOcrEngine engine, CaptureResult capture, Action onAnalyzing, CancellationToken ct = default)
    {
        using var frame = new SkiaOcrFrame(capture.PngBytes);
        var ocr = await frame.RecognizeAsync(engine, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        onAnalyzing();
        return (ocr, AnalyzeBitmap(frame.Bitmap, capture.PixelWidth, capture.PixelHeight, ocr));
    }

    public LayoutDocument Analyze(byte[] pngBytes, int width, int height, OcrResult ocrResult)
    {
        ArgumentNullException.ThrowIfNull(ocrResult);

        using var bitmap = pngBytes is { Length: > 0 } ? SKBitmap.Decode(pngBytes) : null;
        return AnalyzeBitmap(bitmap, width, height, ocrResult);
    }

    private static LayoutDocument AnalyzeBitmap(SKBitmap? bitmap, int width, int height, OcrResult ocrResult)
    {
        var imgWidth = width > 0 ? width : bitmap?.Width ?? 0;
        var imgHeight = height > 0 ? height : bitmap?.Height ?? 0;

        if (imgWidth <= 0 || imgHeight <= 0)
        {
            return new LayoutDocument(
                Blocks: [],
                ImageWidth: Math.Max(0, imgWidth),
                ImageHeight: Math.Max(0, imgHeight),
                PageBackgroundColor: ColorRgb.White,
                PageForegroundColor: ColorRgb.Black,
                IsDarkTheme: false,
                RecommendBilingualReader: false);
        }

        var normalizedLines = NormalizeOcrLines(ocrResult.Lines, imgWidth, imgHeight);
        var pageBg = bitmap is not null
            ? EstimatePageBackgroundColor(bitmap, normalizedLines)
            : ColorRgb.White;
        var pageFg = pageBg.ContrastForeground();
        var isDarkTheme = pageBg.IsDark;

        var medianLineHeight = ComputeMedianLineHeight(normalizedLines);
        var (orderedColumns, hasMultiColumn) = SegmentColumnsWithReadingOrder(normalizedLines, imgWidth, medianLineHeight);

        var textCandidates = new List<BlockCandidate>();
        for (var colIdx = 0; colIdx < orderedColumns.Count; colIdx++)
        {
            var mergedLines = MergeSameRowFragments(orderedColumns[colIdx], medianLineHeight);
            var colBlocks = GroupLinesIntoParagraphBlocks(mergedLines, medianLineHeight, colIdx);
            textCandidates.AddRange(colBlocks);
        }

        var medianFontSize = textCandidates.Count > 0
            ? ComputeMedian(textCandidates.Select(c => EstimateFontSizePx(c.AverageLineHeight)))
            : 15.0;

        var textBlocks = new List<DocumentBlock>(textCandidates.Count);
        for (var i = 0; i < textCandidates.Count; i++)
        {
            var candidate = textCandidates[i];
            var rawText = JoinBlockLines(candidate.Lines);
            var (blockBg, blockFg, inkRatio) = bitmap is not null
                ? SampleBlockColors(bitmap, candidate.Bounds, pageBg)
                : (pageBg, pageFg, 0.0);

            var fontSize = EstimateFontSizePx(candidate.AverageLineHeight);
            var (kind, cleanedText) = ClassifyBlock(candidate, rawText, fontSize, medianFontSize, blockBg, pageBg, imgWidth);
            var isBold = kind == DocumentBlockKind.Heading || (inkRatio >= 0.24 && candidate.Lines.Count <= 5);

            textBlocks.Add(new DocumentBlock(
                Id: $"blk-{i + 1:D3}",
                Kind: kind,
                Bounds: candidate.Bounds,
                SourceText: cleanedText,
                CroppedImagePng: null,
                BackgroundColor: blockBg,
                ForegroundColor: blockFg,
                EstimatedFontSizePx: Math.Round(fontSize, 1),
                IsBold: isBold,
                ReadingOrder: i));
        }

        var imageRegions = bitmap is not null
            ? DetectImageRegions(bitmap, textBlocks, pageBg, pageFg)
            : [];

        var finalBlocks = MergeTextAndImageReadingOrder(textBlocks, imageRegions, imgWidth);
        var recommendReader = ShouldRecommendBilingualReader(finalBlocks, hasMultiColumn);

        return new LayoutDocument(
            Blocks: finalBlocks,
            ImageWidth: imgWidth,
            ImageHeight: imgHeight,
            PageBackgroundColor: pageBg,
            PageForegroundColor: pageFg,
            IsDarkTheme: isDarkTheme,
            RecommendBilingualReader: recommendReader);
    }

    private static List<NormalizedLine> NormalizeOcrLines(
        IReadOnlyList<OcrLine> rawLines,
        int imgWidth,
        int imgHeight)
    {
        var result = new List<NormalizedLine>(rawLines.Count);
        foreach (var line in rawLines)
        {
            if (string.IsNullOrWhiteSpace(line.Text))
            {
                continue;
            }

            var clamped = line.Bounds.ClampTo(imgWidth, imgHeight);
            if (clamped.IsEmpty)
            {
                continue;
            }

            result.Add(new NormalizedLine(line.Text.Trim(), clamped, line.Confidence));
        }

        return result;
    }

    private static double ComputeMedianLineHeight(List<NormalizedLine> lines)
    {
        if (lines.Count == 0)
        {
            return 18.0;
        }

        return Math.Max(10.0, ComputeMedian(lines.Select(l => (double)l.Bounds.Height)));
    }

    private static double ComputeMedian(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        if (sorted.Count == 0)
        {
            return 0;
        }

        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1
            ? sorted[mid]
            : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    private static (List<List<NormalizedLine>> Columns, bool HasMultiColumn) SegmentColumnsWithReadingOrder(
        List<NormalizedLine> lines,
        int imgWidth,
        double medianLineHeight)
    {
        if (lines.Count == 0)
        {
            return ([], false);
        }

        var groups = new List<List<NormalizedLine>>();
        var multiColumnDetected = false;
        SplitRegionRecursive(lines, imgWidth, medianLineHeight, groups, ref multiColumnDetected, depth: 0);
        return (groups, multiColumnDetected);
    }

    private static void SplitRegionRecursive(
        List<NormalizedLine> regionLines,
        int imgWidth,
        double medianLineHeight,
        List<List<NormalizedLine>> output,
        ref bool multiColumnDetected,
        int depth)
    {
        if (regionLines.Count == 0)
        {
            return;
        }

        if (depth >= 6 || regionLines.Count < 4)
        {
            output.Add(regionLines);
            return;
        }

        // 1. Try finding a clean vertical gutter (true multi-column split).
        var minGutterWidth = Math.Max(22, (int)Math.Round(medianLineHeight * 1.25));
        if (TryFindBestVerticalGutter(regionLines, minGutterWidth, out var gutterX))
        {
            var left = regionLines.Where(l => l.Bounds.Right <= gutterX).ToList();
            var right = regionLines.Where(l => l.Bounds.X >= gutterX).ToList();
            if (left.Count >= 2 && right.Count >= 2)
            {
                multiColumnDetected = true;
                SplitRegionRecursive(left, imgWidth, medianLineHeight, output, ref multiColumnDetected, depth + 1);
                SplitRegionRecursive(right, imgWidth, medianLineHeight, output, ref multiColumnDetected, depth + 1);
                return;
            }
        }

        // 2. If full-width spanning bands (e.g. top header / bottom footer) mask a multi-column body,
        //    partition into spanning and non-spanning vertical segments and recurse on each segment.
        var sortedByY = regionLines.OrderBy(l => l.Bounds.Y).ThenBy(l => l.Bounds.X).ToList();
        if (TryPartitionAroundSpanningBands(sortedByY, minGutterWidth, out var segments))
        {
            foreach (var segment in segments)
            {
                SplitRegionRecursive(segment, imgWidth, medianLineHeight, output, ref multiColumnDetected, depth + 1);
            }

            return;
        }

        output.Add(sortedByY);
    }

    private static bool TryFindBestVerticalGutter(
        List<NormalizedLine> lines,
        int minGutterWidth,
        out int gutterCenterX)
    {
        gutterCenterX = 0;
        var minX = lines.Min(l => l.Bounds.X);
        var maxX = lines.Max(l => l.Bounds.Right);
        var span = maxX - minX;
        if (span < minGutterWidth * 3)
        {
            return false;
        }

        var occupied = new bool[span];
        foreach (var line in lines)
        {
            var start = Math.Clamp(line.Bounds.X - minX, 0, span);
            var end = Math.Clamp(line.Bounds.Right - minX, start, span);
            for (var x = start; x < end; x++)
            {
                occupied[x] = true;
            }
        }

        var bestWidth = 0;
        var bestCenter = -1;
        var gapStart = -1;

        for (var x = 0; x <= span; x++)
        {
            var isFree = x < span && !occupied[x];
            if (isFree)
            {
                if (gapStart < 0)
                {
                    gapStart = x;
                }
            }
            else if (gapStart >= 0)
            {
                var gapWidth = x - gapStart;
                if (gapWidth >= minGutterWidth)
                {
                    var candidateX = minX + gapStart + gapWidth / 2;
                    var leftLines = lines.Where(l => l.Bounds.Right <= candidateX).ToList();
                    var rightLines = lines.Where(l => l.Bounds.X >= candidateX).ToList();
                    if (leftLines.Count >= 2
                        && rightLines.Count >= 2
                        && CountDistinctVerticalRows(leftLines) >= 2
                        && CountDistinctVerticalRows(rightLines) >= 2
                        && gapWidth > bestWidth)
                    {
                        bestWidth = gapWidth;
                        bestCenter = candidateX;
                    }
                }

                gapStart = -1;
            }
        }

        if (bestCenter > 0)
        {
            gutterCenterX = bestCenter;
            return true;
        }

        return false;
    }

    private static int CountDistinctVerticalRows(List<NormalizedLine> columnLines)
    {
        if (columnLines.Count == 0) return 0;
        var sorted = columnLines.OrderBy(l => l.Bounds.Y).ToList();
        var rows = 1;
        var rowBottom = sorted[0].Bounds.Bottom;
        for (var i = 1; i < sorted.Count; i++)
        {
            if (sorted[i].Bounds.Y >= rowBottom - Math.Max(2, sorted[i].Bounds.Height * 0.25))
            {
                rows++;
                rowBottom = sorted[i].Bounds.Bottom;
            }
            else if (sorted[i].Bounds.Bottom > rowBottom)
            {
                rowBottom = sorted[i].Bounds.Bottom;
            }
        }

        return rows;
    }

    private static bool TryPartitionAroundSpanningBands(
        List<NormalizedLine> sortedByY,
        int minGutterWidth,
        out List<List<NormalizedLine>> segments)
    {
        segments = [];
        if (sortedByY.Count < 5)
        {
            return false;
        }

        var regionMinX = sortedByY.Min(l => l.Bounds.X);
        var regionMaxX = sortedByY.Max(l => l.Bounds.Right);
        var regionSpanX = regionMaxX - regionMinX;
        if (regionSpanX < minGutterWidth * 3)
        {
            return false;
        }

        // Group lines into atomic horizontal strips whose vertical projections overlap.
        var strips = new List<List<NormalizedLine>>();
        var currentStrip = new List<NormalizedLine> { sortedByY[0] };
        var stripBottom = sortedByY[0].Bounds.Bottom;

        for (var i = 1; i < sortedByY.Count; i++)
        {
            var line = sortedByY[i];
            if (line.Bounds.Y < stripBottom)
            {
                currentStrip.Add(line);
                if (line.Bounds.Bottom > stripBottom)
                {
                    stripBottom = line.Bounds.Bottom;
                }
            }
            else
            {
                strips.Add(currentStrip);
                currentStrip = [line];
                stripBottom = line.Bounds.Bottom;
            }
        }

        strips.Add(currentStrip);
        if (strips.Count < 2)
        {
            return false;
        }

        // A strip is "spanning" if any line in it stretches across > 60% of the region width.
        var isSpanning = strips
            .Select(s => s.Any(l => l.Bounds.Width >= regionSpanX * 0.60))
            .ToArray();

        if (!isSpanning.Any(s => s) || isSpanning.All(s => s))
        {
            return false;
        }

        // Merge consecutive strips of the same spanning kind so multi-line paragraphs stay together.
        var candidateSegments = new List<(List<NormalizedLine> Lines, bool Spanning)>();
        for (var i = 0; i < strips.Count; i++)
        {
            if (candidateSegments.Count > 0 && candidateSegments[^1].Spanning == isSpanning[i])
            {
                candidateSegments[^1].Lines.AddRange(strips[i]);
            }
            else
            {
                candidateSegments.Add(([.. strips[i]], isSpanning[i]));
            }
        }

        // Only commit the partition if at least one non-spanning segment actually reveals a vertical gutter.
        var revealsColumns = candidateSegments.Any(seg =>
            !seg.Spanning && seg.Lines.Count >= 4 && TryFindBestVerticalGutter(seg.Lines, minGutterWidth, out _));

        if (!revealsColumns)
        {
            return false;
        }

        segments = candidateSegments.Select(s => s.Lines).ToList();
        return segments.Count > 1;
    }

    private static List<NormalizedLine> MergeSameRowFragments(List<NormalizedLine> lines, double medianLineHeight)
    {
        if (lines.Count <= 1)
        {
            return lines;
        }

        var sorted = lines.OrderBy(l => l.Bounds.Y).ThenBy(l => l.Bounds.X).ToList();
        var rows = new List<List<NormalizedLine>>();

        foreach (var line in sorted)
        {
            List<NormalizedLine>? targetRow = null;
            foreach (var row in rows)
            {
                var anchor = row[0];
                var overlapY = Math.Min(anchor.Bounds.Bottom, line.Bounds.Bottom) - Math.Max(anchor.Bounds.Y, line.Bounds.Y);
                var minH = Math.Min(anchor.Bounds.Height, line.Bounds.Height);
                if (minH > 0 && (double)overlapY / minH >= 0.55)
                {
                    targetRow = row;
                    break;
                }
            }

            if (targetRow is not null)
            {
                targetRow.Add(line);
            }
            else
            {
                rows.Add([line]);
            }
        }

        var merged = new List<NormalizedLine>(sorted.Count);
        var maxInlineGap = Math.Max(medianLineHeight * 1.8, 28.0);

        foreach (var row in rows)
        {
            row.Sort(static (a, b) => a.Bounds.X.CompareTo(b.Bounds.X));
            var current = row[0];

            for (var i = 1; i < row.Count; i++)
            {
                var next = row[i];
                var gapX = next.Bounds.X - current.Bounds.Right;
                var hRatio = (double)Math.Max(current.Bounds.Height, next.Bounds.Height)
                    / Math.Max(1, Math.Min(current.Bounds.Height, next.Bounds.Height));

                if (gapX >= -Math.Min(current.Bounds.Height, next.Bounds.Height) * 0.4
                    && gapX <= maxInlineGap
                    && hRatio <= 1.35)
                {
                    var joinedText = JoinTextSegments(current.Text, next.Text);
                    var unionBounds = current.Bounds.Union(next.Bounds);
                    var avgConf = (current.Confidence + next.Confidence) / 2f;
                    current = new NormalizedLine(joinedText, unionBounds, avgConf);
                }
                else
                {
                    merged.Add(current);
                    current = next;
                }
            }

            merged.Add(current);
        }

        merged.Sort(static (a, b) =>
        {
            var yDiff = a.Bounds.Y.CompareTo(b.Bounds.Y);
            return yDiff != 0 ? yDiff : a.Bounds.X.CompareTo(b.Bounds.X);
        });

        return merged;
    }

    private static List<BlockCandidate> GroupLinesIntoParagraphBlocks(
        List<NormalizedLine> lines,
        double medianLineHeight,
        int columnGroupId)
    {
        if (lines.Count == 0)
        {
            return [];
        }

        var typicalLineGap = EstimateTypicalIntraParagraphGap(lines, medianLineHeight);
        var blocks = new List<BlockCandidate>();
        BlockCandidate? current = null;

        foreach (var line in lines)
        {
            if (current is null)
            {
                current = CreateCandidate(line, columnGroupId);
                continue;
            }

            if (ShouldMergeIntoBlock(current, line, medianLineHeight, typicalLineGap))
            {
                current.Lines.Add(line);
                current.Bounds = current.Bounds.Union(line.Bounds);
            }
            else
            {
                blocks.Add(current);
                current = CreateCandidate(line, columnGroupId);
            }
        }

        if (current is not null)
        {
            blocks.Add(current);
        }

        return blocks;
    }

    private static BlockCandidate CreateCandidate(NormalizedLine line, int columnGroupId)
    {
        var candidate = new BlockCandidate
        {
            Bounds = line.Bounds,
            ColumnGroupId = columnGroupId
        };
        candidate.Lines.Add(line);
        return candidate;
    }

    private static double EstimateTypicalIntraParagraphGap(List<NormalizedLine> lines, double medianLineHeight)
    {
        if (lines.Count < 2)
        {
            return Math.Max(2.0, medianLineHeight * 0.25);
        }

        var candidateGaps = new List<double>();
        for (var i = 1; i < lines.Count; i++)
        {
            var prev = lines[i - 1];
            var next = lines[i];
            var gap = next.Bounds.Y - prev.Bounds.Bottom;
            if (gap < 0 || gap > medianLineHeight * 1.15)
            {
                continue;
            }

            var hRatio = (double)Math.Max(prev.Bounds.Height, next.Bounds.Height)
                / Math.Max(1, Math.Min(prev.Bounds.Height, next.Bounds.Height));
            if (hRatio > 1.45)
            {
                continue;
            }

            var overlapX = Math.Min(prev.Bounds.Right, next.Bounds.Right) - Math.Max(prev.Bounds.X, next.Bounds.X);
            if (overlapX > 0)
            {
                candidateGaps.Add(gap);
            }
        }

        if (candidateGaps.Count == 0)
        {
            return Math.Max(2.0, medianLineHeight * 0.25);
        }

        candidateGaps.Sort();
        var p35Index = Math.Clamp((int)Math.Floor((candidateGaps.Count - 1) * 0.35), 0, candidateGaps.Count - 1);
        return candidateGaps[p35Index];
    }

    private static bool ShouldMergeIntoBlock(
        BlockCandidate current,
        NormalizedLine next,
        double medianLineHeight,
        double typicalLineGap)
    {
        var prev = current.Lines[^1];

        // A new bullet or numbered list item starts a new block.
        if (IsListLine(next.Text))
        {
            return false;
        }

        var verticalGap = next.Bounds.Y - prev.Bounds.Bottom;
        var refHeight = Math.Max(prev.Bounds.Height, next.Bounds.Height);
        var adaptiveCap = Math.Max(typicalLineGap * 1.58 + 4.0, Math.Max(refHeight, medianLineHeight) * 0.62);
        var maxParagraphGap = Math.Clamp(adaptiveCap, medianLineHeight * 0.50, medianLineHeight * 1.05);
        if (verticalGap < -Math.Min(prev.Bounds.Height, next.Bounds.Height) * 0.35
            || verticalGap > maxParagraphGap)
        {
            return false;
        }

        // Only break on a sentence terminator when the previous line is genuinely short (classic paragraph ending)
        // AND the gap exceeds the typical intra-paragraph spacing.
        if (current.Bounds.Width >= 140
            && prev.Bounds.Width <= current.Bounds.Width * 0.62
            && verticalGap >= Math.Max(4, typicalLineGap * 1.30 + 2.0)
            && EndsWithSentenceTerminator(prev.Text))
        {
            return false;
        }

        var heightRatio = (double)Math.Max(prev.Bounds.Height, next.Bounds.Height)
            / Math.Max(1, Math.Min(prev.Bounds.Height, next.Bounds.Height));
        if (heightRatio > 1.48)
        {
            return false;
        }

        // Do not merge a large heading line with body text or another separate heading if gap is noticeable.
        var prevIsLargeHeading = prev.Bounds.Height >= medianLineHeight * 1.32;
        var nextIsLargeHeading = next.Bounds.Height >= medianLineHeight * 1.32;
        if (prevIsLargeHeading != nextIsLargeHeading)
        {
            return false;
        }

        var leftDiff = Math.Abs(next.Bounds.X - current.Bounds.X);
        var prevLeftDiff = Math.Abs(next.Bounds.X - prev.Bounds.X);
        var overlapX = Math.Min(current.Bounds.Right, next.Bounds.Right) - Math.Max(current.Bounds.X, next.Bounds.X);
        var minWidth = Math.Min(current.Bounds.Width, next.Bounds.Width);
        var overlapRatio = minWidth > 0 ? (double)overlapX / minWidth : 0.0;

        // Support Chinese 2-em first-line indentation (line 0 starts right of line 1 while right edges align).
        var isFirstLineIndent = current.Lines.Count == 1
            && prev.Bounds.X > next.Bounds.X
            && (prev.Bounds.X - next.Bounds.X) <= Math.Max(medianLineHeight * 3.5, 64.0)
            && Math.Abs(prev.Bounds.Right - next.Bounds.Right) <= Math.Max(medianLineHeight * 2.8, 56.0);

        var maxIndent = Math.Max(medianLineHeight * 2.5, 48.0);
        var aligned = isFirstLineIndent || leftDiff <= maxIndent || prevLeftDiff <= maxIndent || overlapRatio >= 0.45;
        if (!aligned)
        {
            return false;
        }

        // Avoid merging two short side-by-side/stacked button labels if they don't overlap much horizontally.
        if (current.Lines.Count == 1
            && prev.Text.Length <= 20
            && next.Text.Length <= 20
            && verticalGap > refHeight * 0.55
            && !EndsWithContinuationPunctuation(prev.Text))
        {
            return false;
        }

        return true;
    }

    private static bool EndsWithSentenceTerminator(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var last = text.TrimEnd()[^1];
        return last is '.' or '!' or '?' or ':' or '。' or '！' or '？' or '：';
    }

    private static bool EndsWithContinuationPunctuation(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var last = text.TrimEnd()[^1];
        return last is ',' or ';' or ':' or '-' or '，' or '、' or '：';
    }

    private static string JoinBlockLines(List<NormalizedLine> lines)
    {
        if (lines.Count == 0)
        {
            return string.Empty;
        }

        var result = lines[0].Text;
        for (var i = 1; i < lines.Count; i++)
        {
            result = JoinTextSegments(result, lines[i].Text);
        }

        return result.Trim();
    }

    private static string JoinTextSegments(string left, string right)
    {
        var a = left.TrimEnd();
        var b = right.TrimStart();
        if (a.Length == 0) return b;
        if (b.Length == 0) return a;

        // Rejoin hyphenated English line wraps: "transla-" + "tion" -> "translation"
        if (a.EndsWith('-') && a.Length >= 2 && char.IsLetter(a[^2]) && char.IsLower(b[0]))
        {
            return a[..^1] + b;
        }

        if (IsCjk(a[^1]) && IsCjk(b[0]))
        {
            return a + b;
        }

        return $"{a} {b}";
    }

    private static (DocumentBlockKind Kind, string CleanedText) ClassifyBlock(
        BlockCandidate candidate,
        string text,
        double fontSizePx,
        double medianFontSizePx,
        ColorRgb blockBg,
        ColorRgb pageBg,
        int imgWidth)
    {
        var bulletMatch = BulletPrefixRegex().Match(text);
        if (bulletMatch.Success)
        {
            return (DocumentBlockKind.ListItem, bulletMatch.Groups[1].Value.Trim());
        }

        if (NumberedListRegex().IsMatch(text))
        {
            return (DocumentBlockKind.ListItem, text.Trim());
        }

        var isLargeFont = medianFontSizePx > 0 && fontSizePx >= medianFontSizePx * 1.24;
        var isConciseHeading = candidate.Lines.Count <= 2
            && text.Length <= 140
            && !text.EndsWith(',')
            && !text.EndsWith(';')
            && !text.EndsWith('，');

        if ((isLargeFont && isConciseHeading)
            || (fontSizePx >= 20.0 && candidate.Lines.Count == 1 && text.Length <= 80 && !text.EndsWith('.')))
        {
            return (DocumentBlockKind.Heading, text.Trim());
        }

        var wordCount = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        var hasDistinctBg = ColorDistance(blockBg, pageBg) >= 24.0;
        var isCompactWidth = candidate.Bounds.Width <= imgWidth * 0.35;

        if (candidate.Lines.Count == 1
            && text.Length <= 32
            && wordCount <= 4
            && !text.EndsWith('.')
            && !text.EndsWith('。')
            && (hasDistinctBg || isCompactWidth))
        {
            return (DocumentBlockKind.UiLabel, text.Trim());
        }

        return (DocumentBlockKind.Paragraph, text.Trim());
    }

    private static bool IsListLine(string text) =>
        BulletPrefixRegex().IsMatch(text) || NumberedListRegex().IsMatch(text);

    private static double EstimateFontSizePx(double lineHeightPx) =>
        Math.Clamp(lineHeightPx * 0.78, 10.0, 96.0);

    private static ColorRgb EstimatePageBackgroundColor(SKBitmap bitmap, List<NormalizedLine> ocrLines)
    {
        var buckets = new Dictionary<int, (int Count, long SumR, long SumG, long SumB)>();
        var stepX = Math.Max(1, bitmap.Width / 32);
        var stepY = Math.Max(1, bitmap.Height / 32);

        for (var y = 0; y < bitmap.Height; y += stepY)
        {
            for (var x = 0; x < bitmap.Width; x += stepX)
            {
                if (IsPointInsideAnyRect(x, y, ocrLines))
                {
                    continue;
                }

                var c = bitmap.GetPixel(x, y);
                AddColorBucket(buckets, c.Red, c.Green, c.Blue);
            }
        }

        // Fallback if text covered nearly every sampled point.
        if (buckets.Count == 0)
        {
            for (var y = 0; y < bitmap.Height; y += stepY)
            {
                for (var x = 0; x < bitmap.Width; x += stepX)
                {
                    var c = bitmap.GetPixel(x, y);
                    AddColorBucket(buckets, c.Red, c.Green, c.Blue);
                }
            }
        }

        return PickDominantBucketColor(buckets, ColorRgb.White);
    }

    private static (ColorRgb Background, ColorRgb Foreground, double InkRatio) SampleBlockColors(
        SKBitmap bitmap,
        PixelRect bounds,
        ColorRgb pageBg)
    {
        var clamped = bounds.ClampTo(bitmap.Width, bitmap.Height);
        if (clamped.IsEmpty)
        {
            return (pageBg, pageBg.ContrastForeground(), 0.0);
        }

        // 1. Sample 3px halo around the block to capture its immediate background.
        var bgBuckets = new Dictionary<int, (int Count, long SumR, long SumG, long SumB)>();
        var haloLeft = Math.Max(0, clamped.X - 3);
        var haloTop = Math.Max(0, clamped.Y - 3);
        var haloRight = Math.Min(bitmap.Width - 1, clamped.Right + 2);
        var haloBottom = Math.Min(bitmap.Height - 1, clamped.Bottom + 2);
        var xStepHalo = Math.Max(1, (haloRight - haloLeft) / 24);
        var yStepHalo = Math.Max(1, (haloBottom - haloTop) / 12);

        for (var x = haloLeft; x <= haloRight; x += xStepHalo)
        {
            var topC = bitmap.GetPixel(x, haloTop);
            AddColorBucket(bgBuckets, topC.Red, topC.Green, topC.Blue);
            var botC = bitmap.GetPixel(x, haloBottom);
            AddColorBucket(bgBuckets, botC.Red, botC.Green, botC.Blue);
        }

        for (var y = haloTop; y <= haloBottom; y += yStepHalo)
        {
            var leftC = bitmap.GetPixel(haloLeft, y);
            AddColorBucket(bgBuckets, leftC.Red, leftC.Green, leftC.Blue);
            var rightC = bitmap.GetPixel(haloRight, y);
            AddColorBucket(bgBuckets, rightC.Red, rightC.Green, rightC.Blue);
        }

        var bg = PickDominantBucketColor(bgBuckets, pageBg);

        // 2. Sample interior pixels contrasting with bg to estimate foreground ink color and stroke density.
        var stepX = Math.Max(1, clamped.Width / 48);
        var stepY = Math.Max(1, clamped.Height / 24);
        var totalSamples = 0;
        var inkSamples = 0;
        var fgBuckets = new Dictionary<int, (int Count, long SumR, long SumG, long SumB)>();

        for (var y = clamped.Y; y < clamped.Bottom; y += stepY)
        {
            for (var x = clamped.X; x < clamped.Right; x += stepX)
            {
                var c = bitmap.GetPixel(x, y);
                totalSamples++;

                var rgb = new ColorRgb(c.Red, c.Green, c.Blue);
                if (ColorDistance(rgb, bg) >= 42.0)
                {
                    inkSamples++;
                    AddColorBucket(fgBuckets, c.Red, c.Green, c.Blue);
                }
            }
        }

        var fg = fgBuckets.Count > 0
            ? PickDominantBucketColor(fgBuckets, bg.ContrastForeground())
            : bg.ContrastForeground();

        // Guarantee minimum readability if sampled ink color is too close to background.
        if (Math.Abs(fg.Luminance - bg.Luminance) < 0.25)
        {
            fg = bg.ContrastForeground();
        }

        var inkRatio = totalSamples > 0 ? (double)inkSamples / totalSamples : 0.0;
        return (bg, fg, inkRatio);
    }

    private static List<DocumentBlock> DetectImageRegions(
        SKBitmap bitmap,
        List<DocumentBlock> textBlocks,
        ColorRgb pageBg,
        ColorRgb pageFg)
    {
        if (bitmap.Width < MinImageRegionWidth || bitmap.Height < MinImageRegionHeight)
        {
            return [];
        }

        var cellSize = Math.Clamp(Math.Max(bitmap.Width, bitmap.Height) / 80, 12, 24);
        var gridW = Math.Max(1, (bitmap.Width + cellSize - 1) / cellSize);
        var gridH = Math.Max(1, (bitmap.Height + cellSize - 1) / cellSize);

        var textMask = new bool[gridW, gridH];
        foreach (var tb in textBlocks)
        {
            var pad = 4;
            var gx1 = Math.Clamp((tb.Bounds.X - pad) / cellSize, 0, gridW - 1);
            var gy1 = Math.Clamp((tb.Bounds.Y - pad) / cellSize, 0, gridH - 1);
            var gx2 = Math.Clamp((tb.Bounds.Right + pad) / cellSize, 0, gridW - 1);
            var gy2 = Math.Clamp((tb.Bounds.Bottom + pad) / cellSize, 0, gridH - 1);
            for (var gy = gy1; gy <= gy2; gy++)
            {
                for (var gx = gx1; gx <= gx2; gx++)
                {
                    textMask[gx, gy] = true;
                }
            }
        }

        var active = new bool[gridW, gridH];
        var cellVariance = new double[gridW, gridH];

        for (var gy = 0; gy < gridH; gy++)
        {
            var y0 = gy * cellSize;
            var y1 = Math.Min(bitmap.Height, y0 + cellSize);
            for (var gx = 0; gx < gridW; gx++)
            {
                if (textMask[gx, gy])
                {
                    continue;
                }

                var x0 = gx * cellSize;
                var x1 = Math.Min(bitmap.Width, x0 + cellSize);
                var (diffFromBg, internalContrast) = AnalyzeCell(bitmap, x0, y0, x1, y1, pageBg);
                cellVariance[gx, gy] = internalContrast;

                // Visually active if distinct from page background OR has rich internal edges/texture.
                if (diffFromBg >= 30.0 || internalContrast >= 18.0)
                {
                    active[gx, gy] = true;
                }
            }
        }

        // Light 1-cell closing to bridge small interior background spots inside charts/photos.
        var closed = (bool[,])active.Clone();
        for (var gy = 1; gy < gridH - 1; gy++)
        {
            for (var gx = 1; gx < gridW - 1; gx++)
            {
                if (textMask[gx, gy] || active[gx, gy])
                {
                    continue;
                }

                var neighbors = (active[gx - 1, gy] ? 1 : 0)
                              + (active[gx + 1, gy] ? 1 : 0)
                              + (active[gx, gy - 1] ? 1 : 0)
                              + (active[gx, gy + 1] ? 1 : 0);
                if (neighbors >= 3)
                {
                    closed[gx, gy] = true;
                }
            }
        }

        var visited = new bool[gridW, gridH];
        var candidates = new List<(PixelRect Rect, double Score)>();
        var pageArea = (long)bitmap.Width * bitmap.Height;
        var queue = new Queue<(int X, int Y)>();

        for (var gy = 0; gy < gridH; gy++)
        {
            for (var gx = 0; gx < gridW; gx++)
            {
                if (!closed[gx, gy] || visited[gx, gy])
                {
                    continue;
                }

                visited[gx, gy] = true;
                queue.Enqueue((gx, gy));

                var minGx = gx;
                var maxGx = gx;
                var minGy = gy;
                var maxGy = gy;
                var cellCount = 0;
                var varianceSum = 0.0;

                while (queue.Count > 0)
                {
                    var (cx, cy) = queue.Dequeue();
                    cellCount++;
                    varianceSum += cellVariance[cx, cy];

                    if (cx < minGx) minGx = cx;
                    if (cx > maxGx) maxGx = cx;
                    if (cy < minGy) minGy = cy;
                    if (cy > maxGy) maxGy = cy;

                    TryEnqueue(cx - 1, cy);
                    TryEnqueue(cx + 1, cy);
                    TryEnqueue(cx, cy - 1);
                    TryEnqueue(cx, cy + 1);
                }

                void TryEnqueue(int nx, int ny)
                {
                    if (nx >= 0 && nx < gridW && ny >= 0 && ny < gridH && closed[nx, ny] && !visited[nx, ny])
                    {
                        visited[nx, ny] = true;
                        queue.Enqueue((nx, ny));
                    }
                }

                var rect = new PixelRect(
                    minGx * cellSize,
                    minGy * cellSize,
                    Math.Min(bitmap.Width, (maxGx + 1) * cellSize) - minGx * cellSize,
                    Math.Min(bitmap.Height, (maxGy + 1) * cellSize) - minGy * cellSize)
                    .ClampTo(bitmap.Width, bitmap.Height);

                if (rect.Width < MinImageRegionWidth
                    || rect.Height < MinImageRegionHeight
                    || rect.Area < MinImageRegionArea
                    || rect.Area > pageArea * 0.85)
                {
                    continue;
                }

                // Reject flat uniform UI panels / solid sidebars that have virtually no internal visual variation.
                var meanInternalContrast = varianceSum / Math.Max(1, cellCount);
                if (meanInternalContrast < 12.0)
                {
                    continue;
                }

                // Skip regions heavily covered by text blocks.
                long textOverlapArea = 0;
                foreach (var tb in textBlocks)
                {
                    textOverlapArea += rect.Intersect(tb.Bounds).Area;
                }

                if ((double)textOverlapArea / rect.Area > 0.40)
                {
                    continue;
                }

                candidates.Add((rect, rect.Area * meanInternalContrast));
            }
        }

        var selected = candidates
            .OrderByDescending(c => c.Score)
            .Take(MaxImageRegions)
            .OrderBy(c => c.Rect.Y)
            .ThenBy(c => c.Rect.X)
            .ToList();

        var results = new List<DocumentBlock>(selected.Count);
        for (var i = 0; i < selected.Count; i++)
        {
            var rect = selected[i].Rect;
            var croppedPng = CropBitmapToPng(bitmap, rect);
            if (croppedPng.Length == 0)
            {
                continue;
            }

            results.Add(new DocumentBlock(
                Id: $"img-{i + 1:D3}",
                Kind: DocumentBlockKind.ImageRegion,
                Bounds: rect,
                SourceText: string.Empty,
                CroppedImagePng: croppedPng,
                BackgroundColor: pageBg,
                ForegroundColor: pageFg,
                EstimatedFontSizePx: 0,
                IsBold: false,
                ReadingOrder: 0));
        }

        return results;
    }

    private static (double DiffFromBg, double InternalContrast) AnalyzeCell(
        SKBitmap bitmap,
        int x0,
        int y0,
        int x1,
        int y1,
        ColorRgb pageBg)
    {
        var w = x1 - x0;
        var h = y1 - y0;
        if (w <= 0 || h <= 0)
        {
            return (0, 0);
        }

        var stepX = Math.Max(1, w / 4);
        var stepY = Math.Max(1, h / 4);
        var count = 0;
        double sumR = 0, sumG = 0, sumB = 0;
        double sumDiffBg = 0;
        var minLuma = 255.0;
        var maxLuma = 0.0;

        for (var y = y0; y < y1; y += stepY)
        {
            for (var x = x0; x < x1; x += stepX)
            {
                var c = bitmap.GetPixel(x, y);
                sumR += c.Red;
                sumG += c.Green;
                sumB += c.Blue;
                sumDiffBg += ColorDistance(new ColorRgb(c.Red, c.Green, c.Blue), pageBg);
                var luma = 0.2126 * c.Red + 0.7152 * c.Green + 0.0722 * c.Blue;
                if (luma < minLuma) minLuma = luma;
                if (luma > maxLuma) maxLuma = luma;
                count++;
            }
        }

        if (count == 0)
        {
            return (0, 0);
        }

        return (sumDiffBg / count, maxLuma - minLuma);
    }

    private static byte[] CropBitmapToPng(SKBitmap bitmap, PixelRect rect)
    {
        var clamped = rect.ClampTo(bitmap.Width, bitmap.Height);
        if (clamped.IsEmpty)
        {
            return [];
        }

        var subset = new SKBitmap();
        if (!bitmap.ExtractSubset(subset, new SKRectI(clamped.X, clamped.Y, clamped.Right, clamped.Bottom)))
        {
            subset.Dispose();
            return [];
        }

        using (subset)
        using (var img = SKImage.FromBitmap(subset))
        using (var data = img.Encode(SKEncodedImageFormat.Png, 100))
        {
            return data.ToArray();
        }
    }

    private static List<DocumentBlock> MergeTextAndImageReadingOrder(
        List<DocumentBlock> textBlocks,
        List<DocumentBlock> imageRegions,
        int imgWidth)
    {
        if (imageRegions.Count == 0)
        {
            return textBlocks;
        }

        if (textBlocks.Count == 0)
        {
            return imageRegions
                .Select((img, idx) => img with { ReadingOrder = idx })
                .ToList();
        }

        // Preserve textBlocks' multi-column reading order and insert each ImageRegion immediately
        // after the last text block that sits above it (in the same horizontal region), or at the start.
        var combined = new List<DocumentBlock>(textBlocks);
        foreach (var img in imageRegions)
        {
            var insertIdx = combined.Count;
            for (var i = 0; i < combined.Count; i++)
            {
                var tb = combined[i];
                var overlapsHorizontally = img.Bounds.Right > tb.Bounds.X - imgWidth * 0.1
                    && img.Bounds.X < tb.Bounds.Right + imgWidth * 0.1;

                if (overlapsHorizontally && tb.Bounds.Y >= img.Bounds.Bottom)
                {
                    insertIdx = i;
                    break;
                }
            }

            combined.Insert(insertIdx, img);
        }

        for (var i = 0; i < combined.Count; i++)
        {
            combined[i] = combined[i] with { ReadingOrder = i };
        }

        return combined;
    }

    private static bool ShouldRecommendBilingualReader(List<DocumentBlock> blocks, bool hasMultiColumn)
    {
        var translatable = blocks.Where(b => b.IsTranslatable).ToList();
        if (translatable.Count == 0)
        {
            return false;
        }

        var totalChars = translatable.Sum(b => b.SourceText.Length);
        var paragraphCount = translatable.Count(b => b.Kind == DocumentBlockKind.Paragraph);
        var hasImages = blocks.Any(b => b.Kind == DocumentBlockKind.ImageRegion);

        if (totalChars >= 450 || paragraphCount >= 4)
        {
            return true;
        }

        if (translatable.Count >= 5 && (totalChars >= 280 || hasMultiColumn))
        {
            return true;
        }

        if (hasImages && translatable.Count >= 3 && totalChars >= 200)
        {
            return true;
        }

        return false;
    }

    private static bool IsPointInsideAnyRect(int x, int y, List<NormalizedLine> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var b = lines[i].Bounds;
            if (x >= b.X && x < b.Right && y >= b.Y && y < b.Bottom)
            {
                return true;
            }
        }

        return false;
    }

    private static void AddColorBucket(
        Dictionary<int, (int Count, long SumR, long SumG, long SumB)> buckets,
        byte r,
        byte g,
        byte b)
    {
        var key = ((r >> 4) << 8) | ((g >> 4) << 4) | (b >> 4);
        if (buckets.TryGetValue(key, out var existing))
        {
            buckets[key] = (existing.Count + 1, existing.SumR + r, existing.SumG + g, existing.SumB + b);
        }
        else
        {
            buckets[key] = (1, r, g, b);
        }
    }

    private static ColorRgb PickDominantBucketColor(
        Dictionary<int, (int Count, long SumR, long SumG, long SumB)> buckets,
        ColorRgb fallback)
    {
        if (buckets.Count == 0)
        {
            return fallback;
        }

        (int Count, long SumR, long SumG, long SumB) best = default;
        foreach (var entry in buckets.Values)
        {
            if (entry.Count > best.Count)
            {
                best = entry;
            }
        }

        if (best.Count == 0)
        {
            return fallback;
        }

        return new ColorRgb(
            (byte)Math.Clamp(best.SumR / best.Count, 0, 255),
            (byte)Math.Clamp(best.SumG / best.Count, 0, 255),
            (byte)Math.Clamp(best.SumB / best.Count, 0, 255));
    }

    private static double ColorDistance(ColorRgb a, ColorRgb b)
    {
        var dr = a.R - b.R;
        var dg = a.G - b.G;
        var db = a.B - b.B;
        return Math.Sqrt(dr * dr + dg * dg + db * db);
    }

    private static bool IsCjk(char ch) =>
        (ch >= '一' && ch <= '鿿')
        || (ch >= '㐀' && ch <= '䶿')
        || (ch >= '぀' && ch <= 'ヿ')
        || (ch >= '가' && ch <= '힯');
}
