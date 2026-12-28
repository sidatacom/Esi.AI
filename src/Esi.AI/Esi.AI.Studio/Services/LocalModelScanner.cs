using Esi.AI.Models;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Esi.AI.Studio.Services;

/// <summary>Scans configured directories for locally available model formats.</summary>
public interface ILocalModelScanner
{
    /// <summary>Finds configured YAML, GGUF, OpenVINO, and Transformers models.</summary>
    Task<IReadOnlyList<LocalModelInfo>> ScanAsync(
        IReadOnlyList<string> directories,
        CancellationToken cancellationToken = default);
}

/// <summary>Filesystem-only model scanner with no persistence or transport dependencies.</summary>
public sealed class LocalModelScanner : ILocalModelScanner
{
    /// <inheritdoc />
    public Task<IReadOnlyList<LocalModelInfo>> ScanAsync(
        IReadOnlyList<string> directories,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(directories);
        cancellationToken.ThrowIfCancellationRequested();
        var models = new Dictionary<string, LocalModelInfo>(StringComparer.OrdinalIgnoreCase);
        var referencedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var configurationPath in EnumerateConfigurationFiles(directories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var model in ReadYamlModels(configurationPath, directories, referencedFiles))
                models[model.Path] = model;
        }

        foreach (var directory in directories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(directory))
                continue;
            if (ContainsVllmPathSegment(directory))
                continue;

            var splitGgufGroups = new Dictionary<string, List<FileInfo>>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in Directory.EnumerateFiles(directory, "*.gguf", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ContainsVllmPathSegment(path))
                    continue;
                var file = new FileInfo(path);
                if (file.Name.StartsWith("mmproj-", StringComparison.OrdinalIgnoreCase)
                    || file.Name.Contains("-PLE-", StringComparison.OrdinalIgnoreCase)
                    || file.Name.Contains("_PLE_", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!IsUsableGgufFile(file))
                    continue;
                var splitMatch = Regex.Match(file.Name, @"^(?<base>.+)-\d{5}-of-\d{5}\.gguf$", RegexOptions.IgnoreCase);
                if (!splitMatch.Success &&
                    Regex.IsMatch(file.Name, @"-\d{5}-of-\d{5}\.gguf$", RegexOptions.IgnoreCase))
                    continue;
                if (splitMatch.Success)
                {
                    var groupKey = Path.Combine(file.DirectoryName!, splitMatch.Groups["base"].Value);
                    if (!splitGgufGroups.TryGetValue(groupKey, out var group))
                    {
                        group = [];
                        splitGgufGroups.Add(groupKey, group);
                    }
                    group.Add(file);
                    continue;
                }
                if (!referencedFiles.Contains(file.FullName))
                {
                    models.TryAdd(file.FullName, new LocalModelInfo(
                        file.Name,
                        file.FullName,
                        file.Length,
                        file.LastWriteTimeUtc,
                        Files: [file.FullName]));
                }
            }

            foreach (var (groupKey, files) in splitGgufGroups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var orderedFiles = files
                    .Select(file => (File: file, Match: Regex.Match(file.Name, @"-(?<index>\d{5})-of-(?<total>\d{5})\.gguf$", RegexOptions.IgnoreCase)))
                    .Where(item => item.Match.Success)
                    .Select(item => (item.File, Index: int.Parse(item.Match.Groups["index"].Value), Total: int.Parse(item.Match.Groups["total"].Value)))
                    .OrderBy(item => item.Index)
                    .ToList();
                if (orderedFiles.Count == 0)
                    continue;

                var declaredTotal = orderedFiles[0].Total;
                var isCompleteSet = declaredTotal > 1
                    && orderedFiles.Count == declaredTotal
                    && orderedFiles.All(item =>
                        item.Index > 0
                        && item.Index <= declaredTotal
                        && item.Total == declaredTotal
                        && IsUsableGgufFile(item.File))
                    && orderedFiles.Select(item => item.Index).Distinct().Count() == declaredTotal;

                if (!isCompleteSet)
                {
                    foreach (var item in orderedFiles)
                        referencedFiles.Add(item.File.FullName);
                    continue;
                }

                var firstFile = orderedFiles[0].File;
                var baseName = Regex.Match(firstFile.Name, @"^(?<base>.+)-\d{5}-of-\d{5}\.gguf$", RegexOptions.IgnoreCase).Groups["base"].Value;
                var totalSize = orderedFiles.Sum(item => GetUsableGgufLength(item.File));
                var lastWriteTime = orderedFiles.Max(item => GetUsableGgufLastWriteTimeUtc(item.File));
                if (!referencedFiles.Contains(firstFile.FullName))
                    models.TryAdd(firstFile.FullName, new LocalModelInfo(
                        $"{baseName}.gguf",
                        firstFile.FullName,
                        totalSize,
                        lastWriteTime,
                        Files: orderedFiles.Select(item => item.File.FullName).ToArray()));
                foreach (var item in orderedFiles)
                    referencedFiles.Add(item.File.FullName);
            }

            foreach (var path in Directory.EnumerateFiles(directory, "*.strata", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ContainsVllmPathSegment(path))
                    continue;
                var file = new FileInfo(path);
                if (!referencedFiles.Contains(file.FullName))
                    models.TryAdd(file.FullName, new LocalModelInfo(
                        file.Name,
                        file.FullName,
                        file.Length,
                        file.LastWriteTimeUtc,
                        ReferenceModelFormat.Strata,
                        [file.FullName]));
            }

            foreach (var model in ScanOpenVinoModels(directory, cancellationToken))
                models.TryAdd(model.Path, model);

            foreach (var model in ScanTransformersModels(directory, cancellationToken))
                models.TryAdd(model.Path, model);
        }

        IReadOnlyList<LocalModelInfo> result = models
            .Values
            .OrderBy(model => model.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return Task.FromResult(result);
    }

    private static string[] EnumerateUsableModelFiles(string modelDirectory)
    {
        return Directory.EnumerateFiles(modelDirectory, "*", SearchOption.AllDirectories)
            .Where(path =>
            {
                if (path.Contains($"{Path.DirectorySeparatorChar}.cache{Path.DirectorySeparatorChar}",
                    StringComparison.OrdinalIgnoreCase))
                    return false;
                var fileName = Path.GetFileName(path);
                if (fileName.EndsWith(".incomplete", StringComparison.OrdinalIgnoreCase) ||
                    fileName.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) ||
                    fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    return false;
                try
                {
                    return new FileInfo(path).Exists && new FileInfo(path).Length > 0;
                }
                catch (IOException)
                {
                    return false;
                }
                catch (UnauthorizedAccessException)
                {
                    return false;
                }
            })
            .ToArray();
    }

    private static bool ContainsVllmPathSegment(string path) =>
        path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(segment => string.Equals(segment, "vllm", StringComparison.OrdinalIgnoreCase));

    private static bool IsUsableGgufFile(FileInfo file)
    {
        if (file.LinkTarget is null)
            return file.Exists && file.Length > 0;

        var targetPath = Path.IsPathFullyQualified(file.LinkTarget)
            ? file.LinkTarget
            : Path.GetFullPath(file.LinkTarget, file.DirectoryName!);
        return File.Exists(targetPath) && new FileInfo(targetPath).Length > 0;
    }

    private static long GetUsableGgufLength(FileInfo file)
    {
        if (file.LinkTarget is null)
            return file.Length;

        var targetPath = Path.IsPathFullyQualified(file.LinkTarget)
            ? file.LinkTarget
            : Path.GetFullPath(file.LinkTarget, file.DirectoryName!);
        return new FileInfo(targetPath).Length;
    }

    private static DateTime GetUsableGgufLastWriteTimeUtc(FileInfo file)
    {
        if (file.LinkTarget is null)
            return file.LastWriteTimeUtc;

        var targetPath = Path.IsPathFullyQualified(file.LinkTarget)
            ? file.LinkTarget
            : Path.GetFullPath(file.LinkTarget, file.DirectoryName!);
        return new FileInfo(targetPath).LastWriteTimeUtc;
    }

    private static IReadOnlyList<LocalModelInfo> ScanOpenVinoModels(string directory, CancellationToken cancellationToken)
    {
        var models = new Dictionary<string, LocalModelInfo>(StringComparer.OrdinalIgnoreCase);
        var markers = Directory.EnumerateFiles(directory, "openvino_language_model.xml", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(directory, "openvino_model.xml", SearchOption.AllDirectories));
        foreach (var marker in markers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ContainsVllmPathSegment(marker))
                continue;
            var modelDirectory = Path.GetDirectoryName(marker)!;
            var files = EnumerateUsableModelFiles(modelDirectory);
            var lastWriteTime = files.Length == 0
                ? File.GetLastWriteTimeUtc(modelDirectory)
                : files.Max(File.GetLastWriteTimeUtc);
            var size = files.Sum(path => new FileInfo(path).Length);
            models[modelDirectory] = new LocalModelInfo(
                Path.GetFileName(modelDirectory),
                modelDirectory,
                size,
                lastWriteTime,
                ReferenceModelFormat.OpenVinoIr,
                files);
        }

        return models.Values.OrderBy(model => model.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IReadOnlyList<LocalModelInfo> ScanTransformersModels(string directory, CancellationToken cancellationToken)
    {
        var models = new Dictionary<string, LocalModelInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var configurationPath in Directory.EnumerateFiles(directory, "config.json", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ContainsVllmPathSegment(configurationPath))
                continue;
            var modelDirectory = Path.GetDirectoryName(configurationPath)!;
            if (!Directory.EnumerateFiles(modelDirectory, "*.safetensors", SearchOption.AllDirectories).Any())
                continue;

            var files = EnumerateUsableModelFiles(modelDirectory);
            var lastWriteTime = files.Length == 0
                ? File.GetLastWriteTimeUtc(modelDirectory)
                : files.Max(File.GetLastWriteTimeUtc);
            var size = files.Sum(path => new FileInfo(path).Length);
            models[modelDirectory] = new LocalModelInfo(
                Path.GetFileName(modelDirectory),
                modelDirectory,
                size,
                lastWriteTime,
                ReferenceModelFormat.Transformers,
                files);
        }

        return models.Values.OrderBy(model => model.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IEnumerable<string> EnumerateConfigurationFiles(IReadOnlyList<string> directories)
    {
        foreach (var directory in directories)
        {
            if (!Directory.Exists(directory))
                continue;

            foreach (var path in Directory.EnumerateFiles(directory, "*.yaml", SearchOption.TopDirectoryOnly)
                .Concat(Directory.EnumerateFiles(directory, "*.yml", SearchOption.TopDirectoryOnly)))
            {
                if (!Path.GetFileName(path).StartsWith("._", StringComparison.Ordinal))
                    yield return path;
            }
        }
    }

    private static IEnumerable<LocalModelInfo> ReadYamlModels(
        string configurationPath,
        IReadOnlyList<string> directories,
        ISet<string> referencedFiles)
    {
        YamlMappingNode root;
        using (var reader = File.OpenText(configurationPath))
        {
            var yaml = new YamlStream();
            yaml.Load(reader);
            if (yaml.Documents.Count == 0 || yaml.Documents[0].RootNode is not YamlMappingNode mapping)
                yield break;
            root = mapping;
        }

        var name = GetScalar(root, "name");
        var parameters = GetMapping(root, "parameters");
        var modelValue = parameters is null ? null : GetScalar(parameters, "model");
        if (string.IsNullOrWhiteSpace(modelValue))
            yield break;

        var modelPath = ResolvePath(modelValue, configurationPath, directories);
        referencedFiles.Add(modelPath);
        AddReferencedPath(root, "draft_model", configurationPath, directories, referencedFiles);
        AddReferencedPath(root, "mmproj", configurationPath, directories, referencedFiles);

        if (!File.Exists(modelPath))
            yield break;

        var file = new FileInfo(modelPath);
        yield return new LocalModelInfo(
            string.IsNullOrWhiteSpace(name) ? file.Name : name,
            file.FullName,
            file.Length,
            file.LastWriteTimeUtc,
            Files: [file.FullName]);
    }

    private static void AddReferencedPath(
        YamlMappingNode root,
        string key,
        string configurationPath,
        IReadOnlyList<string> directories,
        ISet<string> referencedFiles)
    {
        var value = GetScalar(root, key);
        if (!string.IsNullOrWhiteSpace(value))
            referencedFiles.Add(ResolvePath(value, configurationPath, directories));
    }

    private static string ResolvePath(string value, string configurationPath, IReadOnlyList<string> directories)
    {
        var configurationDirectory = Path.GetDirectoryName(configurationPath)!;
        var candidates = new[]
        {
            value,
            Path.Combine(configurationDirectory, value),
            Path.Combine(Directory.GetParent(configurationDirectory)?.FullName ?? configurationDirectory, value)
        }.Concat(directories.Select(directory => Path.Combine(directory, value)));

        return candidates.FirstOrDefault(File.Exists)
            ?? Path.GetFullPath(Path.Combine(configurationDirectory, value));
    }

    private static string? GetScalar(YamlMappingNode mapping, string key) =>
        mapping.Children.TryGetValue(new YamlScalarNode(key), out var node) && node is YamlScalarNode scalar
            ? scalar.Value
            : null;

    private static YamlMappingNode? GetMapping(YamlMappingNode mapping, string key) =>
        mapping.Children.TryGetValue(new YamlScalarNode(key), out var node) && node is YamlMappingNode child
            ? child
            : null;
}

/// <summary>Describes a model discovered on the local filesystem.</summary>
public sealed record LocalModelInfo(
    string Name,
    string Path,
    long SizeInBytes,
    DateTime LastWriteTimeUtc,
    ReferenceModelFormat Format = ReferenceModelFormat.Gguf,
    IReadOnlyList<string>? Files = null);