using System.Diagnostics;
using System.Reflection;

namespace Meitou.Launcher;

/// <summary>
/// A phone <c>adb devices</c> answered in the <c>device</c> state (authorized, not offline or unauthorized).
/// </summary>
sealed record AndroidDevice(string Serial, string Model);

/// <summary>
/// The adb side of the Android page (docs/android-port.md "Running on a device"): finding adb, listing devices, installing the APK,
/// pushing content to the app's external staging dir, and running the copy script into the app's internal files dir as the app itself
/// (<c>run-as</c>, which needs the debuggable APK — the only kind the port ships). Everything here is plain child processes; the page
/// marshals the streamed lines to the UI thread.
/// </summary>
static class AndroidBridge
{
    /// <summary>
    /// The APK host's application id (docs/android-port.md "APK host").
    /// </summary>
    public const string AppId = "com.meitou.android";

    /// <summary>
    /// The app's external files dir, which <c>adb push</c> can write and <c>run-as</c> can read (the docs' staging recipe).
    /// </summary>
    public const string ExternalFiles = "/sdcard/Android/data/com.meitou.android/files";

    /// <summary>
    /// The staged tree's place under the external files dir; the sync script copies it and the launcher removes it afterwards.
    /// </summary>
    public const string StagingDir = ExternalFiles + "/meitou-stage";

    /// <summary>
    /// The sync script's final line starts with this, carrying its copied, skipped and failed counts (it counts in a pipe-proof temp list).
    /// </summary>
    public const string SyncDone = "MEITOU-SYNC";

    /// <summary>
    /// Where the copy script rides for its run (its pushed place next to the staged tree).
    /// </summary>
    public const string SyncScript = ExternalFiles + "/meitou-sync.sh";

    /// <summary>
    /// adb from <c>PATH</c>, <c>ANDROID_HOME</c> / <c>ANDROID_SDK_ROOT</c> or the usual SDK folders; null when none has it.
    /// </summary>
    public static string? FindAdb()
    {
        string exe = OperatingSystem.IsWindows() ? "adb.exe" : "adb";
        string? fromPath = SearchPath(exe);
        if (fromPath is not null) return fromPath;

        var candidates = new List<string>();
        foreach (string? env in new[] { Environment.GetEnvironmentVariable("ANDROID_HOME"), Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT") })
            if (env is { Length: > 0 }) candidates.Add(Path.Combine(env, "platform-tools", exe));

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        candidates.Add(Path.Combine(local, "Android", "Sdk", "platform-tools", exe));
        candidates.Add(Path.Combine(home, "AppData", "Local", "Android", "Sdk", "platform-tools", exe));
        candidates.Add(Path.Combine(home, "Android", "Sdk", "platform-tools", exe));
        candidates.Add("/opt/android-sdk/platform-tools/adb");
        candidates.Add("/usr/lib/android-sdk/platform-tools/adb");
        candidates.Add(Path.Combine(home, "Library", "Android", "sdk", "platform-tools", "adb"));
        candidates.Add("/usr/local/share/android-sdk/platform-tools/adb");
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// The SDK folder the found adb lives under (its <c>AndroidSdkDirectory</c> for the APK build); null when adb was not found or
    /// sits alone on <c>PATH</c> without the SDK layout above it.
    /// </summary>
    public static string? SdkDirectoryOf(string? adb)
    {
        if (adb is null) return null;
        var tools = Directory.GetParent(Path.GetDirectoryName(adb) ?? string.Empty);
        return tools is not null && tools.Name.Equals("platform-tools", StringComparison.OrdinalIgnoreCase) ? tools.Parent?.FullName : null;
    }

    /// <summary>
    /// The devices adb reports as attached and authorized (newest list order kept), and whether any is waiting on an RSA prompt the
    /// user must confirm on the phone.
    /// </summary>
    public static async Task<(List<AndroidDevice> Devices, bool Unauthorized)> ListDevices(string adb, CancellationToken ct)
    {
        var found = new List<AndroidDevice>();
        bool unauthorized = false;
        await Run(adb, ["devices", "-l"], line =>
        {
            string[] fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 2 || fields[0] == "List") return;
            if (fields[1] == "unauthorized") unauthorized = true;
            if (fields[1] != "device") return;

            string model = fields.FirstOrDefault(f => f.StartsWith("model:", StringComparison.Ordinal)) is { } m
                ? m["model:".Length..].Replace('_', ' ')
                : fields[0];
            found.Add(new AndroidDevice(fields[0], model));
        }, ct);
        return (found, unauthorized);
    }

    /// <summary>
    /// Installs <paramref name="apk"/> over what the phone holds (<c>-r</c>, the manual pipeline's step), keeping its data.
    /// </summary>
    public static Task<int> InstallApk(string adb, AndroidDevice device, string apk, Action<string>? onLine, CancellationToken ct) =>
        OnDevice(adb, device, ["install", "-r", apk], onLine, ct);

    /// <summary>
    /// Starts the app the way <c>monkey</c> does from its launcher category (the Activity class name is the toolchain's hash, not ours).
    /// </summary>
    public static Task<int> LaunchApp(string adb, AndroidDevice device, CancellationToken ct) =>
        OnDevice(adb, device, ["shell", "monkey", "-p", AppId, "-c", "android.intent.category.LAUNCHER", "1"], null, ct);

    /// <summary>
    /// Pushes a file or a whole tree at <paramref name="remotePath"/>; adb itself skips files already matching by size and time, so a
    /// cancelled push resumes.
    /// </summary>
    public static Task<int> Push(string adb, AndroidDevice device, string localPath, string remotePath, Action<string>? onLine, CancellationToken ct) =>
        OnDevice(adb, device, ["push", localPath, remotePath], onLine, ct);

    /// <summary>
    /// Writes the sync script beside the staged tree (its own <c>adb push</c>, so a script text beats nested quoting exactly as the docs'
    /// recipe says). The tree itself is already pushed by the caller.
    /// </summary>
    public static async Task<bool> PushSyncScript(string adb, AndroidDevice device, string localScript, CancellationToken ct)
    {
        string[] args = ["-s", device.Serial, "push", localScript, SyncScript];
        return await Run(adb, args, null, ct) == 0;
    }

    /// <summary>
    /// Runs the pushed script as the app (<c>run-as</c>), forwarding its per-file lines to <paramref name="onLine"/>.
    /// </summary>
    public static Task<int> RunSyncScript(string adb, AndroidDevice device, Action<string> onLine, CancellationToken ct) =>
        OnDevice(adb, device, ["shell", "run-as", AppId, "sh", SyncScript, StagingDir, "files"], onLine, ct);

    /// <summary>
    /// What a remote path holds in bytes (toybox <c>du -s -b</c>), or null when the device's du cannot say; for the push's progress bar.
    /// </summary>
    public static async Task<long?> DeviceBytes(string adb, AndroidDevice device, string remotePath, CancellationToken ct)
    {
        string? captured = null;
        await OnDevice(adb, device, ["shell", "du", "-s", "-b", remotePath], line => captured = line, ct);
        string digits = (captured ?? string.Empty).TrimStart();
        int length = 0;
        while (length < digits.Length && char.IsAsciiDigit(digits[length])) length++;
        return length > 0 && long.TryParse(digits[..length], out long bytes) ? bytes : null;
    }

    /// <summary>
    /// Creates a remote directory (and its parents) if missing; the push needs the staging tree's remote parent to exist so
    /// <c>adb push</c> nests the tree by name instead of renaming it.
    /// </summary>
    public static Task EnsureDirectory(string adb, AndroidDevice device, string remotePath) =>
        OnDevice(adb, device, ["shell", "mkdir", "-p", remotePath], null, CancellationToken.None);

    /// <summary>
    /// Best-effort removal of the staged tree and the script once the copy ran (cancelled runs leave them for the retry to resume on).
    /// </summary>
    public static Task RemoveStaging(string adb, AndroidDevice device) =>
        OnDevice(adb, device, ["shell", "rm", "-r", "-f", StagingDir, SyncScript], null, CancellationToken.None);

    /// <summary>
    /// adb's exit code for <paramref name="args"/> aimed at one device, streaming every output line to <paramref name="onLine"/>.
    /// </summary>
    public static Task<int> OnDevice(string adb, AndroidDevice device, string[] args, Action<string>? onLine, CancellationToken ct) =>
        Run(adb, ["-s", device.Serial, .. args], onLine, ct);

    /// <summary>
    /// Runs <paramref name="file"/> with <paramref name="args"/> (its window hidden, output redirected), streaming every stdout and
    /// stderr line to <paramref name="onLine"/>; cancelling kills the whole tree. The exit code, or -1 when it never started.
    /// </summary>
    public static async Task<int> Run(string file, IEnumerable<string> args, Action<string>? onLine, CancellationToken ct)
    {
        var start = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string arg in args) start.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            onLine?.Invoke(e.Message);
            return -1;
        }

        process.OutputDataReceived += (_, e) => { if (e.Data is { } line) onLine?.Invoke(line); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is { } line) onLine?.Invoke(line); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using (ct.Register(() => KillTree(process)))
        {
            try
            {
                await process.WaitForExitAsync(ct);
                return process.ExitCode;
            }
            catch (OperationCanceledException)
            {
                KillTree(process);
                return -1;
            }
        }
    }

    /// <summary>
    /// Kills a child the user cancelled, taking its own children with it (adb spawns none; the dotnet builds spawn compilers).
    /// </summary>
    static void KillTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException)
        {
            // It exited on its own first.
        }
    }

    /// <summary>
    /// The first <c>PATH</c> directory holding <paramref name="exe"/>'s file; null when none has it.
    /// </summary>
    static string? SearchPath(string exe) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
        .Split(Path.PathSeparator)
        .Where(d => d.Length > 0)
        .Select(d => Path.Combine(d.Trim(), exe))
        .FirstOrDefault(File.Exists);

    /// <summary>
    /// The copy script the phone runs, extracted once from the embedded <c>AndroidSync.sh</c> (a resource so no localisation rule
    /// mistakes its prose for player text); its two arguments are the staged tree and the destination under the app's files dir.
    /// </summary>
    public static string SyncScriptText()
    {
        using Stream? resource = typeof(AndroidBridge).Assembly.GetManifestResourceStream("meitou-sync.sh");
        if (resource is null) throw new InvalidOperationException("The sync script resource is missing from the launcher.");
        using var reader = new StreamReader(resource);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
}
