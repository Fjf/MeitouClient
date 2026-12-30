using Meitou.Data.Textures;

namespace Meitou.MobilePack;

/// <summary>
/// The resize the pack uses: repeated exact 2 x 2 box halvings — the mip pyramid step, so a bake at 1024 is the same image the engine
/// itself samples one level down when it gimps a texture (its DDS chain halves the same way, docs/formats/dds.md "Layout": level
/// <c>n</c> is <c>max(1, w >> n)</c>). No dependency, and every power-of-two side stays power-of-two — a normal map can never end up
/// non-power-of-two through here.
/// </summary>
static class Pyramid
{
    /// <summary>
    /// <paramref name="image"/> halved until its longest side is at most <paramref name="maxSize"/> (unchanged when it already is).
    /// </summary>
    public static RgbaImage Shrink(RgbaImage image, int maxSize)
    {
        while (Math.Max(image.Width, image.Height) > maxSize) image = BoxHalf(image);
        return image;
    }

    /// <summary>
    /// <paramref name="top"/> and every smaller level down to 1 x 1 — the level count and per-level sizes of the chain a DDS pass-through
    /// upload needs (<c>1 + log2(max side)</c>, <c>WorldTextureCache.CanUploadCompressed</c>).
    /// </summary>
    public static List<RgbaImage> FullChain(RgbaImage top)
    {
        var levels = new List<RgbaImage> { top };
        while (Math.Max(levels[^1].Width, levels[^1].Height) > 1) levels.Add(BoxHalf(levels[^1]));
        return levels;
    }

    /// <summary>
    /// The image one level down: each pixel the average of its 2 x 2 source pixels, the footprint clamped at an odd edge; rows in parallel.
    /// </summary>
    static RgbaImage BoxHalf(RgbaImage image)
    {
        int w = image.Width, h = image.Height, nw = Math.Max(1, w >> 1), nh = Math.Max(1, h >> 1);
        var source = image.Pixels;
        var result = new RgbaImage(nw, nh);
        var target = result.Pixels;

        Parallel.For(0, nh, y =>
        {
            int y0 = Math.Min(2 * y, h - 1), y1 = Math.Min(2 * y + 1, h - 1);
            for (int x = 0; x < nw; x++)
            {
                int x0 = Math.Min(2 * x, w - 1), x1 = Math.Min(2 * x + 1, w - 1);
                int a = (y0 * w + x0) * 4, b = (y0 * w + x1) * 4, c = (y1 * w + x0) * 4, d = (y1 * w + x1) * 4;
                var at = (y * nw + x) * 4;
                for (int ch = 0; ch < 4; ch++)
                    target[at + ch] = (byte)((source[a + ch] + source[b + ch] + source[c + ch] + source[d + ch] + 2) / 4);
            }
        });

        return result;
    }
}
