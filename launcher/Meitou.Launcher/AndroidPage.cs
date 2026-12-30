using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Meitou.Content;

namespace Meitou.Launcher;

/// <summary>
/// What the Android page takes from the window: the Kenshi install the launcher found (null until it has one).
/// </summary>
sealed record AndroidHost(Func<GameInstall?> Install);

/// <summary>
/// The Android page (docs/android-port.md "Running on a device"): one place to set a phone up — find adb and the phone, build or pick
/// the APK and install it, bake the install's art with <c>tools/Meitou.MobilePack</c> as a child process, and transfer the app's own
/// assets, the baked pack and the game content to the app's data dir (staged by adb push and copied with <c>run-as</c>, the docs'
/// recipe). At most one long job runs at a time; it is cancellable and resume-safe. Built in code and in the launcher's language
/// whenever it is built, like the Servers page (<see cref="LauncherText"/>); every asset stays the user's own — the launcher ships none.
/// </summary>
public sealed class AndroidPage : UserControl
{
    #region Page

    /// <summary>
    /// The window's services, null until <see cref="Attach"/>.
    /// </summary>
    AndroidHost? _host;

    /// <summary>
    /// The last probe's finds: adb, the checkout and the SDK's dotnet (null each when missing).
    /// </summary>
    string? _adb, _repo, _dotnet;

    /// <summary>
    /// The phones adb reported, and whether one waits on its RSA prompt.
    /// </summary>
    List<AndroidDevice> _devices = [];
    bool _unauthorized;

    /// <summary>
    /// The phone the commands act on (the picker's choice, else the only one).
    /// </summary>
    AndroidDevice? _device;

    /// <summary>
    /// The APK to install: the checkout's Debug build until the user picks another file.
    /// </summary>
    string? _apk;

    /// <summary>
    /// The bake output folder (default under the launcher's data folder) and the staging tree beside it.
    /// </summary>
    string _out = Path.Combine(LauncherConfig.DataDirectory, "android", "mobile-pack");
    readonly string _staging = Path.Combine(LauncherConfig.DataDirectory, "android", "meitou-stage");

    /// <summary>
    /// The running job, when there is one, and whether one is.
    /// </summary>
    CancellationTokenSource? _cts;
    bool _busy;

    /// <summary>
    /// The header's summary, the Cancel button and the command buttons the busy state switches off.
    /// </summary>
    TextBlock? _summary;
    Button? _cancel;
    readonly List<Button> _commands = [];

    /// <summary>
    /// One status line (and where it may show a raw machine tail) per card.
    /// </summary>
    TextBlock? _phoneLine, _phoneAdbLine, _appLine, _bakeLine, _bakeDetail, _transferLine, _transferDetail;

    ComboBox? _deviceBox, _sizeBox;
    ProgressBar? _appProgress, _bakeProgress, _transferProgress;
    CheckBox? _assetsCheck, _packCheck, _fullCheck, _verifyCheck;
    TextBox? _apkBox, _outBox;

    /// <summary>
    /// Polls the bake's written files and the push's arrived bytes while a job runs.
    /// </summary>
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>
    /// The job the timer is watching: what to read out of it into the status line.
    /// </summary>
    Action? _tick;

    /// <summary>
    /// Connects the page to the window; called once.
    /// </summary>
    internal void Attach(AndroidHost host) => _host = host;

    /// <summary>
    /// The page became visible: builds in the launcher's language and probes adb, the checkout and the phone.
    /// </summary>
    public void Shown()
    {
        if (_host is null) return;
        if (Content is null) Rebuild();
        _ = ProbeSafeAsync();
    }

    /// <summary>
    /// The language changed: everything is built again in it.
    /// </summary>
    public void LanguageChanged()
    {
        if (_host is not null && Content is not null) Rebuild();
    }

    /// <summary>
    /// The window closes: a job under way is given up.
    /// </summary>
    public void Stop() => _cts?.Cancel();

    /// <summary>
    /// <paramref name="text"/> in the launcher's language, its holes filled.
    /// </summary>
    static string Tr(string text, params object?[] args) => LauncherText.Translate(text, args);

    /// <summary>
    /// The page's whole content: the header and the four cards, the controls refilled from what is known already.
    /// </summary>
    void Rebuild()
    {
        _commands.Clear();
        _summary = new TextBlock { Classes = { "aside" }, VerticalAlignment = VerticalAlignment.Center };
        _cancel = new Button { Classes = { "aside" }, Content = Tr("Cancel"), IsVisible = false };
        _cancel.Click += (_, _) => _cts?.Cancel();

        var header = new DockPanel();
        DockPanel.SetDock(_cancel, Dock.Right);
        DockPanel.SetDock(_summary, Dock.Right);
        header.Children.Add(_cancel);
        header.Children.Add(_summary);
        header.Children.Add(new TextBlock { Text = Tr("Android") });
        var headerBar = new Border { Classes = { "header" }, Margin = new(0, 0, 0, 2), Child = header };

        var page = new StackPanel { Spacing = 12 };
        page.Children.Add(headerBar);
        page.Children.Add(PhoneCard());
        page.Children.Add(AppCard());
        page.Children.Add(BakeCard());
        page.Children.Add(TransferCard());
        Content = new ScrollViewer { Classes = { "page" }, Content = new StackPanel { Margin = new(0, 0, 12, 8), Children = { page } } };

        ShowPhone();
        ShowApp();
        ShowBake();
        if (_busy) SetBusy(true);
    }

    /// <summary>
    /// A card: its name, its explanation and the body between them and the controls.
    /// </summary>
    Border Card(string name, string? description, params Control[] body)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Classes = { "name" }, Text = name });
        if (description is not null)
            panel.Children.Add(new TextBlock { Classes = { "desc" }, Text = description, TextWrapping = TextWrapping.Wrap });
        foreach (Control control in body) panel.Children.Add(control);
        return new Border { Classes = { "warm-well" }, Padding = new(14, 10), Child = panel };
    }

    /// <summary>
    /// A command button: its English caption (translated once here), the job it starts, registered so the busy state switches it off.
    /// </summary>
    Button Command(string caption, Func<Task> run)
    {
        var button = new Button { Content = Tr(caption), VerticalAlignment = VerticalAlignment.Center };
        button.Click += async (_, _) => await run();
        _commands.Add(button);
        return button;
    }

    /// <summary>
    /// The phone card: what adb and the device list say, and Refresh.
    /// </summary>
    Border PhoneCard()
    {
        _phoneLine = new TextBlock { TextWrapping = TextWrapping.Wrap };
        _phoneAdbLine = new TextBlock { Classes = { "desc" }, TextTrimming = TextTrimming.CharacterEllipsis };

        _deviceBox = new ComboBox { IsVisible = false, Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        _deviceBox.SelectionChanged += (_, _) =>
        {
            int index = _deviceBox.SelectedIndex;
            if (index >= 0 && index < _devices.Count) _device = _devices[index];
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(Command("Refresh", async () => await CommandAsync(_phoneLine, async ct => await ProbeAsync(ct))));
        row.Children.Add(_deviceBox);

        return Card(Tr("Phone"), null, _phoneLine, _phoneAdbLine, row);
    }

    /// <summary>
    /// The APK card: the file to install (found, built or picked), Install, Launch and the build's hints.
    /// </summary>
    Border AppCard()
    {
        _apkBox = new TextBox { IsReadOnly = true, VerticalAlignment = VerticalAlignment.Center };
        var browse = Command("Browse", PickApkAsync);
        var build = Command("Build the APK", () => CommandAsync(_appLine, BuildApkAsync));

        var pathRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(browse, Dock.Right);
        DockPanel.SetDock(build, Dock.Right);
        pathRow.Children.Add(browse);
        pathRow.Children.Add(build);
        pathRow.Children.Add(_apkBox);

        var install = Command("Install", () => CommandAsync(_appLine, InstallAsync));
        var launch = Command("Launch", () => CommandAsync(_appLine, LaunchAsync));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        buttons.Children.Add(install);
        buttons.Children.Add(launch);

        _appProgress = new ProgressBar { Maximum = 1, IsVisible = false };
        _appLine = new TextBlock { Classes = { "desc" }, TextWrapping = TextWrapping.Wrap };

        return Card(Tr("Phone app (APK)"), Tr("Build the Debug APK from this checkout, or pick a built one; Install keeps the phone's data."),
            pathRow, buttons, _appProgress, _appLine);
    }

    /// <summary>
    /// The bake card: the output folder, the size and sample-check choices, and Bake.
    /// </summary>
    Border BakeCard()
    {
        var outButton = Command("Browse", PickOutAsync);
        var open = Command("Open", OpenOutAsync);
        _outBox = new TextBox { IsReadOnly = true, VerticalAlignment = VerticalAlignment.Center };
        var outRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(outButton, Dock.Right);
        DockPanel.SetDock(open, Dock.Right);
        outRow.Children.Add(outButton);
        outRow.Children.Add(open);
        outRow.Children.Add(_outBox);

        _sizeBox = new ComboBox { ItemsSource = new[] { "512", "1024", "2048" }, SelectedItem = "1024", Width = 90 };
        var sizeLabel = new TextBlock { Text = Tr("Max texture side"), VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
        _verifyCheck = new CheckBox { Content = Tr("Check baked samples afterwards"), IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
        var choices = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
        choices.Children.Add(sizeLabel);
        choices.Children.Add(_sizeBox);
        choices.Children.Add(_verifyCheck);

        var bake = Command("Bake", () => CommandAsync(_bakeLine, BakeAsync));
        _bakeProgress = new ProgressBar { Maximum = 1, IsVisible = false, IsIndeterminate = true };
        _bakeLine = new TextBlock { Classes = { "desc" }, TextWrapping = TextWrapping.Wrap };
        _bakeDetail = new TextBlock { Classes = { "desc" }, TextTrimming = TextTrimming.CharacterEllipsis };

        return Card(Tr("Content bake"), Tr("Re-encodes the install's desktop art into the phone-sized MeitouMobilePack mod; the install is never written to."),
            outRow, choices, bake, _bakeProgress, _bakeLine, _bakeDetail);
    }

    /// <summary>
    /// The transfer card: what to send and the send itself.
    /// </summary>
    Border TransferCard()
    {
        _assetsCheck = new CheckBox { Content = Tr("App assets (the app's own files to boot)"), IsChecked = true };
        _packCheck = new CheckBox { Content = Tr("Baked pack"), IsChecked = true };
        _fullCheck = new CheckBox { Content = Tr("Full game content (the install minus audio, editor and what the pack replaces)"), IsChecked = true };

        var send = Command("Transfer", () => CommandAsync(_transferLine, TransferAsync));
        _transferProgress = new ProgressBar { Maximum = 1, IsVisible = false };
        _transferLine = new TextBlock { Classes = { "desc" }, TextWrapping = TextWrapping.Wrap };
        _transferDetail = new TextBlock { Classes = { "desc" }, TextTrimming = TextTrimming.CharacterEllipsis };

        return Card(Tr("Transfer to phone"),
            Tr("Stages the checked parts and copies them into the app's data dir (push, then run-as as the app); an interrupted send resumes on the next one. Without full content the app boots but cannot load a world."),
            _assetsCheck, _packCheck, _fullCheck, send, _transferProgress, _transferLine, _transferDetail);
    }

    /// <summary>
    /// Refills the phone card from the last probe.
    /// </summary>
    void ShowPhone()
    {
        if (_phoneLine is null || _summary is null) return;

        _phoneAdbLine!.Text = _adb ?? string.Empty;
        if (_adb is null)
        {
            _phoneLine.Text = Tr("adb was not found.") + "\n" + Tr("Install the Android SDK platform-tools (or Android Studio) and put adb on the PATH.");
            _summary.Text = Tr("adb missing");
            return;
        }

        if (_devices.Count > 0 && _device is not null)
        {
            _deviceBox!.ItemsSource = _devices.Select(d => d.Model).ToList();
            _deviceBox.IsVisible = _devices.Count > 1;
            _deviceBox.SelectedIndex = _devices.IndexOf(_device);
            _phoneLine.Text = Tr("Phone: {1}", _device.Model);
            _summary.Text = _device.Model;
            return;
        }

        _deviceBox!.IsVisible = false;
        _phoneLine.Text = (_unauthorized ? Tr("Confirm the RSA prompt on the phone to allow this computer.") : Tr("No phone connected."))
            + "\n" + Tr("On the phone, turn on USB debugging: Settings → Developer options → USB debugging.");
        _summary.Text = Tr("No phone");
    }

    /// <summary>
    /// Refills the APK card from what is known (the found or picked file).
    /// </summary>
    void ShowApp()
    {
        if (_apkBox is not null) _apkBox.Text = _apk;
    }

    /// <summary>
    /// Refills the bake card's output box and source line.
    /// </summary>
    void ShowBake()
    {
        if (_outBox is null) return;
        _outBox.Text = _out;
        _bakeLine!.Text = _host?.Install() is { } install ? Tr("Kenshi folder") + ": " + install.Root : Tr("No Kenshi folder set.");
    }

    /// <summary>
    /// The probe, quietly: its adb call answers or it does not, and the page just shows what it knows.
    /// </summary>
    async Task ProbeSafeAsync()
    {
        try
        {
            await ProbeAsync(CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or NotSupportedException)
        {
            SetLine(_phoneLine, Tr("adb did not answer."));
        }
    }

    /// <summary>
    /// Finds adb, the checkout, the SDK's dotnet and the phone; the file checks are plain existence, the device list is the only call.
    /// </summary>
    async Task ProbeAsync(CancellationToken ct)
    {
        string? adb = AndroidBridge.FindAdb();
        string? repo = AndroidContent.FindRepository();
        string? dotnet = AndroidContent.FindDotnet();
        string? apk = repo is null ? null : AndroidContent.FindApk(repo);

        List<AndroidDevice> devices = [];
        bool unauthorized = false;
        if (adb is not null) (devices, unauthorized) = await AndroidBridge.ListDevices(adb, ct);

        _adb = adb;
        _repo = repo;
        _dotnet = dotnet;
        _devices = devices;
        _unauthorized = unauthorized;
        _device = devices.FirstOrDefault(d => d.Serial == _device?.Serial) ?? devices.FirstOrDefault();
        _apk ??= apk;

        ShowPhone();
        ShowApp();
        ShowBake();
    }

    #endregion

    #region Commands

    /// <summary>
    /// Runs one job while no other is, writing the cancel and failure news to the calling card's <paramref name="line"/>.
    /// </summary>
    async Task CommandAsync(TextBlock? line, Func<CancellationToken, Task> work)
    {
        if (_busy) return;

        _busy = true;
        _cts = new CancellationTokenSource();
        SetBusy(true);
        try
        {
            await work(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            SetLine(line, Tr("Cancelled."));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            SetLine(line, Tr("Failed: {1}", e.Message));
        }
        finally
        {
            StopTick();
            _cts.Dispose();
            _cts = null;
            _busy = false;
            SetBusy(false);
        }
    }

    /// <summary>
    /// Switches the command buttons off and Cancel on (and back).
    /// </summary>
    void SetBusy(bool busy)
    {
        if (_cancel is not null) _cancel.IsVisible = busy;
        foreach (Button button in _commands) button.IsEnabled = !busy;
    }

    /// <summary>
    /// Picks the APK file the Install button will send.
    /// </summary>
    async Task PickApkAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } provider) return;
        var files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Tr("Pick the APK to install."),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("APK") { Patterns = ["*.apk"] }],
        });

        if (files is [{ } picked] && picked.TryGetLocalPath() is { } path)
        {
            _apk = path;
            ShowApp();
        }
    }

    /// <summary>
    /// Picks the bake output folder.
    /// </summary>
    async Task PickOutAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } provider) return;
        var folders = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Tr("Output folder"), AllowMultiple = false });

        if (folders is [{ } picked] && picked.TryGetLocalPath() is { } path)
        {
            _out = path;
            ShowBake();
        }
    }

    /// <summary>
    /// Opens the bake output folder in the desktop's file manager.
    /// </summary>
    async Task OpenOutAsync()
    {
        if (TopLevel.GetTopLevel(this) is { } top) await FileManager.OpenFolderAsync(top, _out);
    }

    /// <summary>
    /// Builds the Debug APK the way the CI workflow does, and takes the built file as the one to install.
    /// </summary>
    async Task BuildApkAsync(CancellationToken ct)
    {
        if (ReadinessProblem() is { } problem)
        {
            SetLine(_appLine, problem);
            return;
        }

        SetLine(_appLine, Tr("Building the APK..."));
        _appProgress!.IsVisible = true;
        _appProgress.IsIndeterminate = true;

        int code = await AndroidContent.BuildApk(_repo!, _dotnet!, AndroidBridge.SdkDirectoryOf(_adb), line => PostTail(_appLine, line), ct);
        _appProgress.IsVisible = false;
        _apk = AndroidContent.FindApk(_repo!);
        ShowApp();
        SetLine(_appLine, code == 0 && _apk is not null ? Tr("APK built.") : Tr("The APK build failed; its last lines are above."));
    }

    /// <summary>
    /// <c>adb install -r</c> of the shown APK, streaming its output.
    /// </summary>
    async Task InstallAsync(CancellationToken ct)
    {
        if (_device is null || _adb is null)
        {
            SetLine(_appLine, Tr("No phone connected."));
            return;
        }

        if (_apk is null || !File.Exists(_apk))
        {
            SetLine(_appLine, Tr("Pick the APK to install."));
            return;
        }

        SetLine(_appLine, Tr("Installing..."));
        int code = await AndroidBridge.InstallApk(_adb, _device, _apk, line => PostTail(_appLine, line), ct);
        SetLine(_appLine, code == 0 ? Tr("Installed on the phone.") : Tr("The install failed; its last lines are above."));
    }

    /// <summary>
    /// Starts the app on the phone (its launcher intent).
    /// </summary>
    async Task LaunchAsync(CancellationToken ct)
    {
        if (_device is null || _adb is null)
        {
            SetLine(_appLine, Tr("No phone connected."));
            return;
        }

        int code = await AndroidBridge.LaunchApp(_adb, _device, ct);
        if (code != 0) SetLine(_appLine, Tr("The phone did not start the app; is it installed?"));
    }

    /// <summary>
    /// Bakes with the checkout's tool (building the tool first when needed), streaming its lines, polling the pack folder for progress,
    /// and finishing with the counts and the sample check when it was asked for.
    /// </summary>
    async Task BakeAsync(CancellationToken ct)
    {
        string? problem = ReadinessProblem();
        if (problem is not null || _host?.Install() is not { } install)
        {
            SetLine(_bakeLine, problem ?? Tr("No Kenshi folder set."));
            return;
        }

        string tool = AndroidContent.FindMobilePack(_repo!) ?? await BuildToolAsync(ct);
        if (tool.Length == 0) return;

        int maxSize = int.Parse((string)_sizeBox!.SelectedItem!, CultureInfo.InvariantCulture);
        string[] args = ["--install", install.Root, "--out", _out, "--max-size", maxSize.ToString(CultureInfo.InvariantCulture)];

        SetLine(_bakeLine, Tr("Baking..."));
        SetLine(_bakeDetail, null);
        _bakeProgress!.IsVisible = true;
        StartTick(PollBake);

        int code = await AndroidContent.RunMobilePack(tool, args, line => PostTail(_bakeDetail, line), ct);
        ct.ThrowIfCancellationRequested();
        StopTick();
        _bakeProgress.IsVisible = false;
        ShowBakeResult(code);
        if (code == 0 && _verifyCheck!.IsChecked == true) await VerifyAsync(PackDirectory(), install.Root, ct);
    }

    /// <summary>
    /// Builds the bake tool with dotnet when the checkout has no built copy; its path, or empty (with the reason shown) when it cannot be.
    /// </summary>
    async Task<string> BuildToolAsync(CancellationToken ct)
    {
        if (_dotnet is null)
        {
            SetLine(_bakeLine, Tr("The bake tool was never built and the .NET SDK is missing to build it."));
            return string.Empty;
        }

        SetLine(_bakeLine, Tr("Building the bake tool first..."));
        int code = await AndroidContent.BuildMobilePack(_repo!, _dotnet, line => PostTail(_bakeDetail, line), ct);
        string? tool = AndroidContent.FindMobilePack(_repo!);
        if (code != 0 || tool is null) SetLine(_bakeLine, Tr("The bake tool build failed."));
        return tool ?? string.Empty;
    }

    /// <summary>
    /// What the bake left behind: the pack's own file count and size (measured locally, not parsed from the tool's English log).
    /// </summary>
    void ShowBakeResult(int code)
    {
        int files = Directory.Exists(PackDirectory()) ? Directory.GetFiles(PackDirectory(), "*", SearchOption.AllDirectories).Length : 0;
        long bytes = AndroidContent.FolderBytes(PackDirectory());
        if (files == 0) SetLine(_bakeLine, Tr("The bake produced nothing; its output is above."));
        else if (code != 0) SetLine(_bakeLine, Tr("Baked {1} files, {2}, but some files failed: read BAKE-REPORT.md.", files, DataMove.Size(bytes)));
        else SetLine(_bakeLine, Tr("Baked {1} files, {2}. The report sits beside the pack.", files, DataMove.Size(bytes)));
    }

    /// <summary>
    /// Runs the tool's own pass-through contract check over the baked pack and shows its verdict line.
    /// </summary>
    async Task VerifyAsync(string packDirectory, string installRoot, CancellationToken ct)
    {
        string? tool = AndroidContent.FindMobilePack(_repo!);
        if (tool is null) return;

        SetLine(_bakeLine, Tr("Checking the baked samples..."));
        string? verdict = null;
        await AndroidContent.RunMobilePack(tool, ["--verify", packDirectory, "--install", installRoot], line =>
        {
            if (line.StartsWith("PASS:", StringComparison.Ordinal) || line.StartsWith("FAIL:", StringComparison.Ordinal)) verdict = line;
            PostTail(_bakeDetail, line);
        }, ct);
        SetLine(_bakeLine, verdict ?? Tr("The check could not run."));
    }

    /// <summary>
    /// The whole transfer: assemble the staging tree locally (skipping what already matches), push it, and let the pushed script copy
    /// it into the app's files dir as the app itself; both halves skip what is already there, so a cancelled send resumes.
    /// </summary>
    async Task TransferAsync(CancellationToken ct)
    {
        if (_device is null || _adb is null)
        {
            SetLine(_transferLine, Tr("No phone connected."));
            return;
        }

        string? assetsRoot = _assetsCheck!.IsChecked == true && _repo is not null ? AndroidContent.FindGameAssetsRoot(_repo) : null;
        var plan = new AndroidTransferPlan(assetsRoot, _packCheck!.IsChecked == true ? _out : null, _fullCheck!.IsChecked == true, _host?.Install()?.Root);
        if (!plan.Any)
        {
            SetLine(_transferLine, Tr("Nothing to send."));
            return;
        }

        if (!await PhoneHasAppAsync(ct))
        {
            SetLine(_transferLine, Tr("The app is not installed on the phone yet; install it first."));
            return;
        }

        SetLine(_transferLine, Tr("Assembling the staging copy..."));
        _transferProgress!.IsVisible = true;
        _transferProgress.IsIndeterminate = false;
        long bytes = await Task.Run(() => AndroidContent.BuildStaging(_staging, plan, (done, total) =>
            Dispatcher.UIThread.Post(() => SetTransferProgress((double)done / Math.Max(1, total),
                Tr("Assembling the staging copy: {1} / {2}", done, total))), ct));

        string script = AndroidContent.WriteSyncScript();
        SetLine(_transferLine, Tr("Pushing to the phone..."));
        SetTransferProgress(0, null);
        StartTick(() => PollPush(bytes));

        // The local staging dir carries the remote one's name and is pushed into its (existing) parent: adb push then always nests
        // it at StagingDir, whether a previous cancelled send left it there or not, so the script's relative paths stay true.
        await AndroidBridge.EnsureDirectory(_adb, _device, AndroidBridge.ExternalFiles);
        int pushed = await AndroidBridge.Push(_adb, _device, _staging, AndroidBridge.ExternalFiles, line => PostTail(_transferDetail, line), ct);
        bool scriptSent = pushed == 0 && await AndroidBridge.PushSyncScript(_adb, _device, script, ct);
        ct.ThrowIfCancellationRequested();
        StopTick();
        _transferProgress.IsVisible = false;

        if (pushed == 0 && scriptSent) await CopyIntoAppAsync(ct);
        else SetLine(_transferLine, pushed == 0 ? Tr("The sync script did not reach the phone.") : Tr("The push failed; its last lines are above."));
    }

    /// <summary>
    /// The app-data copy: the script's per-file lines counted against the staging file total; the staged tree goes once the copy ran.
    /// </summary>
    async Task CopyIntoAppAsync(CancellationToken ct)
    {
        SetLine(_transferLine, Tr("Copying into the app..."));
        _transferProgress!.IsVisible = true;
        int total = Directory.GetFiles(_staging, "*", SearchOption.AllDirectories).Length;
        int done = 0;
        string? final = null;

        int code = await AndroidBridge.RunSyncScript(_adb!, _device!, line => Dispatcher.UIThread.Post(() =>
        {
            if (line.StartsWith(AndroidBridge.SyncDone, StringComparison.Ordinal)) final = line;
            else if (line.StartsWith("COPY ", StringComparison.Ordinal) || line.StartsWith("SKIP ", StringComparison.Ordinal) || line.StartsWith("FAIL ", StringComparison.Ordinal))
            {
                done++;
                SetTransferProgress((double)done / Math.Max(1, total), Tr("Copying into the app: {1} / {2}", done, total));
            }
        }), ct);

        ct.ThrowIfCancellationRequested();
        string[] fields = (final ?? string.Empty).Split(' ');
        SetLine(_transferLine, fields.Length >= 4
            ? Tr("Sent: {1} copied, {2} skipped, {3} failed.", fields[1], fields[2], fields[3])
            : code == 0 ? Tr("The copy ran.") : Tr("The copy failed; its last lines are above."));
        if (code == 0) await AndroidBridge.RemoveStaging(_adb!, _device!);
    }

    /// <summary>
    /// Whether the app's data dir answers <c>run-as</c> (the debuggable APK is installed); the transfer's precondition.
    /// </summary>
    async Task<bool> PhoneHasAppAsync(CancellationToken ct) =>
        _adb is not null && _device is not null && await AndroidBridge.OnDevice(_adb, _device, ["shell", "run-as", AndroidBridge.AppId, "ls", "files"], null, ct) == 0;

    /// <summary>
    /// Why the build commands cannot run (no checkout, no dotnet), or null when they can.
    /// </summary>
    string? ReadinessProblem()
    {
        if (_repo is null) return Tr("No checkout found: the build and the bake need the Meitou repository.");
        if (_dotnet is null) return Tr("The .NET SDK was not found: install it to build.");
        return null;
    }

    /// <summary>
    /// The baked pack's folder inside the output.
    /// </summary>
    string PackDirectory() => Path.Combine(_out, "mods", "MeitouMobilePack");

    /// <summary>
    /// Counts the pack folder's written files and bytes into the bake line, off the UI thread.
    /// </summary>
    void PollBake() => _ = Task.Run(() =>
    {
        int files = Directory.Exists(PackDirectory()) ? Directory.GetFiles(PackDirectory(), "*", SearchOption.AllDirectories).Length : 0;
        long bytes = AndroidContent.FolderBytes(PackDirectory());
        Dispatcher.UIThread.Post(() => SetLine(_bakeLine, Tr("Baking: {1} files, {2}", files, DataMove.Size(bytes))));
    });

    /// <summary>
    /// Reads the staged bytes off the phone into the push progress; an indeterminate bar when the device's du cannot answer.
    /// </summary>
    void PollPush(long localBytes) => _ = Task.Run(async () =>
    {
        if (_adb is null || _device is null) return;
        long? arrived = await AndroidBridge.DeviceBytes(_adb, _device, AndroidBridge.StagingDir, CancellationToken.None);
        Dispatcher.UIThread.Post(() =>
        {
            if (arrived is null) _transferProgress!.IsIndeterminate = true;
            else SetTransferProgress((double)Math.Min(arrived.Value, localBytes) / Math.Max(1, localBytes), null);
        });
    });

    /// <summary>
    /// Starts the status poll with <paramref name="tick"/> on the page's timer.
    /// </summary>
    void StartTick(Action tick)
    {
        _tick = tick;
        _timer.Tick += OnTick;
        _timer.Start();
    }

    /// <summary>
    /// Stops the status poll.
    /// </summary>
    void StopTick()
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
        _tick = null;
    }

    /// <summary>
    /// The poll's one timer step.
    /// </summary>
    void OnTick(object? sender, EventArgs e) => _tick?.Invoke();

    /// <summary>
    /// Writes a status line, or clears it when the text is null.
    /// </summary>
    static void SetLine(TextBlock? line, string? text)
    {
        if (line is not null) line.Text = text ?? string.Empty;
    }

    /// <summary>
    /// Shows the last output line in a status line (a raw machine line — output, not text to translate).
    /// </summary>
    static void PostTail(TextBlock? line, string text)
    {
        if (line is not null && text.Trim().Length > 0) Dispatcher.UIThread.Post(() => line.Text = text.Trim());
    }

    /// <summary>
    /// The transfer bar's fraction and status line (the line stays as it was when no text is given).
    /// </summary>
    void SetTransferProgress(double fraction, string? line)
    {
        _transferProgress!.IsIndeterminate = false;
        _transferProgress.Value = fraction;
        SetLine(_transferLine, line);
    }

    #endregion
}
