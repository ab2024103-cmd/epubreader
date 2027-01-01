using Microsoft.UI.Xaml;

namespace Plutonium;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();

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

        if (_window is MainWindow main && !string.IsNullOrEmpty(initialPath))
        {
            main.QueueInitialFile(initialPath);
        }

        _window.Activate();
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Plutonium");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"),
                $"{DateTime.Now:O} {e.Exception}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never crash the handler.
        }
    }
}
