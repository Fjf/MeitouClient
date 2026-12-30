using System.Buffers;
using ZstdNet;

namespace Meitou.Simulation.Replication;

/// <summary>
/// A segment's payload as it goes on the wire: the bytes the encoders made, or those packed with <see cref="SegmentPacking"/>.
/// </summary>
/// <param name="Bytes">What goes on the wire.</param>
/// <param name="IsPacked">Whether <paramref name="Bytes"/> are packed (the segment's kind byte says so).</param>
public sealed record PackedSegment(ReadOnlyMemory<byte> Bytes, bool IsPacked);

/// <summary>
/// Packs a segment once for all clients that share it. The unpacked length (varint) precedes a single Zstandard frame.
/// </summary>
public static class SegmentPacking
{
    /// <summary>
    /// The shortest payload tried by the default packer (keyframes).
    /// </summary>
    public const int MinLength = 512;

    /// <summary>
    /// The longest unpacked payload a reader takes (the transport's message limit).
    /// </summary>
    public const int MaxUnpacked = 8 * 1024 * 1024;

    /// <summary>
    /// Small zone deltas recur every send, including those rebased for a client.
    /// </summary>
    const int DeltaMinLength = 256;

    /// <summary>
    /// A native compression context reused by its worker across sends. Its level-one options are made with the first compressor of a thread,
    /// never with the class: their own construction reaches into the native library, and a class whose initializer throws is unusable from then on.
    /// </summary>
    [ThreadStatic]
    static Compressor? s_compressor;

    /// <summary>
    /// A native decompression context reused by its reader across frames.
    /// </summary>
    [ThreadStatic]
    static Decompressor? s_decompressor;

    /// <summary>
    /// A payload is kept packed when it is under this share of its length (percent).
    /// </summary>
    const int WorthPercent = 90;

    /// <summary>
    /// Whether the native Zstandard library is missing (the Android package ships no <c>libzstd.so</c>): payloads then go on the wire as they
    /// are, and a packed one cannot be read. Probed once, at the first compression attempt, never again.
    /// </summary>
    static bool s_zstdMissing;

    /// <summary>
    /// <paramref name="bytes"/> packed when that makes them clearly smaller, else as they are.
    /// </summary>
    public static PackedSegment Pack(byte[] bytes) => Pack(bytes, MinLength);

    /// <summary>
    /// Packs a change from the preceding send or a client's older baseline.
    /// </summary>
    internal static PackedSegment PackDelta(byte[] bytes) => Pack(bytes, DeltaMinLength);

    /// <summary>
    /// Tries the chosen compression settings and keeps the original bytes if the saving is too small — or when the native library is missing
    /// (<see cref="s_zstdMissing"/>), which the first such throw records once.
    /// </summary>
    static PackedSegment Pack(byte[] bytes, int minimum)
    {
        if (bytes.Length < minimum || s_zstdMissing) return new PackedSegment(bytes, false);

        try
        {
            return PackCompressed(bytes);
        }
        catch (Exception e) when (e is DllNotFoundException or TypeInitializationException { InnerException: DllNotFoundException })
        {
            s_zstdMissing = true;
            Console.WriteLine("zstd      the native library is missing: segments go on the wire unpacked");
            return new PackedSegment(bytes, false);
        }
    }

    /// <summary>
    /// The payload <paramref name="bytes"/> packed, by the default packer's settings; the scratch array comes from the pool.
    /// </summary>
    static PackedSegment PackCompressed(byte[] bytes)
    {
        int maxLength = WireWriter.VarUIntLength((ulong)bytes.Length) + Compressor.GetCompressBound(bytes.Length);
        var scratch = ArrayPool<byte>.Shared.Rent(maxLength);
        try
        {
            int head = WriteVarUInt(scratch, bytes.Length);
            var compressor = s_compressor ??= new Compressor(new CompressionOptions(1));   // level one keeps compression work low on the fan-out threads
            int written = compressor.Wrap(bytes, scratch.AsSpan(head));

            int total = head + written;
            if (total * 100 >= bytes.Length * WorthPercent) return new PackedSegment(bytes, false);

            var packed = new byte[total];
            scratch.AsSpan(0, total).CopyTo(packed);
            return new PackedSegment(packed, true);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(scratch);
        }
    }

    /// <summary>
    /// The payload <paramref name="packed"/> was made from. Throws <see cref="WireException"/> for bytes that are not a packed payload.
    /// </summary>
    public static byte[] Unpack(ReadOnlySpan<byte> packed)
    {
        int at = 0;
        ulong length = ReadVarUInt(packed, ref at);
        if (length > MaxUnpacked) throw new WireException("A packed segment unpacks to more than the message limit.");

        var bytes = new byte[(int)length];
        try
        {
            var decompressor = s_decompressor ??= new Decompressor();
            int written = decompressor.Unwrap(packed[at..], bytes.AsSpan(), bufferSizePrecheck: false);
            if (written != bytes.Length) throw new WireException("A packed segment does not unpack to its length.");
        }
        catch (ZstdException)
        {
            throw new WireException("Invalid Zstandard segment.");
        }
        catch (Exception e) when (e is DllNotFoundException or TypeInitializationException { InnerException: DllNotFoundException })
        {
            // A peer compressed what this platform cannot read (no native library): the wire's own failure, not the thread's.
            s_zstdMissing = true;
            throw new WireException("A packed segment cannot be read without the native Zstandard library.");
        }

        return bytes;
    }

    /// <summary>
    /// Writes <paramref name="value"/> as a varint at the start of <paramref name="into"/>; returns its length.
    /// </summary>
    static int WriteVarUInt(byte[] into, int value)
    {
        int at = 0;
        uint rest = (uint)value;

        while (rest >= 0x80)
        {
            into[at++] = (byte)(rest | 0x80);
            rest >>= 7;
        }
        into[at++] = (byte)rest;

        return at;
    }

    /// <summary>
    /// Reads a varint of <paramref name="span"/> at <paramref name="at"/>.
    /// </summary>
    static ulong ReadVarUInt(ReadOnlySpan<byte> span, ref int at)
    {
        ulong value = 0;

        for (int shift = 0; shift < 35; shift += 7)
        {
            if (at >= span.Length) throw new WireException("A packed segment ends inside its length.");

            byte b = span[at++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
        }

        throw new WireException("The length of a packed segment is too long.");
    }
}
