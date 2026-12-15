using System.IO;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.MappingsProvider.Jmap;

using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Misc; // for FGuid
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion.Textures;
using Newtonsoft.Json;
using SkiaSharp;
using System.Diagnostics;

namespace PalUE4Exporter;

public record ExportProgress(int Current, int Total, int Failed, string Path, string? OutPath, string? Error);

public record ExportOptions(
    string ArchiveDirectory,
    string MappingsFile,
    string OutputDir,
    string[] PackagePathPrefixes,
    string? AesKey = null,
    //Dictionary<FGuid, string>? DynamicAesKeys = null,

    bool DebugOut = false);

public record ExportResult(int Processed, int Failed);

public class AssetExporter
{
    public async Task<ExportResult> RunAsync(
        ExportOptions options,
        IProgress<ExportProgress>? progress = null,
        CancellationToken ct = default)
    {
        var provider = new DefaultFileProvider(
            options.ArchiveDirectory, SearchOption.AllDirectories,
            new VersionContainer(EGame.GAME_UE5_1));
        provider.Initialize();

        // Submit AES keys BEFORE Mount() — Initialize() only reads pak/utoc
        // headers (works even when encrypted), but Mount() needs the keys
        // to decrypt the directory index and asset data.
        if (!string.IsNullOrEmpty(options.AesKey))
        {
            var mountedCount = await provider.SubmitKeyAsync(new FGuid(), new FAesKey(options.AesKey));
            if (options.DebugOut)
                Debug.WriteLine($"[AES] main key mounted {mountedCount} vfs entries");
        }

        provider.MappingsContainer = Path.GetExtension(options.MappingsFile)
            .Equals(".jmap", StringComparison.OrdinalIgnoreCase)
            ? new JmapTypeMappingsProvider(options.MappingsFile)
            : new FileUsmapTypeMappingsProvider(options.MappingsFile);

        provider.Mount();

        Directory.CreateDirectory(options.OutputDir);

        var jsonSettings = new JsonSerializerSettings { Formatting = Formatting.Indented };

        var matchingFiles = provider.Files
            .Where(kv => options.PackagePathPrefixes.Any(p =>
                    kv.Key.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                && (kv.Key.EndsWith(".uasset") || kv.Key.EndsWith(".umap")))
            .ToList();

        var total = matchingFiles.Count;
        var processed = 0;
        var failed = 0;

        foreach (var (path, file) in matchingFiles)
        {
            ct.ThrowIfCancellationRequested();
            processed++;
            var matchedPrefix = options.PackagePathPrefixes.First(
                p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase));
            string? outPath = null;
            string? error = null;

            try
            {
                var package = provider.LoadPackage(path);
                var exports = package.GetExports().ToArray();

                var subfolder = matchedPrefix.TrimEnd('/').Split('/').Last();
                var relative = path[matchedPrefix.Length..].TrimStart('/');
                var basePath = Path.Combine(
                    options.OutputDir, subfolder,
                    relative.Replace('/', Path.DirectorySeparatorChar));

                // Collect every non-texture export so the whole package is
                // written once, as a JSON array (list of dictionaries).
                var jsonExports = new List<object>();

                var textures = exports.OfType<UTexture2D>().ToArray();
                var multipleTextures = textures.Length > 1;

                foreach (var export in exports)
                {
                    if (export is UTexture2D texture)
                    {
                        var cTexture = texture.Decode(); // CTexture?, not SKBitmap
                        if (cTexture is null)
                        {
                            error = $"Failed to decode texture: {export.Name}";
                            continue;
                        }

                        var imageBytes = TextureEncoder.Encode(cTexture, ETextureFormat.Png, false, out var ext);

                        // If a package holds several textures, add the export
                        // name so they don't overwrite each other.
                        var texBase = multipleTextures
                            ? Path.Combine(
                                Path.GetDirectoryName(basePath)!,
                                $"{Path.GetFileNameWithoutExtension(basePath)}_{export.Name}")
                            : basePath;

                        var texOutPath = Path.ChangeExtension(texBase, $".{ext}");

                        Directory.CreateDirectory(Path.GetDirectoryName(texOutPath)!);
                        File.WriteAllBytes(texOutPath, imageBytes);

                        outPath = texOutPath;
                    }
                    else
                    {
                        jsonExports.Add(export);
                    }
                }

                if (jsonExports.Count > 0)
                {
                    var jsonOutPath = Path.ChangeExtension(basePath, ".json");
                    var fullJson = JsonConvert.SerializeObject(jsonExports, jsonSettings);

                    Directory.CreateDirectory(Path.GetDirectoryName(jsonOutPath)!);
                    File.WriteAllText(jsonOutPath, fullJson);

                    outPath = jsonOutPath;
                }

                if (error is not null)
                    failed++;
            }
            catch (Exception ex)
            {
                failed++;
                error = ex.Message;
            }

            progress?.Report(new ExportProgress(processed, total, failed, path, outPath, error));
        }

        return new ExportResult(processed, failed);
    }

    public ExportResult Run(ExportOptions options)
    {
        return RunAsync(options)
            .GetAwaiter()
            .GetResult();
    }
}