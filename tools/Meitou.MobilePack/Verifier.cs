using Meitou.Content;
using Meitou.Data.Textures;

namespace Meitou.MobilePack;

/// <summary>
/// <c>--verify</c>: reopens the baked <c>.dds</c> with the repo's own reader and checks the engine's pass-through contract — a BCn the
/// GPU takes as stored, one 2D image, and the full chain down to 1 x 1 (<c>WorldTextureCache.CanUploadCompressed</c>,
/// src/Meitou.Game/Rendering/Frame/WorldTextureCache.cs:1457) — plus, when the install is reachable, that each file's format family is
/// the one the bake promised for its source. A few files are also decoded end to end.
/// </summary>
static class Verifier
{
    /// <summary>
    /// The format families the bake may write for each source format (the table <c>DdsPipeline.TargetFamily</c> applies per file).
    /// </summary>
    static readonly Dictionary<DdsFormat, DdsFormat[]> FamilyMap = new()
    {
        [DdsFormat.Bc1] = [DdsFormat.Bc1, DdsFormat.Bc3],
        [DdsFormat.Bc2] = [DdsFormat.Bc3],
        [DdsFormat.Bc3] = [DdsFormat.Bc3],
        [DdsFormat.Bc4] = [DdsFormat.Bc4],
        [DdsFormat.Bc5] = [DdsFormat.Bc5],
        [DdsFormat.Rxgb] = [DdsFormat.Bc5],
        [DdsFormat.Bc7] = [DdsFormat.Bc1, DdsFormat.Bc3],
        [DdsFormat.Uncompressed] = [DdsFormat.Bc1, DdsFormat.Bc3],
    };

    /// <summary>
    /// Verifies every baked <c>.dds</c> under <see cref="Options.VerifyDirectory"/>; prints one line each, a PASS/FAIL summary, and
    /// returns 0 when all pass.
    /// </summary>
    public static int Run(Options o)
    {
        string root = o.VerifyDirectory!;
        if (!Directory.Exists(root))
        {
            Console.Error.WriteLine($"No such directory: {root}");
            return 1;
        }

        var files = Directory.EnumerateFiles(root, "*.dds", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0)
        {
            Console.Error.WriteLine($"No baked .dds under {root}.");
            return 1;
        }

        GameInstall? install;
        try
        {
            install = o.Install is null ? GameInstall.Locate() : GameInstall.Open(o.Install);
        }
        catch (Exception e) when (e is DirectoryNotFoundException or ArgumentException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Source-family check off: {e.Message}");
            install = null;
        }

        int decodesLeft = o.DecodeChecks, passed = 0;

        foreach (string file in files)
        {
            if (Check(file, install, root, ref decodesLeft) is { } problem) Console.WriteLine($"FAIL {file}: {problem}");
            else passed++;
        }

        Console.WriteLine($"\n{(passed == files.Count ? "PASS" : "FAIL")}: {passed}/{files.Count} baked .dds pass the phone contract");
        return passed == files.Count ? 0 : 1;
    }

    /// <summary>
    /// One baked file: its headers against the pass-through contract, its family against its source's, and (for the first few) a full
    /// decode of the largest and smallest level. Returns the problem, or null when the file passes.
    /// </summary>
    static string? Check(string path, GameInstall? install, string modRoot, ref int decodesLeft)
    {
        DdsFile baked;
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            baked = DdsReader.ReadLayout(handle);
        }
        catch (Exception e) when (e is DdsFormatException or IOException or ArgumentException)
        {
            return $"not readable by DdsReader: {e.Message}";
        }

        if (baked.IsCubemap || baked.IsVolume || baked.ImageCount != 1) return "not a single 2D image";
        if (baked.Format is not (DdsFormat.Bc1 or DdsFormat.Bc2 or DdsFormat.Bc3 or DdsFormat.Bc4 or DdsFormat.Bc5 or DdsFormat.Bc7))
            return $"{baked.Format} is not a GPU pass-through format";
        if (!DdsPipeline.FullChain(baked))
            return $"no full chain: {baked.MipCount} mips for {baked.Width}x{baked.Height} (want {1 + (int)Math.Log2(Math.Max(baked.Width, baked.Height))}, {baked.Surfaces.Count} surfaces)";

        if (install is not null && FamilyProblem(path, install, modRoot, baked.Format) is { } family) return family;

        if (decodesLeft > 0)
        {
            decodesLeft--;
            return Decode(path);
        }

        return null;
    }

    /// <summary>
    /// Whether the baked file's source, found at the same relative path under the install's <c>data\</c>, maps to this family (the
    /// bake's table); files with no source under <c>data\</c> (a mod's own, or a skipped folder) are only checked against the contract.
    /// </summary>
    static string? FamilyProblem(string bakedPath, GameInstall install, string modRoot, DdsFormat bakedFormat)
    {
        if (!bakedPath.StartsWith(modRoot, StringComparison.OrdinalIgnoreCase)) return null;
        string source = Path.Combine(install.DataDirectory, Path.GetRelativePath(modRoot, bakedPath));
        if (Path.GetExtension(source).ToLowerInvariant() != ".dds" || !File.Exists(source)) return null;

        DdsFormat sourceFormat;
        try
        {
            using var handle = File.OpenHandle(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            sourceFormat = DdsReader.ReadLayout(handle).Format;
        }
        catch (Exception e) when (e is DdsFormatException or IOException or ArgumentException)
        {
            return $"source {Path.GetRelativePath(install.DataDirectory, source)} unreadable: {e.Message}";
        }

        return FamilyMap.TryGetValue(sourceFormat, out var allowed) && !allowed.Contains(bakedFormat)
            ? $"source {sourceFormat} must bake to {string.Join('/', allowed)}, found {bakedFormat}"
            : null;
    }

    /// <summary>
    /// Reads the file whole (the layout check only held its headers) and decodes its largest and smallest level, checking the decoded
    /// sizes against the layout.
    /// </summary>
    static string? Decode(string path)
    {
        try
        {
            var file = DdsReader.Read(File.ReadAllBytes(path));
            var full = DdsDecoder.Decode(file, 0, 0);
            var last = DdsDecoder.Decode(file, 0, file.MipCount - 1);
            var small = file.Surfaces[^1];
            return full.Width == file.Width && full.Height == file.Height && last.Width == small.Width && last.Height == small.Height
                ? null
                : "decoded sizes do not match the layout";
        }
        catch (Exception e) when (e is DdsFormatException or ArgumentException)
        {
            return $"decode failed: {e.Message}";
        }
    }
}
