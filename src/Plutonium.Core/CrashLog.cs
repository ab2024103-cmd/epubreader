using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Plutonium.Core;

/// <summary>
/// Append-only diagnostics so a failure to even open the window still
/// leaves evidence behind. Everything here is best-effort: logging must
/// never crash the app it is diagnosing.
///
/// Files live in %APPDATA%\Plutonium\Logs\:
///   startup.log       — one timestamped line per startup stage, across
///                       sessions; shows exactly how far the process got.
///   crash.log         — one block per caught exception (full stack).
///   session.running   — marker written at startup and deleted on clean
///                       exit; if it is still there at the next launch,
///                       the previous run crashed or was killed.
/// </summary>
public static class CrashLog
{
    private static readonly object Gate = new();
    private const int TrimThresholdBytes = 2 * 1024 * 1024;

    public static string LogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Plutonium", "Logs");

    public static string StartupLogPath => Path.Combine(LogDirectory, "startup.log");
    public static string CrashLogPath => Path.Combine(LogDirectory, "crash.log");
    private static string SessionMarkerPath => Path.Combine(LogDirectory, "session.running");

    /// <summary>True when the previous process ended without a clean exit.</summary>
    public static bool PreviousRunCrashed { get; private set; }

    /// <summary>Starts a session: detects a previous crash and logs the environment.</summary>
    public static void BeginSession()
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);
                PreviousRunCrashed = File.Exists(SessionMarkerPath);
                File.WriteAllText(SessionMarkerPath,
                    DateTime.Now.ToString("O", CultureInfo.InvariantCulture));
                TrimIfHuge(StartupLogPath);
                AppendLineLocked(StartupLogPath,
                    $"--- session start pid={Environment.ProcessId} previousCrashed={PreviousRunCrashed}");
                AppendLineLocked(StartupLogPath,
                    $"env os={RuntimeInformation.OSDescription} osVersion={Environment.OSVersion.Version} " +
                    $"arch={RuntimeInformation.OSArchitecture} framework={RuntimeInformation.FrameworkDescription}");
                AppendLineLocked(StartupLogPath,
                    $"args: {string.Join(" ", Environment.GetCommandLineArgs().Skip(1))}");
            }
            catch
            {
                // Diagnostics must never take the app down.
            }
        }
    }

    /// <summary>Called when the window closes normally.</summary>
    public static void MarkCleanExit()
    {
        lock (Gate)
        {
            try
            {
                File.Delete(SessionMarkerPath);
                AppendLineLocked(StartupLogPath, "clean exit");
            }
            catch
            {
                // Best effort only.
            }
        }
    }

    /// <summary>Records that startup reached the given stage.</summary>
    public static void Mark(string stage)
    {
        lock (Gate)
        {
            try
            {
                AppendLineLocked(StartupLogPath, stage);
            }
            catch
            {
                // Best effort only.
            }
        }
    }

    /// <summary>Appends a full exception report to crash.log + a one-liner to startup.log.</summary>
    public static void Exception(string stage, System.Exception? ex)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);
                TrimIfHuge(CrashLogPath);
                var sb = new StringBuilder();
                sb.AppendLine($"===== {DateTime.Now:O} stage={stage} pid={Environment.ProcessId} =====");
                sb.AppendLine($"os={RuntimeInformation.OSDescription} ({Environment.OSVersion.Version}) " +
                              $"framework={RuntimeInformation.FrameworkDescription}");
                sb.AppendLine(Describe(ex));
                File.AppendAllText(CrashLogPath, sb.ToString());
                AppendLineLocked(StartupLogPath,
                    $"CRASH stage={stage}: {ex?.GetType().Name}: {FirstLine(ex?.Message)}");
            }
            catch
            {
                // Best effort only.
            }
        }
    }

    /// <summary>The most recent crash block (tail of crash.log), or "" if none.</summary>
    public static string LastCrashText(int maxChars = 6000)
    {
        try
        {
            if (!File.Exists(CrashLogPath))
            {
                return string.Empty;
            }
            string all = File.ReadAllText(CrashLogPath);
            if (all.Length == 0)
            {
                return string.Empty;
            }
            string tail = all.Length <= maxChars ? all : all[^maxChars..];
            int cut = tail.IndexOf("=====", StringComparison.Ordinal);
            return cut >= 0 ? tail[cut..] : tail;
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>Full human-readable dump of an exception chain (for dialogs + copy).</summary>
    public static string Describe(System.Exception? ex)
    {
        var sb = new StringBuilder();
        for (System.Exception? current = ex; current is not null; current = current.InnerException)
        {
            sb.AppendLine($"{current.GetType().FullName}: {current.Message}");
            if (current is COMException com)
            {
                sb.AppendLine($"  HRESULT: 0x{com.HResult:X8}");
            }
            if (current.StackTrace is not null)
            {
                sb.AppendLine(current.StackTrace);
            }
            if (current.InnerException is not null)
            {
                sb.AppendLine("  ---> inner exception:");
            }
        }
        return sb.ToString().TrimEnd();
    }

    private static void AppendLineLocked(string path, string line) =>
        File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");

    private static string FirstLine(string? s)
    {
        if (string.IsNullOrEmpty(s))
        {
            return "";
        }
        int nl = s.IndexOf('\n');
        return nl >= 0 ? s[..nl].Trim() : s.Trim();
    }

    /// <summary>Keeps logs bounded: drops the older half once past ~2 MB.</summary>
    private static void TrimIfHuge(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= TrimThresholdBytes)
            {
                return;
            }
            string all = File.ReadAllText(path);
            int keepFrom = all.Length / 2;
            int nl = all.IndexOf('\n', keepFrom);
            File.WriteAllText(path, nl >= 0 ? all[(nl + 1)..] : all[keepFrom..]);
        }
        catch
        {
            // Trimming is cosmetic; ignore failures.
        }
    }
}
