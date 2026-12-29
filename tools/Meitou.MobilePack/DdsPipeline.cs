using Meitou.Data.Textures;

namespace Meitou.MobilePack;

/// <summary>
/// The <c>.dds</c> bake: decode the file's level 0, halve it to the file's cap from <see cref="Options.MaxSizeFor"/> (gui art keeps
/// its size) like the engine's own mip steps, and write
/// the same relative path back as a block-compressed single 2D texture with the full chain to 1 x 1 that the phone's GPU pass-through needs
/// (<c>WorldTextureCache.CanUploadCompressed</c>, src/Meitou.Game/Rendering/Frame/WorldTextureCache.cs:1457: BC1-BC5 or BC7, one image,
/// <c>MipCount == 1 + log2(max side)</c>). Channels are kept exactly as stored — the engine samples BCn and sRGB variants as stored
/// (docs/formats/dds.md), so the pipeline never gamma-shifts.
/// </summary>
static class DdsPipeline
{
    /// <summary>
    /// The format a source format bakes to (the family the same-size report line promises; the per-file answer for a BC1 with cut-out
    /// blocks, BC7 and uncompressed pixels waits for the decoded pixels, see <see cref="TargetFamily"/>).
    /// </summary>
    public static string PlanFamily(DdsFormat format) => format switch
    {
        DdsFormat.Bc1 => "BC1, or BC3 where it cut-outs",
        DdsFormat.Bc2 => "BC2→BC3",
        DdsFormat.Bc3 => "BC3",
        DdsFormat.Bc4 => "BC4",
        DdsFormat.Bc5 => "BC5",
        DdsFormat.Bc7 => "BC7→BC1/BC3 (no BC7 encoder)",
        DdsFormat.Rxgb => "RXGB→BC5",
        _ => "uncompressed→BC1/BC3",
    };

    /// <summary>
    /// Whether the phone already uploads <paramref name="dds"/> as stored: a pass-through block format, one 2D image, within
    /// <paramref name="maxSize"/>, and the full chain down to 1 x 1 (the same tests as <c>CanUploadCompressed</c>, cited above).
    /// </summary>
    public static bool PhoneFriendly(DdsFile dds, int maxSize) =>
        dds.Format is DdsFormat.Bc1 or DdsFormat.Bc2 or DdsFormat.Bc3 or DdsFormat.Bc4 or DdsFormat.Bc5 or DdsFormat.Bc7
        && !dds.IsCubemap && !dds.IsVolume && dds.ImageCount == 1
        && Math.Max(dds.Width, dds.Height) <= maxSize && FullChain(dds);

    /// <summary>
    /// Whether <paramref name="dds"/> carries its own full chain down to 1 x 1 (the count and the per-level sizes the engine's pass-through checks).
    /// </summary>
    public static bool FullChain(DdsFile dds) =>
        dds.MipCount == 1 + (int)Math.Log2(Math.Max(dds.Width, dds.Height)) && dds.Surfaces.Count == dds.MipCount;

    /// <summary>
    /// Bakes the job's <c>.dds</c> to <paramref name="outPath"/> (its same relative path under the pack) and returns the bytes written and
    /// the format conversion the report lists.
    /// </summary>
    public static (long Bytes, string Conversion) Bake(Job job, int maxSize, string outPath)
    {
        var dds = DdsReader.Read(File.ReadAllBytes(job.Source));
        var top = DdsDecoder.Decode(dds, 0, 0);
        var (family, conversion) = TargetFamily(dds, top);

        var resized = Pyramid.Shrink(top, maxSize);
        var levels = Pyramid.FullChain(resized);
        var blocks = levels.Select(level => Encode(level, family)).ToList();

        DdsWriter.Write(outPath, levels[0].Width, levels[0].Height, family, blocks);
        return (new FileInfo(outPath).Length, conversion);
    }

    /// <summary>
    /// The format to write: the source's family when it has an encoder (BC1 stays BC1 unless its blocks use the 1-bit cut-out the repo's
    /// BC1 encoder cannot write; BC4/BC5/RXGB normals keep their family); BC2, BC7 and uncompressed pixels go to BC3 where alpha matters
    /// and BC1 where it does not (the repo has no BC2 or BC7 encoder, docs/formats/dds.md's BC7 note).
    /// </summary>
    static (DdsFormat Family, string Conversion) TargetFamily(DdsFile dds, RgbaImage top) => dds.Format switch
    {
        DdsFormat.Bc1 => UsesCutout(dds) ? (DdsFormat.Bc3, "BC1 cut-out→BC3 (keep the 1-bit mask)") : (DdsFormat.Bc1, "BC1"),
        DdsFormat.Bc2 => (DdsFormat.Bc3, "BC2→BC3 (interpolated alpha for explicit 4-bit)"),
        DdsFormat.Bc3 => (DdsFormat.Bc3, "BC3"),
        DdsFormat.Bc4 => (DdsFormat.Bc4, "BC4"),
        DdsFormat.Bc5 => (DdsFormat.Bc5, "BC5"),
        DdsFormat.Rxgb => (DdsFormat.Bc5, "RXGB→BC5 (ATI2 normal, R and G blocks)"),
        DdsFormat.Bc7 => HasAlpha(top) ? (DdsFormat.Bc3, "BC7→BC3 (no BC7 encoder: quality cost)") : (DdsFormat.Bc1, "BC7→BC1 (no BC7 encoder, opaque)"),
        _ => HasAlpha(top) ? (DdsFormat.Bc3, "uncompressed→BC3") : (DdsFormat.Bc1, "uncompressed→BC1"),
    };

    /// <summary>
    /// The level's blocks in <paramref name="family"/>: BC1/BC3 through the repo's encoders
    /// (<see cref="BlockCompression.EncodeBc1"/> / <see cref="BlockCompression.EncodeBc3"/>), BC4/BC5 through the single-channel ones.
    /// </summary>
    static byte[] Encode(RgbaImage image, DdsFormat family) => family switch
    {
        DdsFormat.Bc1 => BlockCompression.EncodeBc1(image.Pixels, image.Width, image.Height),
        DdsFormat.Bc3 => BlockCompression.EncodeBc3(image.Pixels, image.Width, image.Height),
        DdsFormat.Bc4 => ChannelBlocks.EncodeBc4(image),
        _ => ChannelBlocks.EncodeBc5(image),
    };

    /// <summary>
    /// Whether any BC1 block of any level is in the 3-colour mode (<c>colour0 &lt;= colour1</c>, whose fourth code is transparent black):
    /// the file carries a cut-out the four-colour re-encode would drop (docs/formats/dds.md, "Block decoding").
    /// </summary>
    static bool UsesCutout(DdsFile dds)
    {
        foreach (var surface in dds.Surfaces)
        {
            var data = dds.SurfaceData(surface);
            for (int b = 0; b + 4 <= data.Length; b += 8)
            {
                ushort c0 = (ushort)(data[b] | data[b + 1] << 8), c1 = (ushort)(data[b + 2] | data[b + 3] << 8);
                if (c0 <= c1) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the decoded level 0's alpha is ever below 255 (gloss or transparency, docs/formats/dds.md "Channel conventions").
    /// </summary>
    static bool HasAlpha(RgbaImage image)
    {
        var pixels = image.Pixels;
        for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] != 255) return true;
        return false;
    }
}
