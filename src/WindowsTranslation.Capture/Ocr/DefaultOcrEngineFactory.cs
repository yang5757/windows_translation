using System.Collections.Concurrent;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.Capture.Ocr;

public sealed class DefaultOcrEngineFactory : IOcrEngineFactory, IDisposable
{
    private readonly Func<OcrSettings, IOcrEngine> _rapidEngineFactory;
    private readonly Func<OcrSettings, IOcrEngine> _winRtEngineFactory;
    private readonly ConcurrentDictionary<string, IOcrEngine> _rapidCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IOcrEngine> _winRtCache = new(StringComparer.OrdinalIgnoreCase);

    public DefaultOcrEngineFactory()
        : this(
            settings => new RapidOcrOnnxEngine(settings.CustomModelDirectory),
            settings => new WinRtOcrEngine(settings.WinRtLanguageTag))
    {
    }

    public DefaultOcrEngineFactory(
        Func<OcrSettings, IOcrEngine> rapidEngineFactory,
        Func<OcrSettings, IOcrEngine> winRtEngineFactory)
    {
        _rapidEngineFactory = rapidEngineFactory ?? throw new ArgumentNullException(nameof(rapidEngineFactory));
        _winRtEngineFactory = winRtEngineFactory ?? throw new ArgumentNullException(nameof(winRtEngineFactory));
    }

    public IOcrEngine GetEngine(OcrSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var rapid = GetOrCreateRapid(settings);
        var winRt = GetOrCreateWinRt(settings);

        if (settings.PreferredEngine == OcrEngineKind.WinRtOcr)
        {
            return winRt;
        }

        return settings.FallbackToWinRt
            ? new FallbackOcrEngine(rapid, winRt)
            : rapid;
    }

    public IReadOnlyList<(OcrEngineKind Kind, bool Available, string Detail)> GetEngineStatuses(OcrSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var rapid = GetOrCreateRapid(settings);
        var winRt = GetOrCreateWinRt(settings);

        return
        [
            (OcrEngineKind.RapidOcrOnnx, rapid.IsAvailable, rapid.StatusDetail),
            (OcrEngineKind.WinRtOcr, winRt.IsAvailable, winRt.StatusDetail)
        ];
    }

    private IOcrEngine GetOrCreateRapid(OcrSettings settings)
    {
        var key = settings.CustomModelDirectory?.Trim() ?? string.Empty;
        return _rapidCache.GetOrAdd(key, _ => _rapidEngineFactory(settings));
    }

    private IOcrEngine GetOrCreateWinRt(OcrSettings settings)
    {
        var key = string.IsNullOrWhiteSpace(settings.WinRtLanguageTag)
            ? "en-US"
            : settings.WinRtLanguageTag.Trim();
        return _winRtCache.GetOrAdd(key, _ => _winRtEngineFactory(settings));
    }

    public void Dispose()
    {
        foreach (var engine in _rapidCache.Values)
        {
            if (engine is IDisposable d)
            {
                d.Dispose();
            }
        }

        foreach (var engine in _winRtCache.Values)
        {
            if (engine is IDisposable d)
            {
                d.Dispose();
            }
        }

        _rapidCache.Clear();
        _winRtCache.Clear();
    }
}
