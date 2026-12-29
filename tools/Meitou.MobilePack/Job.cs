using Meitou.Data.Textures;

namespace Meitou.MobilePack;

/// <summary>
/// What one texture file got planned to: baked into the pack, left in the base install, or skipped with a reason.
/// </summary>
enum JobAction
{
    /// <summary>
    /// Re-encode the <c>.dds</c> into the pack (shrunk to the file's cap from <see cref="Options.MaxSizeFor"/> where one applies, full
    /// mip chain, phone-friendly block format).
    /// </summary>
    BakeDds,

    /// <summary>
    /// Resize and re-encode the <c>.png</c> or <c>.tga</c> into the pack; gui images are never resized and so never bake.
    /// </summary>
    BakeImage,

    /// <summary>
    /// Leave the file to the base install: it is already phone-friendly (a compressed single 2D <c>.dds</c> with a full chain, or an image
    /// within the cap for its path, see <see cref="Options.MaxSizeFor"/>; gui art has no cap and always stays whole).
    /// </summary>
    LeaveBase,

    /// <summary>
    /// Skip the file: it stays in the base install and the pack says why (a cubemap, an unsupported container, an unreadable header).
    /// </summary>
    Skip,
}

/// <summary>
/// One texture file the walk found, with its plan.
/// </summary>
sealed record Job
{
    /// <summary>
    /// The file's path under the install's <c>data\</c>; the pack writes its baked copy to the same relative path
    /// (<c>mods\MeitouMobilePack\&lt;relative&gt;</c>), which is how a loose-file mod's replacement is found: the game cuts record
    /// paths to the bare name and the last enabled mod's copy wins (docs/formats/overview.md "Resource lookup and mod overrides").
    /// </summary>
    public required string Relative { get; init; }

    /// <summary>
    /// The file's full path in the install (never written to).
    /// </summary>
    public required string Source { get; init; }

    /// <summary>
    /// The file's size on disk.
    /// </summary>
    public required long SourceBytes { get; init; }

    /// <summary>
    /// The lowercase extension (the container the baked copy keeps).
    /// </summary>
    public required string Extension { get; init; }

    /// <summary>
    /// What to do with the file.
    /// </summary>
    public required JobAction Action { get; init; }

    /// <summary>
    /// The <c>.dds</c>' headers and surface layout, read without its pixels (the bake's decode target).
    /// </summary>
    public DdsFile? Layout { get; init; }

    /// <summary>
    /// The image's width and height from its header (the <c>.dds</c>' top level when it has a <see cref="Layout"/>).
    /// </summary>
    public int Width { get; init; }

    /// <summary>
    /// The image's height (0 unset; the <c>.dds</c>' top level when it has a <see cref="Layout"/>).
    /// </summary>
    public int Height { get; init; }

    /// <summary>
    /// Why the file was skipped (see <see cref="JobAction.Skip"/>).
    /// </summary>
    public string? Reason { get; init; }

    /// <summary>
    /// The <see cref="JobAction.BakeDds"/> plan of the file at <paramref name="path"/>: its layout read from the headers alone, left in the
    /// base when the phone's GPU can already take it as stored, skipped when it is a cubemap, volume or array the bake does not touch
    /// (<see cref="DdsPipeline.PhoneFriendly"/>).
    /// </summary>
    public static Job PlanDds(string path, string relative, long sourceBytes, int maxSize)
    {
        DdsFile layout;
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            layout = DdsReader.ReadLayout(handle);
        }
        catch (Exception e) when (e is DdsFormatException or IOException or ArgumentException)
        {
            return Skipped(relative, path, sourceBytes, ".dds", $"unreadable .dds: {e.Message}");
        }

        var baseJob = new Job
        {
            Relative = relative, Source = path, SourceBytes = sourceBytes, Extension = ".dds", Layout = layout,
            Width = layout.Width, Height = layout.Height, Action = JobAction.LeaveBase, // replaced by the decision below
        };

        if (layout.IsCubemap || layout.IsVolume || layout.ImageCount != 1)
            return baseJob with { Action = JobAction.Skip, Reason = "cubemap, volume or texture array (stays in the base install)" };

        return baseJob with
        {
            Action = DdsPipeline.PhoneFriendly(layout, maxSize) ? JobAction.LeaveBase : JobAction.BakeDds,
        };
    }

    /// <summary>
    /// The <see cref="JobAction.BakeImage"/> / <see cref="JobAction.LeaveBase"/> / skip plan of a header-read image: big ones bake
    /// (png and tga only, the repo has no jpeg or bmp encoder), small ones stay in the base install.
    /// </summary>
    public static Job PlanImage(string path, string relative, long sourceBytes, string extension, int width, int height, int maxSize)
    {
        var baseJob = new Job
        {
            Relative = relative, Source = path, SourceBytes = sourceBytes, Extension = extension, Width = width, Height = height,
            Action = JobAction.LeaveBase, // replaced by the decision below
        };

        if (Math.Max(width, height) <= maxSize) return baseJob with { Action = JobAction.LeaveBase };
        if (extension is not (".png" or ".tga"))
            return baseJob with { Action = JobAction.Skip, Reason = $"{extension} larger than --max-size and the repo has no {extension} encoder" };

        return baseJob with { Action = JobAction.BakeImage };
    }

    /// <summary>
    /// A file the bake leaves where it is.
    /// </summary>
    public static Job Skipped(string relative, string source, long sourceBytes, string extension, string reason) => new()
    {
        Relative = relative, Source = source, SourceBytes = sourceBytes, Extension = extension, Action = JobAction.Skip, Reason = reason,
    };

    /// <summary>
    /// Bytes the file's absence costs a phone install that keeps the pack (0 until it is baked).
    /// </summary>
    public long PackBytes { get; set; }

    /// <summary>
    /// The report's action label (with the format the dry run can tell from the headers alone).
    /// </summary>
    public string Category => Action switch
    {
        JobAction.BakeDds => "dds re-encode (" + DdsPipeline.PlanFamily(Layout!.Format) + ")",
        JobAction.BakeImage => Extension.TrimStart('.') + " resize",
        JobAction.LeaveBase => Extension == ".dds" ? "dds left in base (already phone-friendly)" : Extension.TrimStart('.') + " left in base (within max-size)",
        _ => "skipped: " + Reason,
    };
}
