using System.IO;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.MappingsProvider.Jmap;

using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Misc; // for FGuid
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion.Textures;
using CUE4Parse_Conversion.Options;
using ConversionOptions = CUE4Parse_Conversion.Options.ExportOptions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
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
        var jsonSerializer = JsonSerializer.Create(jsonSettings);
        var errorLog = new List<string>();

        // CUE4Parse-Conversion's own options (not our ExportOptions record).
        var conversionOptions = new ConversionOptions(textureFormat: ETextureFormat.Png);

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

            var errors = new List<string>();

            try
            {
                var package = provider.LoadPackage(path);
                var exports = package.GetExports().ToArray();

                var subfolder = matchedPrefix.TrimEnd('/').Split('/').Last();
                var relative = path[matchedPrefix.Length..].TrimStart('/');
                var basePath = Path.Combine(
                    options.OutputDir, subfolder,
                    relative.Replace('/', Path.DirectorySeparatorChar));

                // Every non-texture export (and any texture that fails to decode)
                // goes into one JSON array per package (list of dictionaries).
                var jsonExports = new JArray();

                var multipleTextures = exports.OfType<UTexture2D>().Count() > 1;

                foreach (var export in exports)
                {
                    if (export is UTexture2D texture)
                    {
                        try
                        {
                            var cTexture = texture.Decode(conversionOptions); // CTexture?, not SKBitmap
                            if (cTexture is null)
                                throw new InvalidOperationException("Decode returned null");

                            var imageBytes = TextureEncoder.Encode(cTexture, conversionOptions, out var ext);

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
                            continue;
                        }
                        catch (Exception ex)
                        {
                            // Don't lose it: fall through and keep its metadata as JSON.
                            errors.Add($"Texture {export.Name}: {ex.Message}");
                        }
                    }

                    // Serialize each export on its own, so one bad export can't
                    // wipe out the rest of the package.
                    try
                    {
                        jsonExports.Add(JToken.FromObject(export, jsonSerializer));
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"Export {export.Name} ({export.ExportType}): {ex.Message}");
                        jsonExports.Add(new JObject
                        {
                            ["Type"] = export.ExportType,
                            ["Name"] = export.Name,
                            ["ExportError"] = ex.Message,
                        });
                    }
                }

                if (jsonExports.Count > 0)
                {
                    var jsonOutPath = Path.ChangeExtension(basePath, ".json");

                    Directory.CreateDirectory(Path.GetDirectoryName(jsonOutPath)!);
                    File.WriteAllText(jsonOutPath, jsonExports.ToString(Formatting.Indented));

                    outPath = jsonOutPath;
                }
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
            }

            if (errors.Count > 0)
            {
                failed++;
                error = string.Join(" | ", errors);
                errorLog.Add($"{path}\t{error}");
            }

            progress?.Report(new ExportProgress(processed, total, failed, path, outPath, error));
        }

        // Full list of everything that went wrong, so nothing is lost in console scroll.
        var errorLogPath = Path.Combine(options.OutputDir, "_export_errors.tsv");
        if (errorLog.Count > 0)
            File.WriteAllLines(errorLogPath, errorLog);
        else if (File.Exists(errorLogPath))
            File.Delete(errorLogPath);

        return new ExportResult(processed, failed);
    }

    public ExportResult Run(ExportOptions options)
    {
        return RunAsync(options)
            .GetAwaiter()
            .GetResult();
    }
}