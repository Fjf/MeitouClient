using System.Buffers.Binary;
using Meitou.Data.Textures;

namespace Meitou.MobilePack;

/// <summary>
/// Writes a single 2D block-compressed <c>.dds</c> with the legacy FourCC header (docs/formats/dds.md "Layout"): a DX10 header would keep
/// the game's texture-quality rewrite from touching it (its listener only rewrites <c>DXT*</c> FourCCs,
/// <c>TextureQuality.DropTopMips</c>, src/Meitou.Data/Textures/TextureQuality.cs:120), and the phone can apply its own quality on top of a
/// baked pack. Surfaces follow the engine's layout rule: level <c>n</c> is <c>max(1, w >> n) x max(1, h >> n)</c>, whole chain first.
/// </summary>
static class DdsWriter
{
    /// <summary>
    /// DDS_HEADER.flags the writer sets: caps, height, width, pixel format, a valid mip count and the compressed row size
    /// (docs/formats/dds.md's flag list; the reader recomputes sizes and ignores <c>pitchOrLinearSize</c>).
    /// </summary>
    const uint Flags = 0x1 | 0x2 | 0x4 | 0x1000 | 0x20000 | 0x80000;

    /// <summary>
    /// DDS_HEADER.caps: DDSCAPS_TEXTURE, plus DDSCAPS_COMPLEX | DDSCAPS_MIPMAP (0x8 | 0x4000) when the file has more than one level.
    /// </summary>
    const uint CapsTexture = 0x1000, CapsMip = 0x8 | 0x4000;

    /// <summary>
    /// Writes the file at <paramref name="path"/>: 128 bytes of header, then one 4x4-block surface per level of <paramref name="blocks"/>
    /// (level 0 first), in <paramref name="family"/>.
    /// </summary>
    public static void Write(string path, int width, int height, DdsFormat family, IReadOnlyList<byte[]> blocks)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);

        Span<byte> head = stackalloc byte[128];
        BinaryPrimitives.WriteUInt32LittleEndian(head, DdsReader.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(head[4..], 124);
        BinaryPrimitives.WriteUInt32LittleEndian(head[8..], Flags);
        BinaryPrimitives.WriteInt32LittleEndian(head[12..], height);
        BinaryPrimitives.WriteInt32LittleEndian(head[16..], width);
        BinaryPrimitives.WriteInt32LittleEndian(head[20..], blocks[0].Length);
        BinaryPrimitives.WriteInt32LittleEndian(head[28..], blocks.Count);
        BinaryPrimitives.WriteInt32LittleEndian(head[76..], 32);
        BinaryPrimitives.WriteUInt32LittleEndian(head[80..], 0x4);
        WriteFourCc(head[84..], family);
        BinaryPrimitives.WriteUInt32LittleEndian(head[108..], CapsTexture | (blocks.Count > 1 ? CapsMip : 0));
        file.Write(head);

        foreach (var block in blocks) file.Write(block);
    }

    /// <summary>
    /// The FourCC the format is stored under, as the base game's files keep them (the reader's
    /// <c>FourCcFormat</c>, src/Meitou.Data/Textures/DdsReader.cs:263, maps these back).
    /// </summary>
    static void WriteFourCc(Span<byte> at, DdsFormat family)
    {
        ReadOnlySpan<byte> cc = family switch
        {
            DdsFormat.Bc1 => "DXT1"u8,
            DdsFormat.Bc3 => "DXT5"u8,
            DdsFormat.Bc4 => "ATI1"u8,
            _ => "ATI2"u8,
        };

        cc.CopyTo(at);
    }
}
