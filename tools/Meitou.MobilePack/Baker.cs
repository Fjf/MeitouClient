using System.Diagnostics;
using Meitou.Content;
using Meitou.Data.Fcs;
using Meitou.Data.Textures;

namespace Meitou.MobilePack;

/// <summary>
/// Walks the install's <c>data\</c>, plans every texture, bakes the pack under <see cref="Options.Out"/>, and reports it.
/// The install is only ever opened for reading.
/// </summary>
static class Baker
{
    /// <summary>
    /// The mod folder's name inside the pack.
    /// </summary>
    public const string ModName = "MeitouMobilePack";

    /// <summary>
    /// Directory segments whose whole subtree the walk never enters: audio and the editor stay out of the pack's job (they are not art to
    /// replace, and the phone drops them separately); workshop and locale paths and the game-written <c>icons</c> pictures as well —
    /// the mod scan the engine itself does skips locale and translations too (docs/formats/overview.md "Resource lookup and mod overrides").
    /// </summary>
    internal static readonly string[] SkippedDirectories = ["audio", "editor", "workshop", "locale", "icons"];

    /// <summary>
    /// The extensions that are art the pack can act on; every other file (meshes, scripts, <c>.hkt</c>, fonts, <c>.tif</c>, world data)
    /// is simply not a candidate and stays in the base install.
    /// </summary>
    static readonly string[] TextureExtensions = [".dds", ".png", ".tga", ".jpg", ".jpeg", ".bmp"];

    /// <summary>
    /// Semaphore permits ≈ live decoded pixels (one per 2 megapixels), capped: one 8192² overlay master alone takes most of it.
    /// </summary>
    const int GateCapacity = 24;

    /// <summary>
    /// Runs the bake (or plans it, with --dry-run); the exit code is 1 when the bake failed files or the install is missing.
    /// </summary>
    public static int Run(Options o)
    {
        if (Locate(o) is not { } install) return 1;
        Console.WriteLine($"Install: {install.Root}");
        Console.WriteLine(o.DryRun ? $"Planning (dry run), max side {o.MaxSize}" : $"Baking to {o.Out}, max side {o.MaxSize}");

        var sw = Stopwatch.StartNew();
        var stats = new Stats();
        var jobs = Plan(install, o, stats);

        if (!o.DryRun)
        {
            WriteEnablingMod(o);
            BakeAll(jobs, o, stats);
        }

        var totals = MeasureInstall(install.Root);
        PrintSummary(o, stats, totals, jobs, sw.Elapsed);
        if (!o.DryRun)
        {
            Directory.CreateDirectory(o.Out);
            File.WriteAllText(Path.Combine(o.Out, "BAKE-REPORT.md"), Report.Build(o, install.Root, stats, totals, jobs, sw.Elapsed));
            Console.WriteLine($"Report: {Path.Combine(o.Out, "BAKE-REPORT.md")}");
        }

        return stats.Failures().Length > 0 ? 1 : 0;
    }

    /// <summary>
    /// The install from --install, or found the way the game and the other tools find it; null (with the reason on the error stream) when
    /// there is none.
    /// </summary>
    static GameInstall? Locate(Options o)
    {
        try
        {
            var install = o.Install is null ? GameInstall.Locate() : GameInstall.Open(o.Install);
            if (install is null)
                Console.Error.WriteLine($"Kenshi install not found. Set {GameInstall.EnvironmentVariable}, create {GameInstall.LocalConfigFile}, or pass --install <path>.");
            return install;
        }
        catch (Exception e) when (e is DirectoryNotFoundException or ArgumentException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(e.Message);
            return null;
        }
    }

    /// <summary>
    /// Plans every candidate under <c>data\</c> (skipping the never-entered directories and unselected ones), recording each in
    /// <paramref name="stats"/>; the jobs that bake, in path order for a repeatable report.
    /// </summary>
    static List<Job> Plan(GameInstall install, Options o, Stats stats)
    {
        var jobs = new List<Job>();
        foreach (var (path, relative) in EnumerateTextures(install.DataDirectory))
        {
            if (!o.Selected(relative)) continue;
            var job = PlanFile(path, relative, o);
            stats.Planned(job, o.DryRun ? Estimate(job, o.MaxSizeFor(job.Relative)) : 0);
            if (job.Action is JobAction.BakeDds or JobAction.BakeImage) jobs.Add(job);
        }

        jobs.Sort((a, b) => string.CompareOrdinal(a.Relative, b.Relative));
        return jobs;
    }

    /// <summary>
    /// One file's plan from its container header alone, sized by <see cref="Options.MaxSizeFor"/> (gui art is never shrunk): a .dds
    /// through the layout reader (it never touches the pixels), the other images through <see cref="Bitmaps.Dimensions"/>; an
    /// unreadable header skips the file with the reason.
    /// </summary>
    static Job PlanFile(string path, string relative, Options o)
    {
        long size = new FileInfo(path).Length;
        int maxSize = o.MaxSizeFor(relative);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".dds") return Job.PlanDds(path, relative, size, maxSize);

        var dims = Bitmaps.Dimensions(path, extension);
        return dims is null
            ? Job.Skipped(relative, path, size, extension, $"{extension} header unreadable")
            : Job.PlanImage(path, relative, size, extension, dims.Value.Width, dims.Value.Height, maxSize);
    }

    /// <summary>
    /// The walk of every texture under <c>root</c>: the path and its path relative to <c>root</c>; the
    /// <see cref="SkippedDirectories"/> subtrees are pruned before their files are ever opened.
    /// </summary>
    static IEnumerable<(string Path, string Relative)> EnumerateTextures(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var sub in Directory.EnumerateDirectories(directory))
                if (!SkippedDirectories.Contains(Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase)) pending.Push(sub);

            foreach (var file in Directory.EnumerateFiles(directory))
                if (TextureExtensions.Contains(Path.GetExtension(file).ToLowerInvariant(), StringComparer.OrdinalIgnoreCase))
                    yield return (file, Path.GetRelativePath(root, file));
        }
    }

    /// <summary>
    /// Bakes every planned job, a few files at once, with the memory gate keeping the big decodes from stacking up (SemaphoreSlim has no
    /// multi-permit wait, so the gate is taken one permit at a time); a file that throws is reported as failed and the run continues.
    /// </summary>
    static void BakeAll(List<Job> jobs, Options o, Stats stats)
    {
        var gate = new MemoryGate(GateCapacity);
        Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, o.Jobs) }, job =>
        {
            int wanted = Permits(job);
            gate.Acquire(wanted);
            try
            {
                string outPath = Path.Combine(o.Out, "mods", ModName, job.Relative);

                if (job.Action == JobAction.BakeDds)
                {
                    var (bytes, conversion) = DdsPipeline.Bake(job, o.MaxSizeFor(job.Relative), outPath);
                    stats.Baked(job, bytes, conversion);
                }
                else
                {
                    stats.Baked(job, Bitmaps.Bake(job, o.MaxSizeFor(job.Relative), outPath), string.Empty);
                }
            }
            catch (Exception e)
            {
                stats.Failed(job.Relative, e.Message);
            }
            finally
            {
                gate.Release(wanted);
            }
        });
    }

    /// <summary>
    /// Gate permits a job needs ≈ its decoded top level's pixels per 2 megapixels (its DDS layout says even before the decode).
    /// </summary>
    static int Permits(Job job)
    {
        long pixels = Math.Max(1L, job.Width) * Math.Max(1L, job.Height);
        return (int)Math.Clamp((pixels + 2_000_000 - 1) / 2_000_000, 1, GateCapacity);
    }

    /// <summary>
    /// The pack's own empty <c>.mod</c>: the mod's resource folder only registers when the mod is enabled, discovery names a mod folder
    /// by its <c>&lt;folder&gt;.mod</c> (docs/formats/overview.md "Load order"), and a V17 header with no records changes no records at all.
    /// </summary>
    static void WriteEnablingMod(Options o)
    {
        string modDirectory = Path.Combine(o.Out, "mods", ModName);
        Directory.CreateDirectory(modDirectory);
        var mod = new FcsFile { FileType = FcsFileType.V17, Merge = new(1, 0, []), DeleteRequests = [] };
        FcsWriter.WriteFile(mod, Path.Combine(modDirectory, $"{ModName}.mod"));
    }

    /// <summary>
    /// What the dry run's summary may already promise: a baked DDS's size is the block layout of its target format and chain (exact, no
    /// encoder needed); a PNG's depends on the deflater, estimated at 2.5 bytes a pixel for these photographic overlays.
    /// </summary>
    internal static long Estimate(Job job, int maxSize) => job.Action switch
    {
        JobAction.BakeDds => ChainBytes(job, maxSize, job.Layout!.Format),
        JobAction.BakeImage => (long)TargetPixels(job, maxSize) * 5 / 2,
        _ => 0,
    };

    /// <summary>
    /// The block bytes of the chain the bake will write: the resized top (halved to <paramref name="maxSize"/>, exactly as
    /// <see cref="Pyramid.Shrink"/> halves) down to 1 x 1, at the source format's own rate (BC3 stands in for anything that converts to
    /// it, BC1 for a BC1; the difference between the two is one byte a pixel and the dry run says it is an estimate).
    /// </summary>
    static long ChainBytes(Job job, int maxSize, DdsFormat format)
    {
        format = format == DdsFormat.Uncompressed ? DdsFormat.Bc1 : format; // an uncompressed source bakes to BC1/BC3; the BC1 rate is the estimate's floor

        int first = 0;
        while (Math.Max(Math.Max(1, job.Width >> first), Math.Max(1, job.Height >> first)) > maxSize) first++;

        long total = 0;
        for (int level = first; ; level++)
        {
            int w = Math.Max(1, job.Width >> level), h = Math.Max(1, job.Height >> level);
            total += DdsReader.SurfaceSize(format, null, w, h);
            if (w == 1 && h == 1) return total;
        }
    }

    /// <summary>
    /// Pixels the image bake will write: halved to <paramref name="maxSize"/> the way <see cref="Pyramid.Shrink"/> halves, the estimate's basis.
    /// </summary>
    static long TargetPixels(Job job, int maxSize)
    {
        int w = job.Width, h = job.Height;
        while (Math.Max(w, h) > maxSize)
        {
            w = Math.Max(1, w >> 1);
            h = Math.Max(1, h >> 1);
        }

        return (long)w * h;
    }

    /// <summary>
    /// What the whole install (and the folders the phone drops straight away) weighs, walked once.
    /// </summary>
    static InstallTotals MeasureInstall(string root)
    {
        long total = 0, audio = 0, editor = 0;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            long length = new FileInfo(file).Length;
            total += length;
            var segments = Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (segments.Contains("audio", StringComparer.OrdinalIgnoreCase)) audio += length;
            if (segments.Contains("editor", StringComparer.OrdinalIgnoreCase)) editor += length;
        }

        return new InstallTotals(total, audio, editor);
    }

    /// <summary>
    /// The console summary: every category, the conversions, the failures, and the phone projection.
    /// </summary>
    static void PrintSummary(Options o, Stats stats, InstallTotals totals, IReadOnlyList<Job> jobs, TimeSpan elapsed)
    {
        long replacedSource = jobs.Sum(j => j.SourceBytes);
        long pack = o.DryRun ? jobs.Sum(j => Estimate(j, o.MaxSizeFor(j.Relative))) : stats.BakedBytes;
        long projected = totals.Total - totals.Audio - replacedSource + pack;

        Console.WriteLine();
        foreach (var (label, row) in stats.Categories())
            Console.WriteLine($"{row.Count,6}  {MiB(row.SourceBytes),9} ->{(row.OutputBytes > 0 ? $"{MiB(row.OutputBytes),10}" : $"{new string(' ', 10)}")}  {label}");

        Console.WriteLine();
        foreach (var (label, count) in stats.Conversions()) Console.WriteLine($"  {count,6} x {label}");

        var failures = stats.Failures();
        Console.WriteLine();
        Console.WriteLine($"baked: {(o.DryRun ? "(dry run, estimated)" : $"{stats.BakedCount} files, {MiB(stats.BakedBytes)}")}");
        Console.WriteLine($"skipped: {stats.Skips().Length}, failed: {failures.Length}");
        foreach (var f in failures.Take(20)) Console.WriteLine($"  FAILED {f.Relative}: {f.Error}");

        Console.WriteLine();
        Console.WriteLine($"install {MiB(totals.Total)}, audio {MiB(totals.Audio)}, replaced {MiB(replacedSource)} -> pack {MiB(pack)}");
        Console.WriteLine($"projected phone install: {MiB(projected)}{(o.DryRun ? " (dry-run estimate)" : "")}");
        Console.WriteLine($"  (dropping the editor data too would save another {MiB(totals.Editor)})");
        Console.WriteLine($"in {elapsed.TotalMinutes:F1} min");
    }

    /// <summary>
    /// Bytes as MiB with one decimal, for the console and the report.
    /// </summary>
    public static string MiB(long bytes) => $"{bytes / 1048576.0:0.0} MiB";
}

/// <summary>
/// What the whole install weighs and what the phone can drop straight away.
/// </summary>
/// <param name="Total">Every byte under the install root (its local mods included: the projection follows the port's formula of a full install copied over, minus audio, minus what the pack replaces).</param>
/// <param name="Audio">Bytes under any <c>audio</c> folder.</param>
/// <param name="Editor">Bytes under any <c>editor</c> folder (the pack never touches them; a phone install could drop them itself).</param>
readonly record struct InstallTotals(long Total, long Audio, long Editor);
