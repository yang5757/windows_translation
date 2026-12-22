using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using WindowsTranslation.Core.Interfaces;

namespace WindowsTranslation.Providers.Storage;

public sealed class FileBackedTranslationCache : ITranslationCache, IDisposable
{
    private sealed record CacheRecord(string Key, string Value);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly object _sync = new();
    private readonly object _ioSync = new();
    private readonly int _maxCapacity;
    private readonly TimeSpan _debounceDelay;
    private readonly Dictionary<string, LinkedListNode<CacheRecord>> _map;
    private readonly LinkedList<CacheRecord> _lru = new();
    private readonly Timer _persistTimer;

    private bool _dirty;
    private bool _disposed;

    public string CacheFilePath { get; }

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _map.Count;
            }
        }
    }

    public FileBackedTranslationCache(
        string? cacheFilePath = null,
        int maxCapacity = 5000,
        TimeSpan? debounceDelay = null)
    {
        _maxCapacity = Math.Max(1, maxCapacity);
        _debounceDelay = debounceDelay ?? TimeSpan.FromMilliseconds(400);
        if (_debounceDelay < TimeSpan.Zero)
        {
            _debounceDelay = TimeSpan.Zero;
        }

        CacheFilePath = string.IsNullOrWhiteSpace(cacheFilePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WindowsTranslation",
                "translation-cache.json")
            : cacheFilePath;

        _map = new Dictionary<string, LinkedListNode<CacheRecord>>(Math.Min(_maxCapacity, 1024), StringComparer.Ordinal);
        _persistTimer = new Timer(_ => PersistIfDirty(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        LoadFromDiskSafely();
    }

    public bool TryGet(string cacheKey, out string translatedText)
    {
        if (string.IsNullOrEmpty(cacheKey))
        {
            translatedText = string.Empty;
            return false;
        }

        lock (_sync)
        {
            if (_map.TryGetValue(cacheKey, out var node))
            {
                if (node != _lru.First)
                {
                    _lru.Remove(node);
                    _lru.AddFirst(node);
                }

                translatedText = node.Value.Value;
                return true;
            }
        }

        translatedText = string.Empty;
        return false;
    }

    public void Set(string cacheKey, string translatedText)
    {
        if (string.IsNullOrEmpty(cacheKey))
        {
            return;
        }

        lock (_sync)
        {
            if (_map.TryGetValue(cacheKey, out var existing))
            {
                existing.Value = new CacheRecord(cacheKey, translatedText);
                if (existing != _lru.First)
                {
                    _lru.Remove(existing);
                    _lru.AddFirst(existing);
                }
            }
            else
            {
                var node = new LinkedListNode<CacheRecord>(new CacheRecord(cacheKey, translatedText));
                _lru.AddFirst(node);
                _map[cacheKey] = node;

                while (_map.Count > _maxCapacity && _lru.Last is { } oldest)
                {
                    _lru.RemoveLast();
                    _map.Remove(oldest.Value.Key);
                }
            }

            _dirty = true;
            SchedulePersistLocked();
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _map.Clear();
            _lru.Clear();
            _dirty = true;
            SchedulePersistLocked();
        }
    }

    public void Flush()
    {
        PersistIfDirty();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _persistTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        PersistIfDirty();
        _persistTimer.Dispose();
    }

    private void SchedulePersistLocked()
    {
        if (_disposed)
        {
            return;
        }

        if (_debounceDelay == TimeSpan.Zero)
        {
            _persistTimer.Change(TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
        }
        else
        {
            _persistTimer.Change(_debounceDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void LoadFromDiskSafely()
    {
        try
        {
            if (!File.Exists(CacheFilePath))
            {
                return;
            }

            var json = File.ReadAllText(CacheFilePath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
            {
                return;
            }

            var records = JsonSerializer.Deserialize<List<CacheRecord>>(json, SerializerOptions);
            if (records is null || records.Count == 0)
            {
                return;
            }

            lock (_sync)
            {
                // Records are stored in MRU-to-LRU order; keep up to _maxCapacity preserving order.
                foreach (var record in records)
                {
                    if (_map.Count >= _maxCapacity)
                    {
                        break;
                    }

                    if (record is null || string.IsNullOrEmpty(record.Key) || _map.ContainsKey(record.Key))
                    {
                        continue;
                    }

                    var node = new LinkedListNode<CacheRecord>(new CacheRecord(record.Key, record.Value ?? string.Empty));
                    _lru.AddLast(node);
                    _map[record.Key] = node;
                }
            }
        }
        catch
        {
            // IO or deserialization errors must never break runtime lookup.
        }
    }

    private void PersistIfDirty()
    {
        List<CacheRecord>? snapshot;
        lock (_sync)
        {
            if (!_dirty)
            {
                return;
            }

            snapshot = new List<CacheRecord>(_lru.Count);
            for (var node = _lru.First; node is not null; node = node.Next)
            {
                snapshot.Add(node.Value);
            }

            _dirty = false;
        }

        lock (_ioSync)
        {
            var tempPath = $"{CacheFilePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                var directory = Path.GetDirectoryName(CacheFilePath);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var json = JsonSerializer.Serialize(snapshot, SerializerOptions);
                File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tempPath, CacheFilePath, overwrite: true);
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                    // Ignore cleanup errors.
                }
            }
        }
    }
}
