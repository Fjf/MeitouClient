using System.Globalization;

namespace Meitou.Launcher;

/// <summary>
/// What one transfer run stages and pushes (docs/android-port.md "Content tiers"): the app's own loose assets the boot needs, the
/// baked <c>MeitouMobilePack</c> mod, and the game content — the Tier-A files to boot, or the whole install mirrored to a local
/// staging tree minus what the phone drops (audio, the editor, workshop, icons, saves, logs, and the root's executables the APK owns).
/// </summary>
sealed record AndroidTransferPlan(string? AssetsFrom, string? PackOut, bool FullContent, string? InstallRoot)
{
    /// <summary>
    /// The Meitou-owned <c>Assets/</c> and <c>locale/</c> folders beside a game build, which the APK boot reads by those exact names.
    /// </summary>
    public bool WithAssets => AssetsFrom is not null;

    /// <summary>
    /// The baked pack under <see cref="PackOut"/>'s <c>mods/MeitouMobilePack</c>.
    /// </summary>
    public bool WithPack => PackOut is not null && Directory.Exists(Path.Combine(PackOut, "mods", "MeitouMobilePack"));

    /// <summary>
    /// Whether anything is left to send.
    /// </summary>
    public bool Any => WithAssets || WithPack || (FullContent && InstallRoot is not null);
}

/// <summary>
/// The checkout side of the Android page (docs/android-port.md "Running on a device"): finding the repository, the dotnet SDK, the
/// APK and the bake tool, and building the local staging tree the transfer pushes. Everything is discovered, never hardcoded
/// (AGENTS: the install is located, not written down); a launcher installed without a checkout says so and only its install and
/// launch buttons stay live.
/// </summary>
static class AndroidContent
{
    /// <summary>
    /// The install-tree folders a phone transfer never copies, at any depth: audio and the editor are the tiers that drop them,
    /// workshop, icons and locale paths stay out of the pack's world too (tools/Meitou.MobilePack), and <c>save</c> and <c>logs</c>
    /// are never overwritten from the PC — the phone keeps its own.
    /// </summary>
    static readonly string[] PrunedDirectories = ["audio", "editor", "workshop", "icons", "save", "logs", "tmp"];

    /// <summary>
    /// The checkout root (the folder holding this project's <c>tools/Meitou.MobilePack</c> and <c>src/Meitou.Droid</c>), walked up from
    /// the launcher's own directory or the working one — the route DebugGame takes for the Debug game; null when the launcher was
    /// installed on its own.
    /// </summary>
    public static string? FindRepository()
    {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(Path.GetFullPath(start));
            for (; directory is not null; directory = directory.Parent)
            {
                bool holds = File.Exists(Path.Combine(directory.FullName, "tools", "Meitou.MobilePack", "Meitou.MobilePack.csproj"))
                    && File.Exists(Path.Combine(directory.FullName, "src", "Meitou.Droid", "Meitou.Droid.csproj"));
                if (holds) return directory.FullName;
            }
        }

        return null;
    }

    /// <summary>
    /// The dotnet SDK to build with, from <c>PATH</c>, <c>DOTNET_ROOT</c> or the usual install folders; null when there is none.
    /// </summary>
    public static string? FindDotnet()
    {
        string exe = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        string? fromPath = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator)
            .Where(d => d.Length > 0)
            .Select(d => Path.Combine(d.Trim(), exe))
            .FirstOrDefault(File.Exists);
        if (fromPath is not null) return fromPath;

        string root = Environment.GetEnvironmentVariable("DOTNET_ROOT") ?? string.Empty;
        var candidates = new List<string>();
        if (root.Length > 0) candidates.Add(Path.Combine(root, exe));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", exe));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "dotnet", exe));
        candidates.Add("/usr/share/dotnet/dotnet");
        candidates.Add("/usr/local/share/dotnet/dotnet");
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Whether the dotnet in reach has the <c>android</c> workload installed (the APK build's requirement); false when dotnet itself
    /// is missing or the listing failed.
    /// </summary>
    public static async Task<bool> HasAndroidWorkload(string dotnet, CancellationToken ct)
    {
        bool found = false;
        int code = await AndroidBridge.Run(dotnet, ["workload", "list"], line =>
        {
            if (line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is ["android", ..]) found = true;
        }, ct);
        return code == 0 && found;
    }

    /// <summary>
    /// The Debug APK the Droid project's build produces (<c>com.meitou.android-Signed.apk</c>, the CI workflow's path); null when it
    /// was never built.
    /// </summary>
    public static string? FindApk(string repository)
    {
        string directory = Path.Combine(repository, "src", "Meitou.Droid", "bin", "Debug", "net11.0-android");
        return Directory.EnumerateFiles(directory, "*-Signed.apk").FirstOrDefault();
    }

    /// <summary>
    /// The game build's folder whose loose <c>Assets/</c> and <c>locale/</c> the phone needs (the Debug build first, as the Debug
    /// launcher's Play does); null when neither Debug nor Release was built.
    /// </summary>
    public static string? FindGameAssetsRoot(string repository)
    {
        foreach (string configuration in new[] { "Debug", "Release" })
        {
            string candidate = Path.Combine(repository, "src", "Meitou.Game", "bin", configuration, "net11.0");
            if (Directory.Exists(Path.Combine(candidate, "Assets", "Christmas"))) return candidate;
        }

        return null;
    }

    /// <summary>
    /// The bake tool's executable under the checkout's own build output; null before its first build.
    /// </summary>
    public static string? FindMobilePack(string repository)
    {
        foreach (string configuration in new[] { "Debug", "Release" })
        {
            string exe = Path.Combine(repository, "tools", "Meitou.MobilePack", "bin", configuration, "net11.0",
                OperatingSystem.IsWindows() ? "meitou-mobilepack.exe" : "meitou-mobilepack");
            if (File.Exists(exe)) return exe;
        }

        return null;
    }

    /// <summary>
    /// Builds the bake tool with dotnet (the page offers it when <see cref="FindMobilePack"/> came up empty); its exit code.
    /// </summary>
    public static Task<int> BuildMobilePack(string repository, string dotnet, Action<string>? onLine, CancellationToken ct) =>
        AndroidBridge.Run(dotnet, ["build", Path.Combine(repository, "tools", "Meitou.MobilePack", "Meitou.MobilePack.csproj"), "-c", "Debug"], onLine, ct);

    /// <summary>
    /// Builds the phone APK the way <c>android-apk.yml</c> does (its <c>-p:MeitouMetal=false</c>, and the SDK folder named when adb
    /// came from one); its exit code.
    /// </summary>
    public static Task<int> BuildApk(string repository, string dotnet, string? sdkDirectory, Action<string>? onLine, CancellationToken ct)
    {
        var args = new List<string>
        {
            "build", Path.Combine(repository, "src", "Meitou.Droid", "Meitou.Droid.csproj"), "-c", "Debug", "-p:MeitouMetal=false",
        };
        if (sdkDirectory is { Length: > 0 }) args.Add("-p:AndroidSdkDirectory=" + sdkDirectory);
        return AndroidBridge.Run(dotnet, args, onLine, ct);
    }

    /// <summary>
    /// Runs the bake tool with <paramref name="args"/>, streaming its lines; its exit code (1 when the bake failed files).
    /// </summary>
    public static Task<int> RunMobilePack(string tool, string[] args, Action<string>? onLine, CancellationToken ct) =>
        AndroidBridge.Run(tool, args, onLine, ct);

    /// <summary>
    /// The phone-side staging directory the transfer assembles for <paramref name="plan"/>: <c>Assets/</c> and <c>locale/</c> by the
    /// names the boot reads, <c>kenshi/</c> for the content and the pack under <c>kenshi/mods/MeitouMobilePack</c> — so the sync script
    /// has one tree to mirror into the app's files dir and can see which base files the pack replaces.
    /// </summary>
    public static async Task<long> BuildStaging(string stagingDirectory, AndroidTransferPlan plan, Action<int, int>? onProgress, CancellationToken ct)
    {
        Directory.CreateDirectory(stagingDirectory);
        var entries = NewPlanEntries(stagingDirectory, plan);
        await MirrorAsync(entries, onProgress, ct);
        PruneStaging(stagingDirectory, entries);
        return FolderBytes(stagingDirectory);
    }

    /// <summary>
    /// Takes out of staging every file the plan no longer names, so a later, smaller plan sends only what it selects (a part the user
    /// unchecked stops riding along from an earlier run).
    /// </summary>
    static void PruneStaging(string stagingDirectory, List<(string From, string To)> entries)
    {
        var keep = new HashSet<string>(entries.Select(e => e.To), StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.EnumerateFiles(stagingDirectory, "*", SearchOption.AllDirectories))
            if (!keep.Contains(file)) File.Delete(file);
    }

    /// <summary>
    /// Every file the staging tree must hold, with its place there: files copied when missing or of a different size or write time,
    /// so an interrupted assemble resumes. The full content skips files the pack itself carries, mirroring the phone's Tier C rule.
    /// </summary>
    static List<(string From, string To)> NewPlanEntries(string stagingDirectory, AndroidTransferPlan plan)
    {
        var entries = new List<(string, string)>();

        if (plan.WithAssets)
        {
            AddTree(entries, Path.Combine(plan.AssetsFrom!, "Assets"), Path.Combine(stagingDirectory, "Assets"));
            AddTree(entries, Path.Combine(plan.AssetsFrom!, "locale"), Path.Combine(stagingDirectory, "locale"));
        }

        string packDirectory = plan.PackOut is null ? string.Empty : Path.Combine(plan.PackOut, "mods", "MeitouMobilePack");
        if (plan.WithPack) AddTree(entries, packDirectory, Path.Combine(stagingDirectory, "kenshi", "mods", "MeitouMobilePack"));

        if (plan.InstallRoot is not { } install) return entries;
        if (!plan.FullContent && !plan.WithAssets && !plan.WithPack) return entries;

        if (plan.FullContent)
        {
            var replaced = ReplacedByPack(packDirectory);
            AddTree(entries, install, Path.Combine(stagingDirectory, "kenshi"), (root, file) => Pruned(root, file) || Replaced(install, file, replaced));
        }
        else
        {
            AddTierA(entries, install, Path.Combine(stagingDirectory, "kenshi"));
        }

        return entries;
    }

    /// <summary>
    /// The <c>data\</c>-relative names the baked pack carries, as the full content's skip set (the phone drops every base file the
    /// pack replaces, docs/android-port.md "Content tiers"; pushing them would only pay for bytes the script discards).
    /// </summary>
    static HashSet<string> ReplacedByPack(string packDirectory)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(packDirectory)) return names;
        foreach (string file in Directory.EnumerateFiles(packDirectory, "*", SearchOption.AllDirectories))
            names.Add(Path.GetRelativePath(packDirectory, file));
        return names;
    }

    /// <summary>
    /// Whether the pack carries the file under <paramref name="installRoot"/> (only files under <c>data\</c> can match: the pack's
    /// names are data-relative).
    /// </summary>
    static bool Replaced(string installRoot, string file, HashSet<string> replaced)
    {
        string relative = Path.GetRelativePath(installRoot, file);
        string dataPrefix = "data" + Path.DirectorySeparatorChar;
        return relative.StartsWith(dataPrefix, StringComparison.OrdinalIgnoreCase) && replaced.Contains(relative[dataPrefix.Length..]);
    }

    /// <summary>
    /// Tier A (docs/android-port.md "Content tiers"): what the app must have to boot at all — the base records, the resource list and
    /// the fonts the text painter asks for by name.
    /// </summary>
    static void AddTierA(List<(string From, string To)> entries, string install, string into)
    {
        foreach (string file in new[]
        {
            Path.Combine("data", "gamedata.base"),
            "resources.cfg",
        })
        {
            string source = Path.Combine(install, file);
            if (File.Exists(source)) entries.Add((source, Path.Combine(into, file)));
        }

        foreach (string font in Directory.EnumerateFiles(Path.Combine(install, "data", "gui", "fonts"), "Exo2*"))
            entries.Add((font, Path.Combine(into, "data", "gui", "fonts", Path.GetFileName(font))));
    }

    /// <summary>
    /// Whether a file of the full install copy goes to the phone: pruned folders never do, and the install root's executables are the
    /// APK's own business.
    /// </summary>
    static bool Pruned(string installRoot, string file)
    {
        string relative = Path.GetRelativePath(installRoot, file);
        string[] segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (segments[..^1].Any(s => PrunedDirectories.Contains(s, StringComparer.OrdinalIgnoreCase))) return true;
        return segments.Length == 1 && (relative.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || relative.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Adds every file of <paramref name="from"/>'s tree (minus what <paramref name="skip"/> names) with its place under
    /// <paramref name="into"/>.
    /// </summary>
    static void AddTree(List<(string From, string To)> entries, string from, string into, Func<string, string, bool>? skip = null)
    {
        if (!Directory.Exists(from)) return;
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            if (skip?.Invoke(from, file) == true) continue;
            entries.Add((file, Path.Combine(into, Path.GetRelativePath(from, file))));
        }
    }

    /// <summary>
    /// Copies the files missing from staging or changed since it was written, counting progress; returns the bytes copied.
    /// </summary>
    static async Task<long> MirrorAsync(List<(string From, string To)> entries, Action<int, int>? onProgress, CancellationToken ct)
    {
        long bytes = 0;
        int done = 0;

        foreach ((string from, string to) in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (!NeedsCopy(from, to))
            {
                done++;
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to, overwrite: true);
            bytes += new FileInfo(to).Length;
            done++;
            if (done % 256 == 0)
            {
                onProgress?.Invoke(done, entries.Count);
                await Task.Yield();
            }
        }

        onProgress?.Invoke(done, entries.Count);
        return bytes;
    }

    /// <summary>
    /// Whether <paramref name="to"/> is missing or no longer matches <paramref name="from"/>'s size and write time.
    /// </summary>
    static bool NeedsCopy(string from, string to)
    {
        if (!File.Exists(to)) return true;
        var source = new FileInfo(from);
        var staged = new FileInfo(to);
        return source.Length != staged.Length || Math.Abs((source.LastWriteTimeUtc - staged.LastWriteTimeUtc).TotalMinutes) > 1;
    }

    /// <summary>
    /// The bytes under a folder (staging sizes for the progress bar).
    /// </summary>
    public static long FolderBytes(string folder) =>
        Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;

    /// <summary>
    /// Writes the sync script to a temp file for its <c>adb push</c>; its path.
    /// </summary>
    public static string WriteSyncScript()
    {
        string path = Path.Combine(Path.GetTempPath(), "meitou-sync-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".sh");
        File.WriteAllText(path, AndroidBridge.SyncScriptText());
        return path;
    }
}
