using System.Text;

namespace Meitou.MobilePack;

/// <summary>
/// Builds <c>BAKE-REPORT.md</c>: what was baked, what stayed and why, what converted to what, the failures, and the projected phone
/// install size (the port's formula: full install, minus audio, minus the files the pack replaces, plus the baked bytes).
/// </summary>
static class Report
{
    /// <summary>
    /// The report text for one finished (or planned) run.
    /// </summary>
    public static string Build(Options o, string installRoot, Stats stats, InstallTotals totals, IReadOnlyList<Job> jobs, TimeSpan elapsed)
    {
        var text = new StringBuilder();

        Header(text, o, installRoot, elapsed);
        Categories(text, o, stats);
        Conversions(text, stats);
        Skips(text, stats);
        Failures(text, stats);
        Projection(text, o, totals, jobs, stats);
        Usage(text, o);

        return text.ToString();
    }

    /// <summary>
    /// The title and what ran against what.
    /// </summary>
    static void Header(StringBuilder text, Options o, string installRoot, TimeSpan elapsed)
    {
        text.Append("# meitou-mobilepack bake report\n\n")
            .Append($"> Written by `tools/Meitou.MobilePack`; the tool is the current statement of what the bake does.\n\n")
            .Append($"Run {DateTime.Now:yyyy-MM-dd HH:mm}, {(o.DryRun ? "planned (dry run, nothing written)" : "baked")} in {elapsed.TotalMinutes:F1} min.\n\n")
            .Append($"- Install: `{installRoot}`\n")
            .Append($"- Out: `{o.Out}`\n")
            .Append($"- Max side: {o.MaxSize} (bigger textures are halved to it; names are kept exactly — `_HI.` / `_LO.` tokens steer the game's quality drop and renaming would change what stays sharp, docs/formats/dds.md \"Dead references\")\n")
            .Append("- Gui exemption: files under `data\\gui` keep their source size and ride in the base copy — MyGUI XML addresses them with pixel\n"
                  + "  rectangles divided by the loaded texture's actual size (as the original MyGUI does), so a resized copy samples the wrong pixels.\n"
                  + "  A gui file whose container the phone cannot take as stored still bakes, just at full size.\n")
            .Append($"- Folders never entered: {string.Join(", ", Baker.SkippedDirectories.Select(d => $"`{d}`"))} (audio and the editor are dropped on the phone separately; locale/translation and game-written icons are not baked art)\n\n");
    }

    /// <summary>
    /// One table row per category: files, source bytes, and the pack bytes (estimated in a dry run).
    /// </summary>
    static void Categories(StringBuilder text, Options o, Stats stats)
    {
        text.Append("## Plan\n\n")
            .Append("| files | source | in pack | category |\n| ---: | ---: | ---: | --- |\n");

        foreach (var (label, row) in stats.Categories())
            text.Append($"| {row.Count} | {Baker.MiB(row.SourceBytes)} | {(row.OutputBytes > 0 ? Baker.MiB(row.OutputBytes) + (o.DryRun ? " (est.)" : "") : "—")} | {label} |\n");

        text.Append("\nThe pack replaces a base file by holding the same relative path under its mod folder: the game cuts record paths to the bare name and the last enabled mod's copy wins (docs/formats/overview.md \"Resource lookup and mod overrides\").\n\n");
    }

    /// <summary>
    /// The format conversions applied and the cost each one is worth (the audit's rule: no BC7 encoder exists in the repo, so BC7 sources
    /// fall to BC1/BC3 and that loss is said out loud).
    /// </summary>
    static void Conversions(StringBuilder text, Stats stats)
    {
        var conversions = stats.Conversions();
        if (conversions.Length == 0) return;

        text.Append("## Format conversions\n\n| files | conversion | cost |\n| ---: | --- | --- |\n");
        foreach (var (label, count) in conversions)
            text.Append($"| {count} | {label} | {Cost(label)} |\n");

        text.Append("\nThe repo has no BC7 or BC2 encoder (BC7's decoder is bit-exact, docs/formats/dds.md; encoding it was never needed). Uncompressed and cut-out BC1 sources go to BC3 or BC1 by whether their alpha carries anything (it is gloss on diffuse maps, docs/formats/dds.md \"Channel conventions\"). Normals keep their family: BC4 stays BC4, BC5 and RXGB bake as BC5.\n\n");
    }

    /// <summary>
    /// The honest one-line cost of a conversion label.
    /// </summary>
    static string Cost(string label) => label switch
    {
        _ when label.StartsWith("BC7→BC3") => "BC7 carries alpha and colour in 8 bits a pixel, BC3 in 4: soft block edges on gradients; the mobile pack trades that for a decoder-free pass-through",
        _ when label.StartsWith("BC7→BC1") => "opaque BC7 to BC1: colour only, 4 to 2 bits a pixel; banding on gradients",
        _ when label.StartsWith("BC2") => "explicit 4-bit alpha becomes interpolated 8-bit endpoints: slightly smoother alpha, same colour half",
        _ when label.StartsWith("BC1 cut-out") => "BC3 is twice the size of BC1 but keeps the 1-bit cut-out the repo's four-colour BC1 encoder cannot store",
        _ when label.StartsWith("RXGB") => "none: the same two channels in the standard BC5 block order",
        _ when label.StartsWith("uncompressed") => "a win: 4 bytes a pixel to 1 or 2",
        _ => "—",
    };

    /// <summary>
    /// Every skipped file with its reason, grouped.
    /// </summary>
    static void Skips(StringBuilder text, Stats stats)
    {
        var groups = stats.Skips().GroupBy(s => s.Reason, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ToArray();
        text.Append("## Skipped (stay in the base install)\n\n");

        if (groups.Length == 0)
        {
            text.Append("None.\n\n");
            return;
        }

        text.Append("| files | reason |\n| ---: | --- |\n");
        foreach (var group in groups) text.Append($"| {group.Count()} | {group.Key} |\n");

        text.Append('\n');
        foreach (var group in groups)
        {
            var files = group.Select(s => $"`{s.Relative}`").ToArray();
            text.Append($"{group.Key}: {string.Join(", ", files.Take(30))}{(files.Length > 30 ? $" … {files.Length - 30} more" : "")}\n\n");
        }
    }

    /// <summary>
    /// Every file the bake tried and could not write (empty on a good run).
    /// </summary>
    static void Failures(StringBuilder text, Stats stats)
    {
        var failures = stats.Failures();
        text.Append("## Failed\n\n");

        if (failures.Length == 0)
        {
            text.Append("None.\n\n");
            return;
        }

        foreach (var f in failures) text.Append($"- `{f.Relative}`: {f.Error}\n");
        text.Append('\n');
    }

    /// <summary>
    /// The projected phone install: full install − audio − replaced sources + the pack, with the editor as an extra drop a phone could
    /// take and the leave-in-base files noted as already small.
    /// </summary>
    static void Projection(StringBuilder text, Options o, InstallTotals totals, IReadOnlyList<Job> jobs, Stats stats)
    {
        long replacedSource = jobs.Sum(j => j.SourceBytes);
        long pack = o.DryRun ? jobs.Sum(j => Baker.Estimate(j, o.MaxSizeFor(j.Relative))) : stats.BakedBytes;
        long projected = totals.Total - totals.Audio - replacedSource + pack;

        text.Append("## Projected phone install\n\n")
            .Append("| | bytes |\n| --- | ---: |\n")
            .Append($"| full install (everything under the root, local mods included) | {Baker.MiB(totals.Total)} |\n")
            .Append($"| − audio | {Baker.MiB(totals.Audio)} |\n")
            .Append($"| − files the pack replaces ({jobs.Count} source files) | {Baker.MiB(replacedSource)} |\n")
            .Append($"| + the pack ({(o.DryRun ? "estimated" : $"{stats.BakedCount} files")}) | {Baker.MiB(pack)} |\n")
            .Append($"| **= projected install**{(o.DryRun ? " (dry-run estimate)" : "")} | **{Baker.MiB(projected)}** |\n\n")
            .Append($"Files the pack left in the base are already within {o.MaxSize} (gui art is uncapped and left whole) and unchanged; a phone install can additionally drop every folder named `editor` itself, worth {Baker.MiB(totals.Editor)} in this install.\n\n");
    }

    /// <summary>
    /// How to put the pack on a phone: it is a loose-file mod and only the last enabled mod wins a name.
    /// </summary>
    static void Usage(StringBuilder text, Options o)
    {
        text.Append("## Using the pack\n\n")
            .Append($"Copy `mods\\{Baker.ModName}` into the phone install's `mods\\` and put `{Baker.ModName}` last in `data\\mods.cfg`: "
                + "within a resource group the location registered last wins (docs/formats/overview.md \"Resource lookup and mod overrides\"), "
                + "and the mod's subfolders register into the same groups the base folders are in, so every baked file replaces the base copy by name. "
                + "The pack ships an empty enabling `.mod`; it changes no records.\n\n")
            .Append($"Check it with `meitou-mobilepack --verify \"{Path.Combine(o.Out, "mods", Baker.ModName)}\" --install <the same install>`.\n");
    }
}
