using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Plutonium;

/// <summary>
/// Entry point for the unpackaged WinUI 3 app. A command-line argument
/// ending in .epub (e.g. from "Open with Plutonium", the file association,
/// or `plutonium.exe "C:\books\a.epub"`) is captured here and handed to
/// the main window.
/// For self-contained deployment no explicit Bootstrapper call is needed;
/// framework-dependent unpackaged builds get auto-initialization from
/// WindowsPackageType=None.
/// </summary>
public static class AppEntry
{
    /// <summary>First .epub path found on the command line, if any.</summary>
    public static string? InitialEpubPath { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        InitialEpubPath = args?.FirstOrDefault(a =>
            a.EndsWith(".epub", StringComparison.OrdinalIgnoreCase)
            && !a.StartsWith('-')) is string candidate && File.Exists(candidate)
            ? candidate
            : null;

        Application.Start(_ =>
        {
            var context = new DispatcherQueueSynchronizationContext(
                DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
    }
}
