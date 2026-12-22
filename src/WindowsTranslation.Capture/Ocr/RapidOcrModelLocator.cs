using RapidOcrNet;

namespace WindowsTranslation.Capture.Ocr;

public sealed record RapidOcrModelPaths(
    bool IsComplete,
    string Directory,
    string DetPath,
    string ClsPath,
    string RecPath,
    string KeysPath,
    string Detail);

public static class RapidOcrModelLocator
{
    public const string ChineseV5RecUrl = "https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv5/rec/ch_PP-OCRv5_rec_mobile.onnx";
    public const string ChineseV5DictUrl = "https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/paddle/PP-OCRv5/rec/ch_PP-OCRv5_rec_mobile/ppocrv5_dict.txt";

    public static string ChineseV5ModelDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WindowsTranslation", "models", "v5-ch");

    public static RapidOcrModelPaths Locate(string? customModelDirectory)
    {
        var candidates = BuildCandidateDirectories(customModelDirectory);
        var checkedDirs = new List<string>();

        // When no explicit custom directory is specified, prefer installed PP-OCRv5 Chinese+English rec+dict
        // paired with bundled det+cls so both Chinese and English windows achieve high accuracy.
        if (string.IsNullOrWhiteSpace(customModelDirectory))
        {
            var chDir = ChineseV5ModelDirectory;
            checkedDirs.Add(chDir);
            if (Directory.Exists(chDir))
            {
                var chRec = FindFile(chDir, "ch_PP-OCRv5_rec_mobile.onnx", "ch_*rec*.onnx", "*rec*.onnx");
                var chKeys = FindFile(chDir, "ppocrv5_dict.txt", "*dict*.txt", "*keys*.txt");
                if (chRec is not null && chKeys is not null)
                {
                    var chDet = FindFile(chDir, RapidOcr.DefaultDetModelPath, "*det*.onnx");
                    var chCls = FindFile(chDir, RapidOcr.DefaultClsModelPath, "*cls*.onnx");

                    foreach (var baseDir in candidates)
                    {
                        if (chDet is not null && chCls is not null) break;
                        if (string.IsNullOrWhiteSpace(baseDir) || !Directory.Exists(baseDir)) continue;
                        chDet ??= FindFile(baseDir, RapidOcr.DefaultDetModelPath, "*det*.onnx");
                        chCls ??= FindFile(baseDir, RapidOcr.DefaultClsModelPath, "*cls*.onnx");
                    }

                    if (chDet is not null && chCls is not null)
                    {
                        return new RapidOcrModelPaths(
                            IsComplete: true,
                            Directory: chDir,
                            DetPath: chDet,
                            ClsPath: chCls,
                            RecPath: chRec,
                            KeysPath: chKeys,
                            Detail: $"已就绪 (PP-OCRv5 中英双语模型: {chDir})");
                    }
                }
            }
        }

        foreach (var dir in candidates)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                continue;
            }

            checkedDirs.Add(dir);
            if (!Directory.Exists(dir))
            {
                continue;
            }

            var det = FindFile(dir, RapidOcr.DefaultDetModelPath, "*det*.onnx");
            var cls = FindFile(dir, RapidOcr.DefaultClsModelPath, "*cls*.onnx");
            var rec = FindFile(dir, RapidOcr.DefaultRecModelPath, "*rec*.onnx");
            var keys = FindFile(dir, RapidOcr.DefaultKeysFilePath, "*dict*.txt", "*keys*.txt");

            if (det is not null && cls is not null && rec is not null && keys is not null)
            {
                return new RapidOcrModelPaths(
                    IsComplete: true,
                    Directory: dir,
                    DetPath: det,
                    ClsPath: cls,
                    RecPath: rec,
                    KeysPath: keys,
                    Detail: $"已就绪 (ONNX 模型目录: {dir})");
            }
        }

        if (!string.IsNullOrWhiteSpace(customModelDirectory))
        {
            return new RapidOcrModelPaths(
                IsComplete: false,
                Directory: customModelDirectory.Trim(),
                DetPath: string.Empty,
                ClsPath: string.Empty,
                RecPath: string.Empty,
                KeysPath: string.Empty,
                Detail: $"未在指定目录或默认目录找到完整 RapidOCR 模型文件（需包含 det/cls/rec .onnx 与 dict/keys .txt）。已检查：{string.Join("; ", checkedDirs)}");
        }

        return new RapidOcrModelPaths(
            IsComplete: false,
            Directory: string.Empty,
            DetPath: string.Empty,
            ClsPath: string.Empty,
            RecPath: string.Empty,
            KeysPath: string.Empty,
            Detail: $"未找到 RapidOCR ONNX 模型文件（已检查：{string.Join("; ", checkedDirs)}）");
    }

    private static IReadOnlyList<string> BuildCandidateDirectories(string? customModelDirectory)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var full = Path.GetFullPath(path.Trim());
            if (seen.Add(full))
            {
                list.Add(full);
            }
        }

        if (!string.IsNullOrWhiteSpace(customModelDirectory))
        {
            var trimmed = customModelDirectory.Trim();
            Add(trimmed);
            Add(Path.Combine(trimmed, RapidOcr.ModelsVersion));
            Add(Path.Combine(trimmed, RapidOcr.ModelsFolderName, RapidOcr.ModelsVersion));
        }

        var baseDir = AppContext.BaseDirectory;
        Add(Path.Combine(baseDir, RapidOcr.ModelsFolderName, RapidOcr.ModelsVersion));
        Add(Path.Combine(baseDir, RapidOcr.ModelsFolderName));

        var cwd = Environment.CurrentDirectory;
        Add(Path.Combine(cwd, RapidOcr.ModelsFolderName, RapidOcr.ModelsVersion));
        Add(Path.Combine(cwd, RapidOcr.ModelsFolderName));

        return list;
    }

    public static async Task<string> DownloadChineseV5ModelsAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var dir = ChineseV5ModelDirectory;
        Directory.CreateDirectory(dir);

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "WindowsTranslation/1.0");

        var targets = new[]
        {
            ("ch_PP-OCRv5_rec_mobile.onnx", ChineseV5RecUrl, "中英双语识别模型 (~16MB)"),
            ("ppocrv5_dict.txt", ChineseV5DictUrl, "PP-OCRv5 中英词表")
        };

        foreach (var (fileName, url, label) in targets)
        {
            var dest = Path.Combine(dir, fileName);
            var tmp = dest + ".downloading";
            progress?.Report($"正在下载 {label}...");

            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var fs = File.Create(tmp))
            {
                await src.CopyToAsync(fs, ct).ConfigureAwait(false);
            }

            File.Move(tmp, dest, overwrite: true);
        }

        progress?.Report("PP-OCRv5 中英双语模型下载完成");
        return dir;
    }

    private static string? FindFile(string directory, string defaultFileName, params string[] patterns)
    {
        var defaultPath = Path.Combine(directory, defaultFileName);
        if (File.Exists(defaultPath))
        {
            return defaultPath;
        }

        foreach (var pattern in patterns)
        {
            try
            {
                var match = Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
                if (match is not null)
                {
                    return match;
                }
            }
            catch
            {
                // Ignore directory access errors.
            }
        }

        return null;
    }
}
