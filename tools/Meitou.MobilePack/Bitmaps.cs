using System.Buffers.Binary;
using Meitou.Data.Textures;

namespace Meitou.MobilePack;

/// <summary>
/// The non-DDS images: their sizes from headers alone (so a --dry-run never decodes the 8192² overlay master), their bake through the
/// repo's decoders and <see cref="PngWriter"/>, and the one writer the repo lacks (uncompressed TGA). PNG bakes keep no mip chain on
/// purpose: the engine blits an RGBA8 texture's chain on the GPU (<c>WorldTextureCache.DescOf</c>, the RGBA8 branch), unlike a DDS it
/// uploads as stored (docs/formats/dds.md).
/// </summary>
static class Bitmaps
{
    /// <summary>
    /// The image's width and height read from its container header, or null when the file is too short or the header unreadable.
    /// </summary>
    public static (int Width, int Height)? Dimensions(string path, string extension) => extension switch
    {
        ".png" => PngDimensions(path),
        ".tga" => TgaDimensions(path),
        ".jpg" or ".jpeg" => JpegDimensions(path),
        ".bmp" => BmpDimensions(path),
        _ => null,
    };

    /// <summary>
    /// The image at <paramref name="job"/> decoded, halved to <paramref name="maxSize"/>, and re-encoded at 8-bit RGBA into the pack at
    /// <paramref name="outPath"/> (png through <see cref="PngWriter"/>, tga through <see cref="WriteTga"/>); the bytes written.
    /// </summary>
    public static long Bake(Job job, int maxSize, string outPath)
    {
        var bytes = File.ReadAllBytes(job.Source);
        var image = job.Extension == ".tga" ? DecodeTga(bytes) : TextureLoader.LoadImage(bytes);
        var resized = Pyramid.Shrink(image, maxSize);

        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        if (job.Extension == ".tga") WriteTga(outPath, resized);
        else PngWriter.Write(outPath, resized.Width, resized.Height, resized.Pixels);

        return new FileInfo(outPath).Length;
    }

    /// <summary>
    /// A TGA through the repo's reader (it pins the origin bit and the RLE the base and its mods use); StbImageSharp for a type it refuses.
    /// </summary>
    static RgbaImage DecodeTga(byte[] bytes)
    {
        try
        {
            return TgaReader.Read(bytes);
        }
        catch (Exception e) when (e is NotSupportedException or FormatException)
        {
            return TextureLoader.LoadImage(bytes);
        }
    }

    /// <summary>
    /// Writes the image as an uncompressed 32-bit true-colour TGA (type 2, rows top-down, BGRA): what the base game's own TGAs are
    /// (<see cref="TgaReader"/> reads them). RLE (type 10) would save bytes; the pack's TGAs are a handful of files.
    /// </summary>
    static void WriteTga(string path, RgbaImage image)
    {
        using var file = File.Create(path);
        Span<byte> head = stackalloc byte[18];
        head[2] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(head[12..], (ushort)image.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(head[14..], (ushort)image.Height);
        head[16] = 32;
        head[17] = 0x28; // origin top-left, 8 alpha bits
        file.Write(head);

        var pixels = image.Pixels;
        var row = new byte[image.Width * 4];
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                int s = (y * image.Width + x) * 4;
                row[x * 4] = pixels[s + 2];
                row[x * 4 + 1] = pixels[s + 1];
                row[x * 4 + 2] = pixels[s];
                row[x * 4 + 3] = pixels[s + 3];
            }

            file.Write(row);
        }
    }

    /// <summary>
    /// The PNG's IHDR size (two big-endian uint32s at byte 16, after the 8-byte signature and the chunk length and type), null unless the
    /// signature matches.
    /// </summary>
    static (int, int)? PngDimensions(string path)
    {
        if (FileHead(path, 29) is not { Length: >= 29 } head) return null;
        return head[0] != 0x89 || head[1] != (byte)'P' || head[2] != (byte)'N' || head[3] != (byte)'G' ? null : Be32Pair(head, 16);
    }

    /// <summary>
    /// The TGA's size (little-endian at byte 12; <see cref="TgaReader"/>'s offsets, src/Meitou.Data/Textures/TgaReader.cs:18).
    /// </summary>
    static (int, int)? TgaDimensions(string path)
    {
        if (FileHead(path, 18) is not { Length: >= 18 } head) return null;
        int w = head[12] | head[13] << 8, h = head[14] | head[15] << 8;
        return w > 0 && h > 0 ? (w, h) : null;
    }

    /// <summary>
    /// The JPEG's size: the first start-of-frame segment (markers 0xC0-0xCF except DHT, JPEG and DAC), whose payload is precision, then
    /// height, then width, all big-endian.
    /// </summary>
    static (int, int)? JpegDimensions(string path)
    {
        if (FileHead(path, 128 * 1024) is not { } head || head.Length < 4 || head[0] != 0xFF || head[1] != 0xD8) return null;

        int i = 2;
        while (i + 9 < head.Length)
        {
            if (head[i] != 0xFF)
            {
                i++;
                continue;
            }

            if (head[i + 1] is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                int height = head[i + 5] << 8 | head[i + 6], width = head[i + 7] << 8 | head[i + 8];
                return width > 0 && height > 0 ? (width, height) : null;
            }

            int length = head[i + 2] << 8 | head[i + 3]; // segment lengths are big-endian, like everything in a JPEG
            if (length < 2) return null;
            i += 2 + length;
        }

        return null;
    }

    /// <summary>
    /// The BMP's size (little-endian at byte 18, the height possibly negative for a bottom-up image).
    /// </summary>
    static (int, int)? BmpDimensions(string path)
    {
        if (FileHead(path, 26) is not { Length: >= 26 } head || head[0] != (byte)'B' || head[1] != (byte)'M') return null;
        int w = BinaryPrimitives.ReadInt32LittleEndian(head[18..]), h = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(head[22..]));
        return w > 0 && h > 0 ? (w, h) : null;
    }

    /// <summary>
    /// The file's first <paramref name="count"/> bytes; fewer (still returned) when the file is shorter, null when it cannot be read at all.
    /// </summary>
    static byte[]? FileHead(string path, int count)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var head = new byte[(int)Math.Min(count, RandomAccess.GetLength(handle))];
            int read = 0;
            while (read < head.Length)
            {
                int n = RandomAccess.Read(handle, head.AsSpan(read), read);
                if (n == 0) return null;
                read += n;
            }

            return head;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The big-endian pair of uint32s at <paramref name="at"/> (an IHDR's width and height), null when either is 0.
    /// </summary>
    static (int, int)? Be32Pair(byte[] head, int at)
    {
        int a = head[at] << 24 | head[at + 1] << 16 | head[at + 2] << 8 | head[at + 3];
        int b = head[at + 4] << 24 | head[at + 5] << 16 | head[at + 6] << 8 | head[at + 7];
        return a > 0 && b > 0 ? (a, b) : null;
    }
}
