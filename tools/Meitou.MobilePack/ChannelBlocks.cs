using Meitou.Data.Textures;

namespace Meitou.MobilePack;

/// <summary>
/// Whole-image BC4 and BC5 encoders for the pack's single-channel sources (BC4 stays BC4, BC5 and RXGB normals become BC5's R-then-G
/// blocks, the same eight-value encoding as BC3's alpha block — docs/formats/dds.md "Block decoding"). BlockCompression has no
/// single-channel encoder; only the per-block step had to be copied (see <see cref="EncodeBlock"/>).
/// </summary>
static class ChannelBlocks
{
    /// <summary>
    /// The image's red channel as BC4 blocks (a BC4 source decodes to grey, so red carries its stored value).
    /// </summary>
    public static byte[] EncodeBc4(RgbaImage image) => Encode(image, channels: 1);

    /// <summary>
    /// The image's red and green channels as BC5 blocks (red first, then green, the order the decoder reads).
    /// </summary>
    public static byte[] EncodeBc5(RgbaImage image) => Encode(image, channels: 2);

    /// <summary>
    /// Each 4x4 block's <paramref name="channels"/> first channels as BC4 blocks, edge blocks repeating the last row and column
    /// (like <c>BlockCompression.Encode</c>, src/Meitou.Data/Textures/BlockCompression.cs:101); block rows in parallel.
    /// </summary>
    static byte[] Encode(RgbaImage image, int channels)
    {
        int w = image.Width, h = image.Height, bw = (w + 3) / 4, bh = (h + 3) / 4;
        var source = image.Pixels;
        var result = new byte[bw * bh * (channels == 2 ? 16 : 8)];

        Parallel.For(0, bh, by =>
        {
            Span<byte> values = stackalloc byte[16];
            for (int bx = 0; bx < bw; bx++)
            {
                for (int ch = 0; ch < channels; ch++)
                {
                    for (int y = 0; y < 4; y++)
                        for (int x = 0; x < 4; x++)
                        {
                            int sx = Math.Min(bx * 4 + x, w - 1), sy = Math.Min(by * 4 + y, h - 1);
                            values[y * 4 + x] = source[(sy * w + sx) * 4 + ch];
                        }

                    EncodeBlock(values, result.AsSpan((by * bw + bx) * (channels == 2 ? 16 : 8) + ch * 8, 8));
                }
            }
        });

        return result;
    }

    /// <summary>
    /// One BC4 block (eight-value mode: endpoints the block's maximum and minimum), indices to the nearest value. The step copied verbatim
    /// from <c>ImpostorEncoder.EncodeBc4Block</c> (src/Meitou.Game/Rendering/Impostors/ImpostorEncoder.cs:115) rather than referencing the
    /// game for those 30 lines: the mobile bake runs while the game assembly is being ported to Android, and AGENTS.md allows a deliberate
    /// copy that says which file it mirrors. If the game's version changes, decode-and-compare against <c>DdsDecoder.DecodeChannelBlock</c>
    /// catches the drift.
    /// </summary>
    static void EncodeBlock(ReadOnlySpan<byte> values, Span<byte> dst)
    {
        int lo = 255, hi = 0;
        foreach (byte v in values)
        {
            lo = Math.Min(lo, v);
            hi = Math.Max(hi, v);
        }

        dst.Clear();
        dst[0] = (byte)hi;
        dst[1] = (byte)lo;
        if (hi == lo) return;

        Span<int> palette = stackalloc int[8];
        palette[0] = hi;
        palette[1] = lo;
        for (int k = 1; k <= 6; k++) palette[1 + k] = ((7 - k) * hi + k * lo + 3) / 7;

        ulong indices = 0;
        for (int i = 0; i < 16; i++)
        {
            int best = 0, bestDistance = int.MaxValue;
            for (int p = 0; p < 8; p++)
            {
                int d = Math.Abs(values[i] - palette[p]);
                if (d < bestDistance) (best, bestDistance) = (p, d);
            }

            indices |= (ulong)best << (3 * i);
        }

        for (int i = 0; i < 6; i++) dst[2 + i] = (byte)(indices >> (8 * i));
    }
}
