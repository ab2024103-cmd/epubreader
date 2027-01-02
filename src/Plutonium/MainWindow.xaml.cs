using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Plutonium.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace Plutonium;

/// <summary>
/// Plutonium main window: toolbar, tab bar, sidebar (TOC / bookmarks /
/// highlights / stats / search), WebView2 reader and status bar.
/// Partial classes split the work:
///   MainWindow.xaml.cs   — construction, theming, keyboard, dialogs
///   MainWindow.Books.cs  — tabs, EPUB loading, WebView2 bridge, highlights
///   MainWindow.Panels.cs — sidebar panels and status bar
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly StorageService _storage;
    private AppSettings _settings;
    private AppPalette _palette = ThemeCatalog.Get(ReaderTheme.Dark);

    private readonly List<BookTab> _tabs = new();
    private BookTab? _activeTab;

    private bool _webViewReady;

    // Created lazily in code the first time a book is opened (not in XAML),
    // so window/home-screen inflation never depends on WebView2 loading.
    private Microsoft.UI.Xaml.Controls.WebView2? ReaderWebView;
    private bool _isWindowActive = true;
    private string? _initialFile;
    private int _navSequence;
    private PendingRestore? _pendingRestore;
    private SelectionInfo? _pendingSelection;
    private DispatcherTimer? _saveTimer;
    private DispatcherTimer? _statTimer;
    private DispatcherTimer? _searchDebounce;
    private string _currentSegment = "toc";
    private Exception? _initError;
    private bool _previousCrashDialogShown;

    public MainWindow()
    {
        InitializeComponent();
        CrashLog.Mark("MainWindow: XAML loaded");
        RootGrid.Background = ThemeBrush("ThemeBackgroundBrush");

        _storage = new StorageService();
        _settings = new AppSettings();

        try
        {
            _settings = _storage.LoadSettings();
            _palette = ThemeCatalog.Get(_settings.Theme);

            Title = "Plutonium — EPUB Reader";
            ApplyTheme(_settings.Theme, reloadChapter: false);
            ApplySidebarState();
            ShowSegment("toc");
            RefreshAllPanels();
            RefreshHome();
            UpdateStatusBar();
            StartTimers();
            CrashLog.Mark("MainWindow: initialised");
        }
        catch (Exception ex)
        {
            // Keep going: the window (home screen) must still appear so the
            // user can open a book / see the error instead of nothing.
            CrashLog.Exception("MainWindow.Init", ex);
            _initError = ex;
        }

        _ = LoadHomeLogoAsync();

        Activated += (_, e) => _isWindowActive =
            e.WindowActivationState != WindowActivationState.Deactivated;
        Closed += (_, _) =>
        {
            try { SaveAll(); }
            catch (Exception ex) { CrashLog.Exception("SaveAll on close", ex); }
            CrashLog.MarkCleanExit();
        };

        RootGrid.KeyDown += RootGrid_KeyDown;
        RootGrid.AllowDrop = true;
        RootGrid.DragOver += RootGrid_DragOver;
        RootGrid.Drop += RootGrid_Drop;

        RootGrid.Loaded += async (_, _) =>
        {
            CrashLog.Mark("RootGrid.Loaded");
            try
            {
                CheckWebView2Runtime();

                if (CrashLog.PreviousRunCrashed && !_previousCrashDialogShown)
                {
                    _previousCrashDialogShown = true;
                    await ShowPreviousCrashAsync();
                }

                if (_initError is not null)
                {
                    Exception err = _initError;
                    _initError = null;
                    await ShowCrashAsync("Plutonium partially failed to start", err);
                }

                if (!string.IsNullOrEmpty(_initialFile))
                {
                    string path = _initialFile;
                    _initialFile = null;
                    await OpenBookAsync(path);
                }
                else
                {
                    // Launched from the app icon / Start menu (not via a
                    // file): land on the home screen with recent books.
                    ShowHome();
                }
            }
            catch (Exception ex)
            {
                CrashLog.Exception("RootGrid.Loaded", ex);
                await ShowCrashAsync("Something went wrong", ex);
            }
        };
    }

    /// <summary>Called from App when launched with an .epub file argument.</summary>
    public void QueueInitialFile(string path) => _initialFile = path;

    // ------------------------------------------------------------ crash reports

    /// <summary>Shows the crash dialog for an exception: what happened, where
    /// the log is, and buttons to copy the details or open the log folder.</summary>
    public async Task ShowCrashAsync(string title, Exception ex)
    {
        string details = CrashLog.Describe(ex)
            + "\n\nLog file: " + CrashLog.CrashLogPath
            + "\nStartup trace: " + CrashLog.StartupLogPath;
        await ShowCrashDialogAsync(title,
            "Plutonium hit an unexpected problem. Details were written to a log file; " +
            "you can copy them below (for example to send to the developer). " +
            "The app may still be usable.",
            details);
    }

    /// <summary>Tells the user the previous session ended abnormally, if it did.</summary>
    public async Task ShowPreviousCrashAsync()
    {
        string last = CrashLog.LastCrashText();
        string message = string.IsNullOrEmpty(last)
            ? "The previous Plutonium session ended unexpectedly — it may have " +
              "crashed before it could log anything, or been closed by Windows. " +
              "If Plutonium fails to start again, the startup trace in the log " +
              "folder shows exactly how far it got."
            : "The previous Plutonium session crashed. The last recorded crash is below.";
        await ShowCrashDialogAsync("Plutonium didn't close cleanly last time", message, last);
    }

    private async Task ShowCrashDialogAsync(string title, string message, string details)
    {
        try
        {
            var copiedLabel = new TextBlock
            {
                Text = "Copied ✓",
                Visibility = Visibility.Collapsed,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var copyButton = new Button { Content = "Copy crash details" };
            copyButton.Click += (_, _) =>
            {
                try
                {
                    var package = new DataPackage();
                    package.SetText(details);
                    Clipboard.SetContent(package);
                    copiedLabel.Visibility = Visibility.Visible;
                }
                catch
                {
                    // Clipboard can be unavailable (e.g. another app holds it); ignore.
                }
            };

            var folderButton = new Button { Content = "Open log folder" };
            folderButton.Click += async (_, _) =>
            {
                try
                {
                    var folder = await StorageFolder.GetFolderFromPathAsync(CrashLog.LogDirectory);
                    await Launcher.LaunchFolderAsync(folder);
                }
                catch
                {
                    // Folder may not exist yet on a very first failure; ignore.
                }
            };

            var buttonsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            buttonsRow.Children.Add(copyButton);
            buttonsRow.Children.Add(folderButton);
            buttonsRow.Children.Add(copiedLabel);

            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 560,
            });
            panel.Children.Add(new TextBlock
            {
                Text = details.Length > 1500 ? details[..1500] + "\n..." : details,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 560,
                FontSize = 12,
                Opacity = 0.85,
            });
            panel.Children.Add(buttonsRow);

            var dialog = new ContentDialog
            {
                Title = title,
                Content = panel,
                CloseButtonText = "Close",
                XamlRoot = RootGrid.XamlRoot,
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Exception("ShowCrashDialog", ex);
        }
    }

    /// <summary>
    /// Pre-flight check: records whether the Evergreen WebView2 runtime is
    /// present. On Windows 10 machines without it, book pages can't render —
    /// warn on the home screen instead of failing mysteriously on open.
    /// </summary>
    private void CheckWebView2Runtime()
    {
        try
        {
            string version = Microsoft.Web.WebView2.Core.CoreWebView2Environment
                .GetAvailableBrowserVersionString();
            CrashLog.Mark("WebView2 runtime: " +
                (string.IsNullOrEmpty(version) ? "(missing)" : version));
            if (string.IsNullOrEmpty(version))
            {
                WebView2WarningPanel.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            // Even a type-load failure here is useful diagnostic signal.
            CrashLog.Exception("CheckWebView2Runtime", ex);
            WebView2WarningPanel.Visibility = Visibility.Visible;
        }
    }

    // ------------------------------------------------------------------ theme

    private void ApplyTheme(ReaderTheme theme, bool reloadChapter = true)
    {
        _settings.Theme = theme;
        _palette = ThemeCatalog.Get(theme);

        SetBrush("ThemeBackgroundBrush", _palette.Background);
        SetBrush("ThemeSurfaceBrush", _palette.Surface);
        SetBrush("ThemeSidebarBrush", _palette.SidebarBackground);
        SetBrush("ThemeTextBrush", _palette.TextPrimary);
        SetBrush("ThemeSecondaryBrush", _palette.TextSecondary);
        SetBrush("ThemeAccentBrush", _palette.Accent);
        SetBrush("ThemeBorderBrush", _palette.TextSecondary, 0x59);

        // Assign the shared brush instances to every themed element. Done
        // in code (not XAML StaticResource) because parse-time resource
        // resolution fails with 0x802B000A on some Windows 10 machines.
        ToolbarBorder.Background = ThemeBrush("ThemeSurfaceBrush");
        ToolbarBorder.BorderBrush = ThemeBrush("ThemeBorderBrush");
        HighlightSwatchesBorder.BorderBrush = ThemeBrush("ThemeBorderBrush");
        HighlightLabelText.Foreground = ThemeBrush("ThemeSecondaryBrush");
        TabBarBorder.Background = ThemeBrush("ThemeSidebarBrush");
        TabBarBorder.BorderBrush = ThemeBrush("ThemeBorderBrush");
        SidebarPanel.Background = ThemeBrush("ThemeSidebarBrush");
        SidebarPanel.BorderBrush = ThemeBrush("ThemeBorderBrush");
        SearchStatusText.Foreground = ThemeBrush("ThemeSecondaryBrush");
        HomePanel.Background = ThemeBrush("ThemeBackgroundBrush");
        HomeSubtitleText.Foreground = ThemeBrush("ThemeSecondaryBrush");
        HomeTipText.Foreground = ThemeBrush("ThemeSecondaryBrush");
        WebView2WarningPanel.Background = ThemeBrush("ThemeSurfaceBrush");
        WebView2WarningPanel.BorderBrush = ThemeBrush("ThemeBorderBrush");
        CoverOverlay.Background = ThemeBrush("ThemeBackgroundBrush");
        CoverAuthorText.Foreground = ThemeBrush("ThemeSecondaryBrush");
        HighlightBar.Background = ThemeBrush("ThemeSurfaceBrush");
        HighlightBar.BorderBrush = ThemeBrush("ThemeBorderBrush");
        StatusBarBorder.Background = ThemeBrush("ThemeSurfaceBrush");
        StatusBarBorder.BorderBrush = ThemeBrush("ThemeBorderBrush");
        ProgressTrackBorder.Background = ThemeBrush("ThemeBorderBrush");
        ProgressFillBorder.Background = ThemeBrush("ThemeAccentBrush");
        ChapterStatusText.Foreground = ThemeBrush("ThemeSecondaryBrush");

        RootGrid.RequestedTheme = theme == ReaderTheme.Dark
            ? ElementTheme.Dark
            : ElementTheme.Light;

        ThemeButtonLabel.Text = $"◑ Theme: {ThemeCatalog.DisplayName(theme)}";
        PaintHighlightSwatches();

        if (reloadChapter && _activeTab is not null && _webViewReady)
        {
            ReloadActiveChapterPreservingPosition();
        }
    }

    private void CycleTheme()
    {
        ApplyTheme(ThemeCatalog.Next(_settings.Theme));
        _storage.SaveSettings(_settings);
    }

    private void SetBrush(string key, string hex, byte alpha = 255)
    {
        if (RootGrid.Resources[key] is SolidColorBrush brush)
        {
            brush.Color = ParseHexColor(hex, alpha);
        }
    }

    /// <summary>The shared mutable theme brush (defined in MainWindow.xaml
    /// RootGrid.Resources; recoloured in place by <see cref="SetBrush"/>).</summary>
    private Brush ThemeBrush(string key) => (Brush)RootGrid.Resources[key];

    internal static Color ParseHexColor(string hex, byte alpha = 255)
    {
        string h = hex.TrimStart('#');
        byte r = Convert.ToByte(h.Substring(0, 2), 16);
        byte g = Convert.ToByte(h.Substring(2, 2), 16);
        byte b = Convert.ToByte(h.Substring(4, 2), 16);
        return Color.FromArgb(alpha, r, g, b);
    }

    private static Color ParseCssColor(string css, byte alpha = 255) => ParseHexColor(css, alpha);

    /// <summary>Colour every highlight swatch button (toolbar + floating bar)
    /// from the active palette. Swatches carry Tag="hl:Yellow" etc.</summary>
    private void PaintHighlightSwatches()
    {
        foreach (Button button in FindButtonsWithTagPrefix(RootGrid, "hl:"))
        {
            if (button.Tag is string tag
                && Enum.TryParse<HighlightColorKind>(tag.Substring(3), out var kind))
            {
                button.Background = new SolidColorBrush(
                    ParseCssColor(_palette.HighlightSolidCss(kind)));
                button.BorderBrush = new SolidColorBrush(ParseHexColor(_palette.TextSecondary, 0x80));
                button.BorderThickness = new Thickness(1);
                button.Content = new TextBlock
                {
                    Text = kind == _settings.LastHighlightColor ? "✓" : "",
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    FontSize = 12,
                };
            }
        }
    }

    private static IEnumerable<Button> FindButtonsWithTagPrefix(DependencyObject root, string prefix)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button b && b.Tag is string tag && tag.StartsWith(prefix, StringComparison.Ordinal))
            {
                yield return b;
            }
            foreach (var descendant in FindButtonsWithTagPrefix(child, prefix))
            {
                yield return descendant;
            }
        }
    }

    // ---------------------------------------------------------------- toolbar

    private async void OpenButton_Click(object sender, RoutedEventArgs e) =>
        await OpenFilePickerAsync();

    private async void AddTabButton_Click(object sender, RoutedEventArgs e) =>
        await OpenFilePickerAsync();

    private void TocButton_Click(object sender, RoutedEventArgs e) => ToggleSidebar();

    private void ThemeButton_Click(object sender, RoutedEventArgs e) => CycleTheme();

    private void HomeButton_Click(object sender, RoutedEventArgs e) => ShowHome();

    private void BookmarkButton_Click(object sender, RoutedEventArgs e) => ToggleBookmark();

    private void ColumnsButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.Columns = _settings.Columns >= 2 ? 1 : 2;
        ColumnsButtonLabel.Text = _settings.Columns >= 2 ? "Double page" : "Single page";
        _storage.SaveSettings(_settings);
        ReloadActiveChapterPreservingPosition();
    }

    private void ZoomInButton_Click(object sender, RoutedEventArgs e) => AdjustZoom(0.1);

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e) => AdjustZoom(-0.1);

    private void AdjustZoom(double delta)
    {
        _settings.FontScale = Math.Round(Math.Clamp(_settings.FontScale + delta, 0.8, 2.0), 2);
        _storage.SaveSettings(_settings);
        ReloadActiveChapterPreservingPosition();
    }

    private void PrevChapterButton_Click(object sender, RoutedEventArgs e) => GoChapter(-1);

    private void NextChapterButton_Click(object sender, RoutedEventArgs e) => GoChapter(1);

    private void SettingsButton_Click(object sender, RoutedEventArgs e) =>
        _ = ShowSettingsAsync();

    private void HelpButton_Click(object sender, RoutedEventArgs e) =>
        _ = ShowHelpAsync();

    private void ToolbarHighlightSwatch_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is string tag && tag.StartsWith("hl:", StringComparison.Ordinal)
            && Enum.TryParse<HighlightColorKind>(tag.Substring(3), out var kind))
        {
            _ = CreateHighlightAsync(kind);
        }
    }

    private void FloatingHighlightSwatch_Click(object sender, RoutedEventArgs e) =>
        ToolbarHighlightSwatch_Click(sender, e);

    private void HighlightBarClose_Click(object sender, RoutedEventArgs e) => HideHighlightBar();

    private async Task OpenFilePickerAsync()
    {
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                ViewMode = PickerViewMode.List,
            };
            picker.FileTypeFilter.Add(".epub");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            StorageFile? file = await picker.PickSingleFileAsync();
            if (file is not null)
            {
                await OpenBookAsync(file.Path);
            }
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Couldn't open the file picker", ex.Message);
        }
    }

    // ------------------------------------------------------------- drag & drop

    private void RootGrid_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Open in Plutonium";
            e.DragUIOverride.IsCaptionVisible = true;
            e.Handled = true;
        }
    }

    private async void RootGrid_Drop(object sender, DragEventArgs e)
    {
        try
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                return;
            }
            var items = await e.DataView.GetStorageItemsAsync();
            var file = items.OfType<StorageFile>()
                .FirstOrDefault(f => f.Path.EndsWith(".epub", StringComparison.OrdinalIgnoreCase));
            if (file is not null)
            {
                await OpenBookAsync(file.Path);
            }
            else
            {
                await ShowMessageAsync("Not an EPUB file",
                    "Plutonium opens .epub files. Drag an .epub file onto the window to read it.");
            }
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Couldn't open that file", ex.Message);
        }
    }

    // --------------------------------------------------------------- keyboard

    private void RootGrid_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        bool ctrl = IsVirtualKeyDown(Windows.System.VirtualKey.Control);
        bool shift = IsVirtualKeyDown(Windows.System.VirtualKey.Shift);
        bool alt = IsVirtualKeyDown(Windows.System.VirtualKey.Menu);
        string key = e.Key switch
        {
            Windows.System.VirtualKey.Right => "ArrowRight",
            Windows.System.VirtualKey.Left => "ArrowLeft",
            Windows.System.VirtualKey.Down => "ArrowDown",
            Windows.System.VirtualKey.Up => "ArrowUp",
            Windows.System.VirtualKey.PageDown => "PageDown",
            Windows.System.VirtualKey.PageUp => "PageUp",
            Windows.System.VirtualKey.Space => " ",
            _ => e.Key.ToString(),
        };
        // WinRT VirtualKey has no Oem* members; map the Win32 VK codes directly.
        if ((int)e.Key == 0xBC) { key = ","; }        // VK_OEM_COMMA (Ctrl+, = settings)
        else if ((int)e.Key == 0xBF) { key = "/"; }   // VK_OEM_2     (Ctrl+/ = help)
        else if ((int)e.Key == 0xBD) { key = "-"; }   // VK_OEM_MINUS (Ctrl+- = zoom out)
        else if ((int)e.Key == 0xBB) { key = "="; }   // VK_OEM_PLUS  (Ctrl+= = zoom in)
        if (HandleKey(key, ctrl, shift, alt))
        {
            e.Handled = true;
        }
    }

    private static bool IsVirtualKeyDown(Windows.System.VirtualKey key) =>
        (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key)
            & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;

    /// <summary>Shared shortcut handling for XAML accelerators and keys
    /// forwarded from the WebView2 page script. Returns true if handled.</summary>
    private bool HandleKey(string rawKey, bool ctrl, bool shift, bool alt)
    {
        string key = rawKey switch
        {
            "Right" => "ArrowRight",
            "Left" => "ArrowLeft",
            "Down" => "ArrowDown",
            "Up" => "ArrowUp",
            _ => rawKey,
        };
        if (key.Length == 1 && key != "/" && key != "," && key != "-" && key != "=" && key != "+")
        {
            key = key.ToUpperInvariant();
        }

        if (alt)
        {
            return false;
        }

        if (ctrl)
        {
            switch (key)
            {
                case "O": _ = OpenFilePickerAsync(); return true;
                case "D": CycleTheme(); return true;
                case "F": FocusSearch(); return true;
                case "W": CloseActiveTab(); return true;
                case "B":
                    if (shift) { ToggleBookmark(); } else { ToggleSidebar(); }
                    return true;
                case "H": _ = CreateHighlightAsync(_settings.LastHighlightColor); return true;
                case ",": _ = ShowSettingsAsync(); return true;
                case "/": _ = ShowHelpAsync(); return true;
                case "=":
                case "+": AdjustZoom(0.1); return true;
                case "-": AdjustZoom(-0.1); return true;
                case "ArrowRight": GoChapter(1); return true;
                case "ArrowLeft": GoChapter(-1); return true;
            }
            return false;
        }

        switch (key)
        {
            case "ArrowRight":
            case "ArrowDown":
            case "PageDown":
                NextPage();
                return true;
            case "ArrowLeft":
            case "ArrowUp":
            case "PageUp":
                PrevPage();
                return true;
            case " ":
                NextPage();
                return true;
            case "Home":
                _ = ExecuteReaderScriptAsync("window.plutonium.scrollToFraction(0)");
                return true;
            case "End":
                _ = ExecuteReaderScriptAsync("window.plutonium.scrollToFraction(1)");
                return true;
        }
        return false;
    }

    private void FocusSearch()
    {
        if (!_settings.SidebarOpen)
        {
            ToggleSidebar();
        }
        ShowSegment("search");
        SearchBox.Focus(FocusState.Programmatic);
        SearchBox.SelectAll();
    }

    // ---------------------------------------------------------------- dialogs

    private async Task ShowMessageAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "OK",
            XamlRoot = RootGrid.XamlRoot,
        };
        await dialog.ShowAsync();
    }

    private async Task<bool> ShowConfirmAsync(string title, string message, string confirmText)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = confirmText,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot,
        };
        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary;
    }

    private async Task ShowHelpAsync()
    {
        var lines = new[]
        {
            ("Ctrl+O", "Open an EPUB file"),
            ("Ctrl+W", "Close the current tab"),
            ("Ctrl+D", "Cycle theme (Dark → Light → Sepia)"),
            ("Ctrl+F", "Focus the search box (plain-text, whole book)"),
            ("Ctrl+B", "Show / hide the sidebar"),
            ("Ctrl+,", "Open settings"),
            ("Ctrl+/", "Show this help"),
            ("Ctrl+Right / Ctrl+Left", "Next / previous chapter"),
            ("→  ↓  PageDown  Space", "Next page"),
            ("←  ↑  PageUp", "Previous page"),
            ("Home / End", "Start / end of chapter"),
            ("Ctrl+Shift+B", "Bookmark / un-bookmark this page"),
            ("Ctrl+H", "Highlight the current selection"),
            ("Ctrl+= / Ctrl+−", "Increase / decrease text size"),
            ("Mouse wheel at chapter end", "Turn to the next chapter (and back)"),
            ("Click a highlighted passage", "View / edit its note"),
            ("Click an image", "Zoom it; drag to pan, scroll to zoom, Esc to close"),
        };

        var panel = new StackPanel { Spacing = 4, Width = 430 };
        foreach (var (shortcut, description) in lines)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"{shortcut}    —    {description}",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        var dialog = new ContentDialog
        {
            Title = "Keyboard shortcuts",
            Content = new ScrollViewer { Content = panel, MaxHeight = 460 },
            CloseButtonText = "Close",
            XamlRoot = RootGrid.XamlRoot,
        };
        await dialog.ShowAsync();
    }

    private async Task ShowSettingsAsync()
    {
        var panel = new StackPanel { Spacing = 10, Width = 430 };

        // Theme
        var themeBox = new ComboBox { Header = "Theme", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (ReaderTheme t in new[] { ReaderTheme.Dark, ReaderTheme.Light, ReaderTheme.Sepia })
        {
            themeBox.Items.Add(ThemeCatalog.DisplayName(t));
        }
        themeBox.SelectedIndex = (int)_settings.Theme;
        themeBox.SelectionChanged += (_, _) =>
        {
            var theme = (ReaderTheme)themeBox.SelectedIndex;
            if (theme != _settings.Theme)
            {
                ApplyTheme(theme);
                _storage.SaveSettings(_settings);
                PaintHighlightSwatches();
            }
        };
        panel.Children.Add(themeBox);

        // Font size
        var fontLabel = new TextBlock { Text = $"Text size: {(int)(_settings.FontScale * 100)}%" };
        var fontSlider = new Slider
        {
            Minimum = 80,
            Maximum = 200,
            StepFrequency = 5,
            Value = _settings.FontScale * 100,
        };
        fontSlider.ValueChanged += (_, _) =>
        {
            fontLabel.Text = $"Text size: {(int)fontSlider.Value}%";
            _settings.FontScale = Math.Round(fontSlider.Value / 100.0, 2);
            ScheduleReloadActiveChapter();
        };
        panel.Children.Add(fontLabel);
        panel.Children.Add(fontSlider);

        // Line spacing presets
        var lineBox = new ComboBox { Header = "Line spacing", HorizontalAlignment = HorizontalAlignment.Stretch };
        lineBox.Items.Add("Tight");
        lineBox.Items.Add("Normal");
        lineBox.Items.Add("Relaxed");
        lineBox.SelectedIndex = _settings.LineSpacing <= 1.35 ? 0 : _settings.LineSpacing >= 1.65 ? 2 : 1;
        lineBox.SelectionChanged += (_, _) =>
        {
            _settings.LineSpacing = lineBox.SelectedIndex switch { 0 => 1.2, 2 => 1.8, _ => 1.5 };
            _storage.SaveSettings(_settings);
            ReloadActiveChapterPreservingPosition();
        };
        panel.Children.Add(lineBox);

        // Margins
        var marginLabel = new TextBlock { Text = $"Margins: {_settings.Margin} px" };
        var marginSlider = new Slider
        {
            Minimum = 0,
            Maximum = 120,
            StepFrequency = 4,
            Value = _settings.Margin,
        };
        marginSlider.ValueChanged += (_, _) =>
        {
            marginLabel.Text = $"Margins: {(int)marginSlider.Value} px";
            _settings.Margin = (int)marginSlider.Value;
            ScheduleReloadActiveChapter();
        };
        panel.Children.Add(marginLabel);
        panel.Children.Add(marginSlider);

        // Columns
        var columnsBox = new ComboBox { Header = "Layout", HorizontalAlignment = HorizontalAlignment.Stretch };
        columnsBox.Items.Add("Single page");
        columnsBox.Items.Add("Double page (two columns)");
        columnsBox.SelectedIndex = _settings.Columns >= 2 ? 1 : 0;
        columnsBox.SelectionChanged += (_, _) =>
        {
            _settings.Columns = columnsBox.SelectedIndex >= 1 ? 2 : 1;
            ColumnsButtonLabel.Text = _settings.Columns >= 2 ? "Double page" : "Single page";
            _storage.SaveSettings(_settings);
            ReloadActiveChapterPreservingPosition();
        };
        panel.Children.Add(columnsBox);

        // Cover on open
        var coverToggle = new ToggleSwitch
        {
            Header = "Show the book cover when a book opens",
            IsOn = _settings.ShowCoverOnOpen,
        };
        coverToggle.Toggled += (_, _) =>
        {
            _settings.ShowCoverOnOpen = coverToggle.IsOn;
            _storage.SaveSettings(_settings);
        };
        panel.Children.Add(coverToggle);

        // Shortcuts reference (read-only)
        panel.Children.Add(new TextBlock { Text = "Keyboard shortcuts", FontWeight = new Windows.UI.Text.FontWeight { Weight = 600 }, Margin = new Thickness(0, 4, 0, 0) });
        panel.Children.Add(new TextBlock
        {
            Text = "Ctrl+O open · Ctrl+W close tab · Ctrl+D theme · Ctrl+F search · Ctrl+B sidebar · " +
                   "Ctrl+, settings · Ctrl+/ help · Ctrl+←/→ chapter · ←/→/PgUp/PgDn pages · " +
                   "Ctrl+Shift+B bookmark · Ctrl+H highlight · Ctrl+=/− zoom",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(ParseHexColor(_palette.TextSecondary)),
        });

        // Clear reading data (two-click confirm to avoid a nested dialog)
        var clearButton = new Button { Content = "Clear all reading data…" };
        bool clearArmed = false;
        clearButton.Click += async (_, _) =>
        {
            if (!clearArmed)
            {
                clearArmed = true;
                clearButton.Content = "Click again to permanently clear positions, highlights, bookmarks & stats";
                return;
            }
            _storage.ClearAllReadingData();
            foreach (var tab in _tabs)
            {
                tab.State = _storage.LoadBookState(tab.State.BookId, tab.Book.FilePath, tab.Book.Title, tab.Book.Author);
                tab.SecondsRead = 0;
            }
            RefreshAllPanels();
            if (_activeTab is not null)
            {
                await LoadChapterAsync(_activeTab, _activeTab.State.ChapterIndex, _activeTab.State.ScrollFraction);
            }
            clearButton.Content = "Reading data cleared ✓";
            clearArmed = false;
        };
        panel.Children.Add(clearButton);

        var dialog = new ContentDialog
        {
            Title = "Plutonium settings",
            Content = new ScrollViewer { Content = panel, MaxHeight = 520 },
            CloseButtonText = "Done",
            XamlRoot = RootGrid.XamlRoot,
        };
        await dialog.ShowAsync();
        _storage.SaveSettings(_settings);
    }

    private DispatcherTimer? _reloadDebounce;

    private void ScheduleReloadActiveChapter()
    {
        _reloadDebounce ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _reloadDebounce.Tick -= ReloadDebounce_Tick;
        _reloadDebounce.Tick += ReloadDebounce_Tick;
        _reloadDebounce.Stop();
        _reloadDebounce.Start();
    }

    private void ReloadDebounce_Tick(object? sender, object e)
    {
        _reloadDebounce?.Stop();
        _storage.SaveSettings(_settings);
        ReloadActiveChapterPreservingPosition();
    }

    // ------------------------------------------------------------------ images

    private async Task LoadHomeLogoAsync()
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "plutonium_logo.png");
            if (!File.Exists(path))
            {
                path = Path.Combine(AppContext.BaseDirectory, "plutonium_logo.png");
            }
            if (File.Exists(path))
            {
                LogoImageHome.Source = await BitmapFromFileAsync(path);
            }
        }
        catch
        {
            // Logo is decorative; ignore failures.
        }
    }

    internal static async Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage> BitmapFromFileAsync(string path)
    {
        using var stream = File.OpenRead(path);
        var randomAccess = new InMemoryRandomAccessStream();
        await stream.CopyToAsync(randomAccess.AsStream());
        randomAccess.Seek(0);
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
        await bitmap.SetSourceAsync(randomAccess);
        return bitmap;
    }

    internal static async Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage> BitmapFromBytesAsync(byte[] bytes)
    {
        var randomAccess = new InMemoryRandomAccessStream();
        await randomAccess.WriteAsync(bytes.AsBuffer());
        randomAccess.Seek(0);
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
        await bitmap.SetSourceAsync(randomAccess);
        return bitmap;
    }
}
