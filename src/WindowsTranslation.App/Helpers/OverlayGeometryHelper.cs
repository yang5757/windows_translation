using System.Windows;
using System.Windows.Media;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.App.Helpers;

public static class OverlayGeometryHelper
{
    public static Rect ToCanvasDipRect(
        PixelRect blockBounds,
        int imageWidth,
        int imageHeight,
        double canvasWidth,
        double canvasHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || canvasWidth <= 0 || canvasHeight <= 0)
        {
            return Rect.Empty;
        }

        var scaleX = canvasWidth / imageWidth;
        var scaleY = canvasHeight / imageHeight;

        var x = Math.Clamp(blockBounds.X * scaleX, 0, Math.Max(0, canvasWidth - 4));
        var y = Math.Clamp(blockBounds.Y * scaleY, 0, Math.Max(0, canvasHeight - 4));
        var w = Math.Max(16, Math.Min(blockBounds.Width * scaleX, canvasWidth - x));
        var h = Math.Max(16, Math.Min(blockBounds.Height * scaleY, canvasHeight - y));

        return new Rect(x, y, w, h);
    }

    public static double EstimateFittedFontSize(
        string text,
        double boxWidthDip,
        double boxHeightDip,
        double estimatedFontSizePx,
        double dpiScaleY,
        DocumentBlockKind kind)
    {
        var sy = dpiScaleY > 0 ? dpiScaleY : 1.0;
        var baseFont = estimatedFontSizePx > 0 ? estimatedFontSizePx / sy : 13.5;
        var minFont = kind == DocumentBlockKind.UiLabel ? 9.5 : 10.5;
        var maxFont = kind == DocumentBlockKind.Heading ? 30.0 : 22.0;
        var target = Math.Clamp(baseFont, minFont, maxFont);

        if (string.IsNullOrWhiteSpace(text) || boxWidthDip <= 8 || boxHeightDip <= 8)
        {
            return target;
        }

        var usableW = Math.Max(12, boxWidthDip - 8);
        var usableH = Math.Max(12, boxHeightDip - 4);
        var effectiveChars = EstimateVisualCharUnits(text);

        while (target > minFont)
        {
            var charsPerLine = Math.Max(1.0, usableW / (target * 0.96));
            var estimatedLines = Math.Ceiling(effectiveChars / charsPerLine);
            var explicitBreaks = text.Count(c => c == '\n');
            estimatedLines = Math.Max(estimatedLines, explicitBreaks + 1);
            var requiredHeight = estimatedLines * (target * 1.28);

            if (requiredHeight <= usableH * 1.15)
            {
                break;
            }

            target = Math.Max(minFont, target - 0.8);
        }

        return Math.Round(target, 1);
    }

    public static System.Windows.Media.Color ToWpfColor(ColorRgb rgb, byte alpha = 255) =>
        System.Windows.Media.Color.FromArgb(alpha, rgb.R, rgb.G, rgb.B);

    public static ColorRgb EnsureReadableForeground(ColorRgb background, ColorRgb foreground)
    {
        var bgLum = background.Luminance;
        var fgLum = foreground.Luminance;
        var lighter = Math.Max(bgLum, fgLum) + 0.05;
        var darker = Math.Min(bgLum, fgLum) + 0.05;
        var ratio = lighter / darker;

        return ratio >= 4.2 ? foreground : background.ContrastForeground();
    }

    private static double EstimateVisualCharUnits(string text)
    {
        double units = 0;
        foreach (var ch in text)
        {
            if (ch == '\r' || ch == '\n')
            {
                continue;
            }

            units += ch > 127 ? 1.05 : 0.56;
        }

        return Math.Max(1.0, units);
    }
}
