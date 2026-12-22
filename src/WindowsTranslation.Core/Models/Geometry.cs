namespace WindowsTranslation.Core.Models;

public readonly record struct DpiScale(double ScaleX, double ScaleY)
{
    public static DpiScale Identity => new(1.0, 1.0);

    public static DpiScale FromDpi(uint dpiX, uint dpiY)
    {
        var sx = dpiX > 0 ? dpiX / 96.0 : 1.0;
        var sy = dpiY > 0 ? dpiY / 96.0 : 1.0;
        return new DpiScale(sx, sy);
    }
}

public readonly record struct DipRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public double CenterX => X + Width / 2.0;
    public double CenterY => Y + Height / 2.0;
    public long Area => IsEmpty ? 0 : (long)Width * Height;

    public DipRect ToDip(DpiScale dpi)
    {
        var sx = dpi.ScaleX > 0 ? dpi.ScaleX : 1.0;
        var sy = dpi.ScaleY > 0 ? dpi.ScaleY : 1.0;
        return new DipRect(X / sx, Y / sy, Width / sx, Height / sy);
    }

    public PixelRect Offset(int dx, int dy) => new(X + dx, Y + dy, Width, Height);

    public PixelRect ClampTo(int maxWidth, int maxHeight)
    {
        var x1 = Math.Clamp(X, 0, Math.Max(0, maxWidth));
        var y1 = Math.Clamp(Y, 0, Math.Max(0, maxHeight));
        var x2 = Math.Clamp(Right, x1, Math.Max(0, maxWidth));
        var y2 = Math.Clamp(Bottom, y1, Math.Max(0, maxHeight));
        return new PixelRect(x1, y1, x2 - x1, y2 - y1);
    }

    public PixelRect Union(PixelRect other)
    {
        if (IsEmpty) return other;
        if (other.IsEmpty) return this;
        var x1 = Math.Min(X, other.X);
        var y1 = Math.Min(Y, other.Y);
        var x2 = Math.Max(Right, other.Right);
        var y2 = Math.Max(Bottom, other.Bottom);
        return new PixelRect(x1, y1, x2 - x1, y2 - y1);
    }

    public PixelRect Intersect(PixelRect other)
    {
        var x1 = Math.Max(X, other.X);
        var y1 = Math.Max(Y, other.Y);
        var x2 = Math.Min(Right, other.Right);
        var y2 = Math.Min(Bottom, other.Bottom);
        return x2 > x1 && y2 > y1 ? new PixelRect(x1, y1, x2 - x1, y2 - y1) : default;
    }
}

public readonly record struct ColorRgb(byte R, byte G, byte B)
{
    public static ColorRgb Black => new(0, 0, 0);
    public static ColorRgb White => new(255, 255, 255);

    public double Luminance => (0.2126 * R + 0.7152 * G + 0.0722 * B) / 255.0;
    public bool IsDark => Luminance < 0.45;

    public ColorRgb ContrastForeground() => IsDark ? new ColorRgb(236, 239, 244) : new ColorRgb(24, 24, 27);

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";
}
