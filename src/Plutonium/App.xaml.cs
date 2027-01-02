using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Plutonium.Core;

namespace Plutonium;

/// <summary>
/// Application startup glue. Everything is wrapped in CrashLog stage
/// markers + exception capture so that a failure to even open the window
/// still produces a log (with a copyable error dialog) instead of a
/// silent nothing-happens.
/// </summary>
public partial class App : Application
{
    private Window? _window;
    private bool _crashDialogRequested;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    public App()
    {
        CrashLog.BeginSession();
        CrashLog.Mark("App constructor begin");

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashLog.Exception("AppDomain.UnhandledException",
                e.ExceptionObject as Exception
                ?? new InvalidOperationException($"Non-Exception thrown: {e.ExceptionObject}"));

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Exception("TaskScheduler.UnobservedTaskException", e.Exception);
            e.SetObserved();
        };

        try
        {
            InitializeComponent();
        }
        catch (Exception ex)
        {
            CrashLog.Exception("App.InitializeComponent", ex);
            ShowNativeFatal(ex);
            throw;
        }
        CrashLog.Mark("App resources loaded");

        UnhandledException += OnUnhandledException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        CrashLog.Mark("OnLaunched begin");
        try
        {
            ProbeXamlInflation();
            _window = new MainWindow();
            CrashLog.Mark("MainWindow created");

            // A file passed on the command line ("Open with Plutonium" /
            // plutonium.exe book.epub) is picked up from the process arguments;
            // the launch arguments string is a fallback for packaged-style launches.
            string? initialPath = Environment.GetCommandLineArgs()
                .FirstOrDefault(a => a.EndsWith(".epub", StringComparison.OrdinalIgnoreCase)
                    && !a.StartsWith('-') && File.Exists(a));
            if (string.IsNullOrWhiteSpace(initialPath) && !string.IsNullOrWhiteSpace(args.Arguments))
            {
                initialPath = args.Arguments.Trim().Trim('"');
                if (!File.Exists(initialPath))
                {
                    initialPath = null;
                }
            }

            CrashLog.Mark("initial file: " + (initialPath ?? "(none - home screen)"));
            if (_window is MainWindow main && !string.IsNullOrEmpty(initialPath))
            {
                main.QueueInitialFile(initialPath);
            }

            _window.Activate();
            CrashLog.Mark("Window activated");
        }
        catch (Exception ex)
        {
            CrashLog.Exception("OnLaunched", ex);
            if (_window is MainWindow mainWindow)
            {
                _ = mainWindow.ShowCrashAsync("Plutonium failed to start properly", ex);
            }
            else
            {
                ShowNativeFatal(ex);
            }
        }
    }

    /// <summary>
    /// Diagnostic probes (results go to startup.log): inflates a few bare
    /// framework controls through XamlReader before the real window, so a
    /// future XAML-parse failure can be told apart from a resource-scope
    /// problem. Cheap, UI-free, and exceptions are only logged.
    /// </summary>
    private static void ProbeXamlInflation()
    {
        const string ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"";
        string[] probes =
        {
            $"<Border {ns} Padding=\"6,4,6,4\" />",
            $"<Button {ns} Content=\"probe\" />",
            $"<TextBox {ns} />",
            $"<ProgressBar {ns} />",
            $"<FontIcon {ns} Glyph=\"&#xE713;\" />",
        };
        foreach (string xaml in probes)
        {
            try
            {
                _ = Microsoft.UI.Xaml.Markup.XamlReader.Load(xaml);
                CrashLog.Mark("probe OK: " + (xaml.Length > 50 ? xaml[..50] : xaml));
            }
            catch (Exception ex)
            {
                CrashLog.Mark($"probe FAIL {ex.GetType().Name} 0x{ex.HResult:X8}: {(xaml.Length > 50 ? xaml[..50] : xaml)}");
            }
        }
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        CrashLog.Exception("Application.UnhandledException", e.Exception);
        e.Handled = true;

        // Tell the user (with a copyable log) instead of silently carrying
        // on in a possibly broken state.
        if (!_crashDialogRequested && _window is MainWindow main)
        {
            _crashDialogRequested = true;
            _ = main.ShowCrashAsync("Something went wrong", e.Exception);
        }
    }

    /// <summary>
    /// Last-resort error display that works before any WinUI window exists.
    /// A Win32 message box is used; its text can be copied with Ctrl+C.
    /// </summary>
    private static void ShowNativeFatal(Exception ex)
    {
        try
        {
            string details = CrashLog.Describe(ex);
            if (details.Length > 3000)
            {
                details = details[..3000] + "\n...";
            }
            string text =
                "Plutonium couldn't start.\n\n" +
                $"{ex.GetType().Name}: {ex.Message}\n\n" +
                "Full details were written to:\n" + CrashLog.CrashLogPath + "\n\n" +
                "(Tip: with this message focused, press Ctrl+C to copy its text.)\n\n" +
                details;
            // MB_ICONERROR | MB_SETFOREGROUND
            MessageBoxW(IntPtr.Zero, text, "Plutonium", 0x10 | 0x40000);
        }
        catch
        {
            // Nothing more we can do.
        }
    }
}
