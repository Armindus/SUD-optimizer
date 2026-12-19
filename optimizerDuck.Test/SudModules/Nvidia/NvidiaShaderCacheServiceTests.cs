using optimizerDuck.Domain.Optimizations.Models.Cleanup;
using optimizerDuck.Services.UI;
using optimizerDuck.SudModules.Nvidia.Services;
using Wpf.Ui.Controls;

namespace optimizerDuck.Test.SudModules.Nvidia;

public sealed class NvidiaShaderCacheServiceTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory(
        "optimizerDuck-shader-cache-"
    );

    private string Scope => Path.Combine(_fixture.FullName, "scope");
    private string Outside => Path.Combine(_fixture.FullName, "outside");

    [Fact]
    public void GetDefaultTargetDescriptors_ReturnsNvidiaDxGlAndDirectXPaths()
    {
        var baseDir = Path.Combine(_fixture.FullName, "LocalAppData");

        var descriptors = NvidiaShaderCacheService.GetDefaultTargetDescriptors(baseDir);

        Assert.Equal(3, descriptors.Count);

        var dxCache = Assert.Single(descriptors, d => d.Id == "NvidiaDxCache");
        Assert.Equal("NVIDIA DXCache", dxCache.DisplayName);
        Assert.False(string.IsNullOrWhiteSpace(dxCache.Description));
        Assert.EndsWith(
            Path.Combine("NVIDIA", "DXCache"),
            dxCache.Path,
            StringComparison.OrdinalIgnoreCase
        );

        var glCache = Assert.Single(descriptors, d => d.Id == "NvidiaGlCache");
        Assert.Equal("NVIDIA GLCache", glCache.DisplayName);
        Assert.False(string.IsNullOrWhiteSpace(glCache.Description));
        Assert.EndsWith(
            Path.Combine("NVIDIA", "GLCache"),
            glCache.Path,
            StringComparison.OrdinalIgnoreCase
        );

        var d3dCache = Assert.Single(descriptors, d => d.Id == "DirectXShaderCache");
        Assert.Equal("DirectX Shader Cache (D3DSCache)", d3dCache.DisplayName);
        Assert.False(string.IsNullOrWhiteSpace(d3dCache.Description));
        Assert.EndsWith("D3DSCache", d3dCache.Path, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ScanTargetsAsync_CalculatesSizesAndHandlesMissingDirectories()
    {
        Directory.CreateDirectory(Scope);
        var dxDir = Path.Combine(Scope, "NVIDIA", "DXCache");
        WriteFile(dxDir, "shader1.bin", "12345");
        WriteFile(dxDir, @"sub\shader2.toc", "abcdefg");
        var missingDir = Path.Combine(Scope, "NVIDIA", "MissingGLCache");

        var service = new NvidiaShaderCacheService(Scope);
        IReadOnlyList<ShaderCacheTargetDescriptor> targets =
        [
            new("NvidiaDxCache", "NVIDIA DXCache", "DX shader cache", dxDir),
            new("NvidiaGlCache", "NVIDIA GLCache", "GL shader cache", missingDir),
        ];

        var results = await service.ScanTargetsAsync(
            targets,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(2, results.Count);

        var populated = Assert.Single(results, r => r.Id == "NvidiaDxCache");
        Assert.True(populated.Exists);
        Assert.Equal(12, populated.SizeBytes);
        Assert.Equal(2, populated.FileCount);

        var missing = Assert.Single(results, r => r.Id == "NvidiaGlCache");
        Assert.False(missing.Exists);
        Assert.Equal(0, missing.SizeBytes);
        Assert.Equal(0, missing.FileCount);
    }

    [Fact]
    public async Task CleanTargetsAsync_RemovesRegularShadersAndGracefullySkipsLockedFile()
    {
        Directory.CreateDirectory(Scope);
        var dxDir = Path.Combine(Scope, "NVIDIA", "DXCache");
        var unlockedFile = WriteFile(dxDir, "stale_shader.bin", "1234567890");
        var lockedFile = WriteFile(dxDir, "active_game.bin", "locked_shader_bytes");
        var unlockedSize = new FileInfo(unlockedFile).Length;

        var service = new NvidiaShaderCacheService(Scope);
        IReadOnlyList<ShaderCacheTargetDescriptor> targets =
        [
            new("NvidiaDxCache", "NVIDIA DXCache", "DX shader cache", dxDir),
        ];

        using var lockStream = new FileStream(
            lockedFile,
            FileMode.Open,
            FileAccess.Read,
            FileShare.None
        );

        var result = await service.CleanTargetsAsync(
            targets,
            TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded);
        Assert.Equal(unlockedSize, result.FreedBytes);
        Assert.Equal(1, result.DeletedFiles);
        Assert.True(result.LockedOrSkippedFiles >= 1);
        Assert.False(File.Exists(unlockedFile));
        Assert.True(File.Exists(lockedFile));
    }

    [Fact]
    public async Task CleanTargetsAsync_WhenOnlyLockedFileExists_MarksSucceededAndReportsSkipped()
    {
        Directory.CreateDirectory(Scope);
        var dxDir = Path.Combine(Scope, "NVIDIA", "DXCache");
        var lockedFile = WriteFile(dxDir, "active_only.bin", "in_use");

        var service = new NvidiaShaderCacheService(Scope);
        IReadOnlyList<ShaderCacheTargetDescriptor> targets =
        [
            new("NvidiaDxCache", "NVIDIA DXCache", "DX shader cache", dxDir),
        ];

        using var lockStream = new FileStream(
            lockedFile,
            FileMode.Open,
            FileAccess.Read,
            FileShare.None
        );

        var result = await service.CleanTargetsAsync(
            targets,
            TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.FreedBytes);
        Assert.Equal(0, result.DeletedFiles);
        Assert.True(result.LockedOrSkippedFiles >= 1);
        Assert.True(File.Exists(lockedFile));
    }

    [Fact]
    public async Task CleanTargetsAsync_RejectsParentTraversalAndNeverDeletesOutsideTarget()
    {
        Directory.CreateDirectory(Scope);
        var outsideFile = WriteFile(Outside, "important.dat", "do_not_delete");
        var traversalPath = Path.Combine(Scope, "..", "outside");

        var service = new NvidiaShaderCacheService(Scope);
        IReadOnlyList<ShaderCacheTargetDescriptor> targets =
        [
            new("TraversalTest", "Traversal", "Traversal guard", traversalPath),
        ];

        var result = await service.CleanTargetsAsync(
            targets,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(0, result.FreedBytes);
        Assert.Equal(0, result.DeletedFiles);
        Assert.True(File.Exists(outsideFile));
        Assert.Equal("do_not_delete", File.ReadAllText(outsideFile));
    }

    [Fact]
    public async Task CleanTargetsAsync_PreservesHiddenFilesAndSkipsUncDevicePaths()
    {
        Directory.CreateDirectory(Scope);
        var dxDir = Path.Combine(Scope, "NVIDIA", "DXCache");
        var regular = WriteFile(dxDir, "shader.bin", "abcd");
        var hiddenFile = WriteFile(dxDir, "hidden.bin", "keep_hidden");
        File.SetAttributes(hiddenFile, FileAttributes.Hidden);
        var outsideFile = WriteFile(Outside, "keep.bin", "outside_data");

        var service = new NvidiaShaderCacheService(Scope);
        IReadOnlyList<ShaderCacheTargetDescriptor> targets =
        [
            new("NvidiaDxCache", "NVIDIA DXCache", "DX shader cache", dxDir),
            new("DevicePath", "Device Path", "Rejected prefix", @"\\?\" + Outside),
        ];

        var result = await service.CleanTargetsAsync(
            targets,
            TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded);
        Assert.Equal(4, result.FreedBytes);
        Assert.Equal(1, result.DeletedFiles);
        Assert.False(File.Exists(regular));
        Assert.True(File.Exists(hiddenFile));
        Assert.Equal("outside_data", File.ReadAllText(outsideFile));
    }

    [Fact]
    public void DiskCleanupService_IncludesShaderCacheItemsOptInWithNonEmptyDisplayNames()
    {
        var items = DiskCleanupService.GetCleanupItems();

        string[] expectedIds = ["NvidiaDxCache", "NvidiaGlCache", "DirectXShaderCache"];
        foreach (var id in expectedIds)
        {
            var item = Assert.Single(items, i => i.Id == id);
            Assert.False(item.IsSelected);
            Assert.False(string.IsNullOrWhiteSpace(item.Name));
            Assert.False(string.IsNullOrWhiteSpace(item.Description));
            Assert.Equal(SymbolRegular.DeveloperBoard24, item.Icon);
            Assert.Empty(item.NameKey);
            Assert.Empty(item.DescriptionKey);
        }
    }

    [Fact]
    public void CleanupItem_UsesFallbackWhenKeysAreEmptyAndPrefersLocalizedKeyWhenPresent()
    {
        var fallbackItem = new CleanupItem
        {
            Id = "FallbackOnly",
            FallbackName = "NVIDIA DXCache",
            FallbackDescription = "DirectX shader cache",
            Path = Scope,
            Icon = SymbolRegular.DeveloperBoard24,
        };

        Assert.Equal("NVIDIA DXCache", fallbackItem.Name);
        Assert.Equal("DirectX shader cache", fallbackItem.Description);

        var localizedItem = new CleanupItem
        {
            Id = "Localized",
            NameKey = "Button.Ok",
            FallbackName = "Fallback Should Not Be Used",
            DescriptionKey = "DiskCleanup.Item.TempFiles.Description",
            FallbackDescription = "Fallback Desc Should Not Be Used",
            Path = Scope,
            Icon = SymbolRegular.Document24,
        };

        Assert.NotEqual("Fallback Should Not Be Used", localizedItem.Name);
        Assert.NotEqual("Fallback Desc Should Not Be Used", localizedItem.Description);
    }

    [Fact]
    public async Task ScanTargetsAsync_RejectsDriveRootInvalidPathAndUnreadableTempDirectory()
    {
        Directory.CreateDirectory(Scope);
        var dxDir = Path.Combine(Scope, "NVIDIA", "DXCache");
        WriteFile(dxDir, "shader.bin", "12345");
        var driveRoot = Path.GetPathRoot(Scope)!;
        var invalidPath = Path.Combine(Scope, "bad\0name");
        var traversalPath = Path.Combine(Scope, "..", "outside");

        var service = new NvidiaShaderCacheService(Scope);
        IReadOnlyList<ShaderCacheTargetDescriptor> targets =
        [
            new("DriveRoot", "Drive Root", "Rejected root", driveRoot),
            new("InvalidChars", "Invalid Chars", "Rejected chars", invalidPath),
            new("Traversal", "Traversal", "Rejected traversal", traversalPath),
        ];

        var results = await service.ScanTargetsAsync(
            targets,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(3, results.Count);
        Assert.All(
            results,
            r =>
            {
                Assert.False(r.Exists);
                Assert.Equal(0, r.SizeBytes);
                Assert.Equal(0, r.FileCount);
            }
        );

        var missingTempDir = Path.Combine(_fixture.FullName, "nonexistent-temp");
        var brokenTempService = new NvidiaShaderCacheService(missingTempDir);
        var brokenTempResults = await brokenTempService.ScanTargetsAsync(
            [new("NvidiaDxCache", "NVIDIA DXCache", "DX shader cache", dxDir)],
            TestContext.Current.CancellationToken
        );

        var brokenResult = Assert.Single(brokenTempResults);
        Assert.False(brokenResult.Exists);
        Assert.Equal(0, brokenResult.SizeBytes);
        Assert.Equal(0, brokenResult.FileCount);
    }

    [Fact]
    public async Task CleanTargetsAsync_InvalidPathInMultiTargetBatch_PreservesPriorFreedBytesAndMarksFailed()
    {
        Directory.CreateDirectory(Scope);
        var dxDir = Path.Combine(Scope, "NVIDIA", "DXCache");
        var glDir = Path.Combine(Scope, "NVIDIA", "GLCache");
        var dxFile = WriteFile(dxDir, "shader1.bin", "0123456789");
        var glFile = WriteFile(glDir, "shader2.bin", "abcde");
        var invalidPath = Path.Combine(Scope, "bad\0target");

        var service = new NvidiaShaderCacheService(Scope);
        IReadOnlyList<ShaderCacheTargetDescriptor> targets =
        [
            new("NvidiaDxCache", "NVIDIA DXCache", "DX shader cache", dxDir),
            new("InvalidPath", "Invalid", "Throws ArgumentException", invalidPath),
            new("NvidiaGlCache", "NVIDIA GLCache", "GL shader cache", glDir),
        ];

        var result = await service.CleanTargetsAsync(
            targets,
            TestContext.Current.CancellationToken
        );

        Assert.False(result.Succeeded);
        Assert.Equal(15, result.FreedBytes);
        Assert.Equal(2, result.DeletedFiles);
        Assert.True(result.LockedOrSkippedFiles >= 1);
        Assert.False(File.Exists(dxFile));
        Assert.False(File.Exists(glFile));
    }

    [Fact]
    public async Task CleanTargetsAsync_PreCanceledToken_ReturnsSucceededFalseWithoutDeleting()
    {
        Directory.CreateDirectory(Scope);
        var dxDir = Path.Combine(Scope, "NVIDIA", "DXCache");
        var shaderFile = WriteFile(dxDir, "shader.bin", "keep_me");

        var service = new NvidiaShaderCacheService(Scope);
        IReadOnlyList<ShaderCacheTargetDescriptor> targets =
        [
            new("NvidiaDxCache", "NVIDIA DXCache", "DX shader cache", dxDir),
        ];

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await service.CleanTargetsAsync(targets, cts.Token);

        Assert.False(result.Succeeded);
        Assert.Equal(0, result.FreedBytes);
        Assert.Equal(0, result.DeletedFiles);
        Assert.Equal(0, result.LockedOrSkippedFiles);
        Assert.True(File.Exists(shaderFile));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.ScanTargetsAsync(targets, cts.Token)
        );
    }

    private static string WriteFile(string directory, string relativePath, string content)
    {
        var fullPath = Path.Combine(directory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
        return fullPath;
    }

    public void Dispose()
    {
        if (_fixture.Exists)
            _fixture.Delete(recursive: true);
    }
}
