using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.Providers.Storage;

public sealed class DpapiSettingsStore : ISettingsStore
{
    private const string DpapiPrefix = "dpapi:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("WindowsTranslation.Settings.DPAPI.v1");

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();

    public string SettingsFilePath { get; }

    public DpapiSettingsStore(string? settingsFilePath = null)
    {
        SettingsFilePath = string.IsNullOrWhiteSpace(settingsFilePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "WindowsTranslation",
                "settings.json")
            : settingsFilePath;
    }

    public AppSettings Load()
    {
        lock (_sync)
        {
            if (!File.Exists(SettingsFilePath))
            {
                return CreateNormalizedDefaults();
            }

            try
            {
                var json = File.ReadAllText(SettingsFilePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return CreateNormalizedDefaults();
                }

                var loaded = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);
                if (loaded is null)
                {
                    return CreateNormalizedDefaults();
                }

                EnsureSections(loaded);
                loaded.DeepSeek.ApiKey = UnprotectSecret(loaded.DeepSeek.ApiKey);
                loaded.DoubaoTts.ApiKey = UnprotectSecret(loaded.DoubaoTts.ApiKey);
                loaded.DoubaoTts.AccessKey = UnprotectSecret(loaded.DoubaoTts.AccessKey);
                loaded.Normalize();
                return loaded;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                return CreateNormalizedDefaults();
            }
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_sync)
        {
            var copy = settings.Clone();
            EnsureSections(copy);
            copy.Normalize();

            copy.DeepSeek.ApiKey = ProtectSecret(copy.DeepSeek.ApiKey);
            copy.DoubaoTts.ApiKey = ProtectSecret(copy.DoubaoTts.ApiKey);
            copy.DoubaoTts.AccessKey = ProtectSecret(copy.DoubaoTts.AccessKey);

            var directory = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(copy, SerializerOptions);
            var tempPath = $"{SettingsFilePath}.{Guid.NewGuid():N}.tmp";

            try
            {
                File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tempPath, SettingsFilePath, overwrite: true);
            }
            catch
            {
                TryDeleteFile(tempPath);
                throw;
            }
        }
    }

    private static AppSettings CreateNormalizedDefaults()
    {
        var defaults = new AppSettings();
        defaults.Normalize();
        return defaults;
    }

    private static void EnsureSections(AppSettings settings)
    {
        settings.DeepSeek ??= new DeepSeekSettings();
        settings.DoubaoTts ??= new DoubaoTtsSettings();
        settings.Ocr ??= new OcrSettings();
        settings.Overlay ??= new OverlaySettings();
        settings.Hotkeys ??= new HotkeySettings();
    }

    private static string ProtectSecret(string? plaintext)
    {
        if (string.IsNullOrWhiteSpace(plaintext))
        {
            return string.Empty;
        }

        var trimmed = plaintext.Trim();
        var plainBytes = Encoding.UTF8.GetBytes(trimmed);
        var protectedBytes = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
        return DpapiPrefix + Convert.ToBase64String(protectedBytes);
    }

    private static string UnprotectSecret(string? storedValue)
    {
        if (string.IsNullOrWhiteSpace(storedValue))
        {
            return string.Empty;
        }

        if (!storedValue.StartsWith(DpapiPrefix, StringComparison.Ordinal))
        {
            return storedValue.Trim();
        }

        var base64 = storedValue[DpapiPrefix.Length..];
        if (string.IsNullOrWhiteSpace(base64))
        {
            return string.Empty;
        }

        try
        {
            var protectedBytes = Convert.FromBase64String(base64);
            var plainBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return string.Empty;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }
}
