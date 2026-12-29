using System.Globalization;

namespace Meitou.MobilePack;

/// <summary>
/// The options of <c>meitou-mobilepack</c>, as given on the command line.
/// </summary>
sealed class Options
{
    /// <summary>
    /// <c>--install</c>: the Kenshi install to read; null finds it the way the game and the other tools do (<c>KENSHI_PATH</c>,
    /// <c>meitou.local.json</c>, Steam libraries).
    /// </summary>
    public string? Install;

    /// <summary>
    /// <c>--out</c>: the folder the pack and its report are written to; the bake never writes inside the install.
    /// </summary>
    public string Out = DefaultOut;

    /// <summary>
    /// <c>--max-size</c>: the longest side a baked texture may keep (bigger ones are halved to it); names are never changed.
    /// </summary>
    public int MaxSize = 1024;

    /// <summary>
    /// <c>--dry-run</c>: plan and count everything, reading headers only, and write nothing.
    /// </summary>
    public bool DryRun;

    /// <summary>
    /// <c>--only</c>: bake only the files whose path under <c>data\</c> starts with one of these prefixes (a sample bake).
    /// </summary>
    public readonly List<string> Only = [];

    /// <summary>
    /// <c>--jobs</c>: how many files bake at once (0: one per core).
    /// </summary>
    public int Jobs;

    /// <summary>
    /// <c>--verify</c>: check the baked <c>.dds</c> under this folder instead of baking (the <see cref="Verifier"/>).
    /// </summary>
    public string? VerifyDirectory;

    /// <summary>
    /// <c>--decode-checks</c>: how many baked <c>.dds</c> <see cref="VerifyDirectory"/> also decodes end to end.
    /// </summary>
    public int DecodeChecks = 3;

    /// <summary>
    /// The <see cref="Out"/> default: the agent scratch folder the port's tooling was told to write its output to.
    /// </summary>
    public static readonly string DefaultOut = Path.Combine(Path.GetTempPath(), "opencode", "mobile-pack");

    /// <summary>
    /// The options of <paramref name="args"/>; null, with the problem on the error stream, for an unknown or bad one.
    /// </summary>
    public static Options? Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            if (o.Apply(args, ref i)) continue;
            Console.Error.WriteLine($"Unknown option {args[i]}");
            return null;
        }

        if (o.MaxSize < 1 || o.MaxSize > 16384)
        {
            Console.Error.WriteLine($"--max-size {o.MaxSize}: expected 1 to 16384.");
            return null;
        }

        if (o.Jobs < 0)
        {
            Console.Error.WriteLine($"--jobs {o.Jobs}: expected 0 or more.");
            return null;
        }

        if (o.Jobs == 0) o.Jobs = Environment.ProcessorCount;
        return o;
    }

    /// <summary>
    /// Takes the option at <paramref name="i"/> and its value, leaving <paramref name="i"/> on its last; false when it is no option.
    /// </summary>
    bool Apply(string[] args, ref int i)
    {
        switch (args[i])
        {
            case "--install": Install = args[++i]; break;
            case "--out": Out = Path.GetFullPath(args[++i]); break;
            case "--max-size": MaxSize = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
            case "--jobs": Jobs = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
            case "--dry-run": DryRun = true; break;
            case "--only": Only.Add(args[++i].Replace('/', Path.DirectorySeparatorChar)); break;
            case "--verify": VerifyDirectory = Path.GetFullPath(args[++i]); break;
            case "--decode-checks": DecodeChecks = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
            default: return false;
        }

        return true;
    }

    /// <summary>
    /// Whether <paramref name="relative"/> (a path under <c>data\</c>, separators as on disk) is in an <see cref="Only"/> prefix;
    /// everything is when the list is empty.
    /// </summary>
    public bool Selected(string relative) =>
        Only.Count == 0 || Only.Any(p => relative.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The longest side a bake may shrink the file at <paramref name="relative"/> to: art under <c>gui\</c> keeps its source size
    /// (MyGUI XML addresses it with pixel rectangles divided by the loaded texture's actual size, exactly as the original MyGUI does,
    /// so a resized copy samples the wrong pixels: a halved loading screen smeared across the S25, 2026-12-29). Everything else
    /// halves to <see cref="MaxSize"/>; a gui file whose container the phone cannot take as stored still bakes, just at full size.
    /// </summary>
    public int MaxSizeFor(string relative) => IsGuiArt(relative) ? int.MaxValue : MaxSize;

    /// <summary>
    /// Whether a <c>data\</c>-relative path sits under <c>gui\</c>: the tree MyGUI addresses in declared pixels (skin atlases, image
    /// sets, loading and title screens, tutorial pictures).
    /// </summary>
    static bool IsGuiArt(string relative) =>
        relative.StartsWith("gui", StringComparison.OrdinalIgnoreCase) && (relative.Length == 3 || relative[3] is '\\' or '/');
}
