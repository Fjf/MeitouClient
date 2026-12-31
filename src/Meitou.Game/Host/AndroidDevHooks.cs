using System.Globalization;
using Meitou.Content;

namespace Meitou.Game.Host;

/// <summary>
/// The dev hooks an installed APK switches on with a marker file: the phone's boot has no command line, so the writable
/// data folder (<see cref="DataFolder.Root"/>, on the phone the app's files dir) carries <see cref="MarkerName"/> instead.
/// With the marker the boot opens the agent control channel (loopback TCP, docs/agent-playtest.md section 4, reached from a
/// PC with <c>adb forward</c>) and the frames run the spike log that desktop <c>--log-spikes</c> stands for; without it
/// nothing binds and nothing notes, so a shipped build cannot be steered from outside. The file may name a
/// <c>port=&lt;n&gt;</c> and <c>spikes=0|1</c> on separate lines; anything unreadable falls back to the defaults with a log line.
/// </summary>
static class AndroidDevHooks
{
    /// <summary>
    /// The marker's file name in the data folder.
    /// </summary>
    internal const string MarkerName = "meitou.dev";

    /// <summary>
    /// The control port when the marker names none: the port the agent-playtest guide's examples use.
    /// </summary>
    internal const int DefaultControlPort = 48100;

    /// <summary>
    /// What the marker asked the boot for.
    /// </summary>
    internal sealed record Hooks(int ControlPort, bool Spikes);

    /// <summary>
    /// Reads the marker: the control port and spike log it asks for, or null when the data folder holds no marker.
    /// </summary>
    internal static Hooks? Read()
    {
        string path = Path.Combine(DataFolder.Root, MarkerName);
        if (!File.Exists(path)) return null;

        int port = DefaultControlPort;
        bool spikes = true;
        try
        {
            foreach (string line in File.ReadAllLines(path))
            {
                string[] parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
                if (parts.Length != 2) continue;

                if (parts[0] == "port" && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) &&
                    p is >= 1 and <= 65535)
                    port = p;
                else if (parts[0] == "spikes")
                    spikes = parts[1] is "1" or "true" or "on" or "yes";
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"android   dev: {MarkerName} could not be read ({e.Message}); defaults used");
        }

        return new Hooks(port, spikes);
    }
}
