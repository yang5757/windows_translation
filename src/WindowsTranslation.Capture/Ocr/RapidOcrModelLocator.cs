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
    public static RapidOcrModelPaths Locate(string? customModelDirectory)
    {
        var candidates = BuildCandidateDirectories(customModelDirectory);
        var checkedDirs = new List<string>();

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
