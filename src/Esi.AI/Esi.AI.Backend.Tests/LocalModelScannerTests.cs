using Esi.AI.Studio.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Backend.Tests;

[TestClass]
public sealed class LocalModelScannerTests
{
    [TestMethod]
    public async Task ScanAsync_CompleteSplitGgufSet_ReturnsOneModelWithCombinedSize()
    {
        var root = Path.Combine(Path.GetTempPath(), $"esi-local-model-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var first = Path.Combine(root, "Qwen4-35B-A3B-00001-of-00002.gguf");
            var second = Path.Combine(root, "Qwen4-35B-A3B-00002-of-00002.gguf");
            await File.WriteAllBytesAsync(first, new byte[1024]);
            await File.WriteAllBytesAsync(second, new byte[2048]);

            var scanner = new LocalModelScanner();
            var result = await scanner.ScanAsync([root]);

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("Qwen4-35B-A3B.gguf", result[0].Name);
            Assert.AreEqual(3072, result[0].SizeInBytes);
            Assert.AreEqual(first, result[0].Path);
            CollectionAssert.AreEqual(
                new[] { first, second },
                result[0].Files?.ToArray());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task ScanAsync_TransformersDownloadInProgress_ExcludesCacheAndIncompleteFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), $"esi-local-transformer-{Guid.NewGuid():N}");
        var modelDirectory = Path.Combine(root, "XeBit4.9");
        var cacheDirectory = Path.Combine(modelDirectory, ".cache", "huggingface", "download");
        Directory.CreateDirectory(cacheDirectory);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(modelDirectory, "config.json"), "{}");
            await File.WriteAllBytesAsync(Path.Combine(modelDirectory, "model.safetensors"), new byte[1024]);
            await File.WriteAllBytesAsync(
                Path.Combine(cacheDirectory, "model.safetensors.incomplete"),
                new byte[4096]);

            var scanner = new LocalModelScanner();
            var result = await scanner.ScanAsync([root]);

            Assert.AreEqual(1, result.Count);
            Assert.IsFalse(result[0].Files?.Any(path => path.Contains(".cache", StringComparison.OrdinalIgnoreCase)) ?? false);
            Assert.IsFalse(result[0].Files?.Any(path => path.EndsWith(".incomplete", StringComparison.OrdinalIgnoreCase)) ?? false);
            Assert.AreEqual(1024 + 2, result[0].Files?.Where(File.Exists).Sum(path => new FileInfo(path).Length));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task ScanAsync_IncompleteOrBrokenSplitGgufSet_DoesNotReturnIndividualShards()
    {
        var root = Path.Combine(Path.GetTempPath(), $"esi-local-model-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            await File.WriteAllBytesAsync(
                Path.Combine(root, "Qwen4-35B-A3B-00001-of-00002.gguf"),
                new byte[1024]);
            await File.WriteAllBytesAsync(
                Path.Combine(root, "BrokenModel-00001-of-00002.gguf"),
                new byte[1024]);
            File.CreateSymbolicLink(
                Path.Combine(root, "BrokenModel-00002-of-00002.gguf"),
                Path.Combine(root, "missing-target.gguf"));

            var scanner = new LocalModelScanner();
            var result = await scanner.ScanAsync([root]);

            Assert.AreEqual(
                0,
                result.Count,
                result.Count == 0 ? null : $"Unexpected entries: {string.Join(", ", result.Select(model => model.Path))}");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
