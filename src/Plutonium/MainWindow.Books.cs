using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Plutonium.Core;
using Windows.UI;

namespace Plutonium;

/// <summary>One open book (one tab). The single WebView2 control is reused
/// across tabs; switching tabs reloads that book's chapter at its saved
/// scroll position.</summary>
internal sealed class BookTab
{
    public required EpubBookData Book { get; init; }
    public required BookState State { get; set; }
    public int ChapterIndex { get; set; }
    public double ScrollFraction { get; set; }
    public int CurrentPage { get; set; } = 1;
    public int TotalPages { get; set; } = 1;
    public long SecondsRead { get; set; }
    public string CacheDir { get; set; } = "";
}

internal sealed class SelectionInfo
{
    public string Text { get; set; } = "";
    public string Prefix { get; set; } = "";
    public string Suffix { get; set; } = "";
}

internal sealed class PendingRestore
{
    public int Sequence { get; set; }
    public double Fraction { get; set; }
    public string? Fragment { get; set; }
    public string? FindText { get; set; }
    public bool Done { get; set; }
}

public sealed partial class MainWindow
{
    private Task? _webViewInitTask;
    private BookTab? _coverAwaitingTab;
    private List<SearchResult> _currentSearchResults = new();

    private static string LocalDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Plutonium");

    // ------------------------------------------------------------------ timers

    private void StartTimers()
    {
        // Reading-time tracker: one second per tick while a book is on
        // screen, the window is active and the cover splash is not showing.
        _statTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statTimer.Tick += (_, _) =>
        {
            if (_activeTab is not null && _isWindowActive
                && CoverOverlay.Visibility != Visibility.Visible
                && HomePanel.Visibility != Visibility.Visible)
            {
                _activeTab.SecondsRead++;
                if (_activeTab.SecondsRead % 15 == 0)
                {
                    RefreshStatsPanel();
                }
            }
        };
        _statTimer.Start();

        // Periodic auto-save of reading position every 30 seconds.
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _saveTimer.Tick += (_, _) => SaveActiveState();
        _saveTimer.Start();
    }

    private void SaveActiveState()
    {
        if (_activeTab is not null)
        {
            SaveTabState(_activeTab);
        }
    }

    private void SaveAll()
    {
        foreach (var tab in _tabs)
        {
            SaveTabState(tab);
        }
        _storage.SaveSettings(_settings);
    }

    private void SaveTabState(BookTab tab)
    {
        var state = tab.State;
        state.ChapterIndex = tab.ChapterIndex;
        if (tab.ChapterIndex >= 0 && tab.ChapterIndex < tab.Book.Chapters.Count)
        {
            state.ChapterHref = tab.Book.Chapters[tab.ChapterIndex].Href;
        }
        state.ScrollFraction = tab.ScrollFraction;
        state.Page = tab.CurrentPage;
        state.Stats.TotalReadingSeconds = tab.SecondsRead;
        state.Stats.MaxPageReached = Math.Max(state.Stats.MaxPageReached, tab.CurrentPage);
        state.Stats.LastOpenedUtc = DateTime.UtcNow;
        try
        {
            _storage.SaveBookState(state);
        }
        catch
        {
            // Persistence failures should never crash a reading session.
        }
    }

    // -------------------------------------------------------------- open books

    private async Task OpenBookAsync(string path)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch
        {
            fullPath = path;
        }

        var existing = _tabs.FirstOrDefault(t =>
            string.Equals(t.Book.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            await ActivateTabAsync(existing, showCover: false);
            return;
        }

        EpubBookData book;
        try
        {
            book = await Task.Run(() => EpubParser.Parse(fullPath));
        }
        catch (EpubDrmException ex)
        {
            await ShowMessageAsync("DRM-protected book", ex.Message);
            return;
        }
        catch (EpubException ex)
        {
            await ShowMessageAsync("Couldn't open this EPUB", ex.Message + "\n\n" + fullPath);
            return;
        }
        catch (Exception ex)
        {
            CrashLog.Exception("OpenBook", ex);
            await ShowMessageAsync("Couldn't open this EPUB",
                "Something went wrong opening this book:\n" + ex.Message);
            return;
        }

        string bookId = StorageService.GetBookId(book);
        var state = _storage.LoadBookState(bookId, book.FilePath, book.Title, book.Author);
        state.Stats.Sessions += 1;
        state.Stats.LastOpenedUtc = DateTime.UtcNow;

        var tab = new BookTab
        {
            Book = book,
            State = state,
            ChapterIndex = Math.Clamp(state.ChapterIndex, 0, book.Chapters.Count - 1),
            ScrollFraction = state.ScrollFraction,
            CurrentPage = Math.Max(1, state.Page),
            SecondsRead = state.Stats.TotalReadingSeconds,
            CacheDir = Path.Combine(LocalDataDir, "content", bookId),
        };
        try
        {
            ExtractResources(tab);
        }
        catch
        {
            // If extraction fails the chapter text still renders; embedded
            // images may be missing for this book.
        }

        _tabs.Add(tab);
        _settings.TouchRecent(fullPath, book.Title);
        _storage.SaveSettings(_settings);

        bool showCover = _settings.ShowCoverOnOpen && book.CoverImage is { Length: > 0 };
        await ActivateTabAsync(tab, showCover);
        RefreshHome();
        CrashLog.Mark($"Opened book: {book.Title}");
    }

    private static void ExtractResources(BookTab tab)
    {
        Directory.CreateDirectory(tab.CacheDir);
        string root = Path.GetFullPath(tab.CacheDir);
        foreach (var (relativePath, bytes) in tab.Book.Resources)
        {
            try
            {
                string destination = Path.GetFullPath(Path.Combine(
                    root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
                if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.WriteAllBytes(destination, bytes);
            }
            catch
            {
                // Skip individual broken resources.
            }
        }
    }

    private async Task ActivateTabAsync(BookTab tab, bool showCover)
    {
        if (_activeTab is not null && !ReferenceEquals(_activeTab, tab))
        {
            SaveTabState(_activeTab);
        }
        _activeTab = tab;
        Title = $"{tab.Book.Title} — Plutonium";

        HomePanel.Visibility = Visibility.Collapsed;
        HighlightBar.Visibility = Visibility.Collapsed;
        _pendingSelection = null;
        RefreshAllPanels();
        RenderTabBar();
        UpdateStatusBar();

WebViewHost.Visibility = Visibility.Visible;

        if (showCover && tab.Book.CoverImage is { Length: > 0 })
        {
            _coverAwaitingTab = tab;
            try
            {
                CoverImageControl.Source = await BitmapFromBytesAsync(tab.Book.CoverImage);
            }
            catch
            {
                CoverImageControl.Source = null;
            }
            CoverTitleText.Text = tab.Book.Title;
            CoverAuthorText.Text = tab.Book.Author;
            CoverOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            CoverOverlay.Visibility = Visibility.Collapsed;
            await LoadChapterAsync(tab, tab.ChapterIndex, tab.ScrollFraction);
        }
    }

    private async void ContinueReadingButton_Click(object sender, RoutedEventArgs e)
    {
        CoverOverlay.Visibility = Visibility.Collapsed;
        var tab = _coverAwaitingTab ?? _activeTab;
        _coverAwaitingTab = null;
        if (tab is not null)
        {
            await LoadChapterAsync(tab, tab.ChapterIndex, tab.ScrollFraction);
        }
    }

    // -------------------------------------------------------------------- tabs

    private void RenderTabBar()
    {
        TabPanel.Children.Clear();
        foreach (var tab in _tabs)
        {
            bool isActive = ReferenceEquals(tab, _activeTab);
            var foreground = isActive
                ? new SolidColorBrush(Microsoft.UI.Colors.White)
                : (Brush)Application.Current.Resources["ThemeTextBrush"];

            var title = new TextBlock
            {
                Text = tab.Book.Title,
                MaxWidth = 190,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = foreground,
            };
            var close = new Button
            {
                Content = new TextBlock { Text = "✕", FontSize = 11 },
                Padding = new Thickness(5, 1, 5, 1),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Foreground = foreground,
                VerticalAlignment = VerticalAlignment.Center,
            };
            close.Click += (_, _) => _ = CloseTabAsync(tab);

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { title, close },
            };

            var border = new Border
            {
                Padding = new Thickness(10, 3, 10, 3),
                CornerRadius = new CornerRadius(6),
                Background = isActive
                    ? new SolidColorBrush(ParseHexColor(_palette.Accent))
                    : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderBrush = isActive
                    ? new SolidColorBrush(Microsoft.UI.Colors.Transparent)
                    : (Brush)Application.Current.Resources["ThemeBorderBrush"],
                BorderThickness = new Thickness(1),
                Child = row,
                Margin = new Thickness(0, 0, 2, 0),
            };
            border.PointerPressed += (_, e) =>
            {
                var point = e.GetCurrentPoint(border);
                if (point.Properties.IsMiddleButtonPressed)
                {
                    _ = CloseTabAsync(tab);
                    return;
                }
                if (e.OriginalSource is DependencyObject source
                    && IsInsideElement(source, close))
                {
                    return;
                }
                if (!ReferenceEquals(_activeTab, tab))
                {
                    _ = ActivateTabAsync(tab, showCover: false);
                }
            };
            TabPanel.Children.Add(border);
        }
    }

    private static bool IsInsideElement(DependencyObject? obj, DependencyObject parent)
    {
        var current = obj;
        while (current is not null)
        {
            if (ReferenceEquals(current, parent))
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void CloseActiveTab()
    {
        if (_activeTab is not null)
        {
            _ = CloseTabAsync(_activeTab);
        }
    }

    private async Task CloseTabAsync(BookTab tab)
    {
        SaveTabState(tab);
        _tabs.Remove(tab);
        try
        {
            if (Directory.Exists(tab.CacheDir))
            {
                Directory.Delete(tab.CacheDir, recursive: true);
            }
        }
        catch
        {
            // Cache cleanup is best-effort.
        }

        if (ReferenceEquals(_activeTab, tab))
        {
            _activeTab = null;
            if (_tabs.Count > 0)
            {
                await ActivateTabAsync(_tabs[^1], showCover: false);
                return;
            }
            ShowHome();
        }
        RenderTabBar();
        RefreshHome();
    }

    private void ShowHome()
    {
        _activeTab = null;
        Title = "Plutonium — EPUB Reader";
        CoverOverlay.Visibility = Visibility.Collapsed;
        HighlightBar.Visibility = Visibility.Collapsed;
        WebViewHost.Visibility = Visibility.Collapsed;
        HomePanel.Visibility = Visibility.Visible;
        RenderTabBar();
        RefreshAllPanels();
        RefreshHome();
        UpdateStatusBar();
    }

    // -------------------------------------------------------------- chapter load

    private async Task LoadChapterAsync(BookTab tab, int chapterIndex, double fraction,
        string? fragment = null, string? findText = null)
    {
        if (tab.Book.Chapters.Count == 0)
        {
            return;
        }
        int index = Math.Clamp(chapterIndex, 0, tab.Book.Chapters.Count - 1);
        tab.ChapterIndex = index;
        var chapter = tab.Book.Chapters[index];

        var display = new ReaderDisplaySettings
        {
            FontScale = _settings.FontScale,
            LineSpacing = _settings.LineSpacing,
            Margin = _settings.Margin,
            Columns = _settings.Columns,
        };
        var highlights = tab.State.Highlights
            .Where(h => h.ChapterIndex == index
                || string.Equals(h.ChapterHref, chapter.Href, StringComparison.OrdinalIgnoreCase))
            .ToList();

        string html = HtmlRenderer.RenderChapterHtml(
            tab.Book, chapter, _palette, display, highlights, ResourceMode.VirtualHost);

        int sequence = ++_navSequence;
        _pendingRestore = new PendingRestore
        {
            Sequence = sequence,
            Fraction = fraction,
            Fragment = fragment,
            FindText = findText,
        };
        tab.ScrollFraction = fraction;

        try
        {
            Directory.CreateDirectory(tab.CacheDir);
            // A unique file per navigation avoids Windows file-locking clashes
            // with the copy WebView2 may still be reading, and lets rapid
            // chapter changes race safely.
            string chapterFile = $"__chapter_{sequence}.html";
            File.WriteAllText(Path.Combine(tab.CacheDir, chapterFile), html, Encoding.UTF8);
            try
            {
                foreach (string stale in Directory.EnumerateFiles(tab.CacheDir, "__chapter_*.html"))
                {
                    if (!string.Equals(Path.GetFileName(stale), chapterFile, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(stale);
                    }
                }
            }
            catch
            {
                // Stale chapter files are harmless clutter.
            }
            await EnsureWebViewAsync();
            var core = ReaderWebView?.CoreWebView2;
            if (!_webViewReady || core is null)
            {
                return;
            }
            core.SetVirtualHostNameToFolderMapping(
                HtmlRenderer.VirtualHost, tab.CacheDir,
                CoreWebView2HostResourceAccessKind.Allow);
            core.Navigate(
                $"https://{HtmlRenderer.VirtualHost}/{chapterFile}?t={sequence}");
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            CrashLog.Exception("LoadChapter (WebView2)", ex);
            // EnsureCoreWebView2Async surfaces a missing WebView2 runtime as a
            // COMException in the Windows App SDK projection.
            await ShowMessageAsync("WebView2 runtime missing",
                "Plutonium displays books with the Microsoft Edge WebView2 runtime, which isn't installed (or failed to start) on this PC. " +
                "Install the Evergreen WebView2 runtime from Microsoft and try again." +
                $"\n\n({ex.HResult:X8})");
        }
        catch (Exception ex)
        {
            CrashLog.Exception("LoadChapter", ex);
            await ShowMessageAsync("Couldn't display this chapter", ex.Message);
        }

        UpdateStatusBar();
        RefreshTocPanel();
        UpdateBookmarkButton();
    }

    private void ReloadActiveChapterPreservingPosition()
    {
        if (_activeTab is not null && _webViewReady)
        {
            _ = LoadChapterAsync(_activeTab, _activeTab.ChapterIndex, _activeTab.ScrollFraction);
        }
    }

    private void GoChapter(int delta) => _ = GoChapterAsync(delta);

    private async Task GoChapterAsync(int delta)
    {
        var tab = _activeTab;
        if (tab is null)
        {
            return;
        }
        int next = Math.Clamp(tab.ChapterIndex + delta, 0, tab.Book.Chapters.Count - 1);
        if (next == tab.ChapterIndex)
        {
            return;
        }
        SaveTabState(tab);
        await LoadChapterAsync(tab, next, 0);
    }

    private void NextPage()
    {
        if (_activeTab is null || !_webViewReady)
        {
            return;
        }
        if (_activeTab.ScrollFraction > 0.995)
        {
            GoChapter(1);
            return;
        }
        _ = ExecuteReaderScriptAsync("window.plutonium.nextPage()");
    }

    private void PrevPage()
    {
        if (_activeTab is null || !_webViewReady)
        {
            return;
        }
        if (_activeTab.ScrollFraction < 0.005)
        {
            GoChapter(-1);
            return;
        }
        _ = ExecuteReaderScriptAsync("window.plutonium.prevPage()");
    }

    // ----------------------------------------------------------------- WebView2

    private Task EnsureWebViewAsync()
    {
        if (_webViewReady)
        {
            return Task.CompletedTask;
        }
        _webViewInitTask ??= InitWebViewAsync();
        return _webViewInitTask;
    }

    private async Task InitWebViewAsync()
    {
        CrashLog.Mark("WebView2 init begin");
        if (ReaderWebView is null)
        {
            // Created in code (not XAML) so the home screen never depends
            // on WebView2 native activation; failures land in the caller's
            // catch and become a friendly dialog instead of a dead app.
            ReaderWebView = new Microsoft.UI.Xaml.Controls.WebView2();
            WebViewHost.Child = ReaderWebView;
            CrashLog.Mark("WebView2 control created");
        }
        string userDataFolder = Path.Combine(LocalDataDir, "WebView2");
        Directory.CreateDirectory(userDataFolder);
        var environment = await CoreWebView2Environment.CreateWithOptionsAsync(
            null, userDataFolder, new CoreWebView2EnvironmentOptions());
        CrashLog.Mark("WebView2 environment created");
        await ReaderWebView.EnsureCoreWebView2Async(environment);
        CrashLog.Mark("WebView2 ready");

        var core = ReaderWebView.CoreWebView2;
        if (core is null)
        {
            return;
        }
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.NavigationStarting += (_, args) =>
        {
            string allowedPrefix = "https://" + HtmlRenderer.VirtualHost + "/";
            if (!args.Uri.StartsWith(allowedPrefix, StringComparison.OrdinalIgnoreCase)
                && !args.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
            {
                args.Cancel = true;
            }
        };
        core.WebMessageReceived += OnWebViewMessage;
        ReaderWebView.NavigationCompleted += ReaderWebView_NavigationCompleted;
        _webViewReady = true;
    }

    private async void ReaderWebView_NavigationCompleted(
        object sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess)
        {
            return;
        }
        var pending = _pendingRestore;
        if (pending is null || pending.Done)
        {
            return;
        }
        pending.Done = true;

        if (!string.IsNullOrEmpty(pending.Fragment))
        {
            string result = await ExecuteReaderScriptAsync(
                $"window.plutonium.scrollToFragment({JsonSerializer.Serialize(pending.Fragment)})");
            if (result.Trim() == "false" && pending.Fraction > 0)
            {
                await ExecuteReaderScriptAsync(
                    $"window.plutonium.scrollToFraction({pending.Fraction.ToString(CultureInfo.InvariantCulture)})");
            }
        }
        else if (!string.IsNullOrEmpty(pending.FindText))
        {
            string result = await ExecuteReaderScriptAsync(
                $"window.plutonium.scrollToText({JsonSerializer.Serialize(pending.FindText)})");
            if (result.Trim() == "false" && pending.Fraction > 0)
            {
                await ExecuteReaderScriptAsync(
                    $"window.plutonium.scrollToFraction({pending.Fraction.ToString(CultureInfo.InvariantCulture)})");
            }
        }
        else
        {
            await ExecuteReaderScriptAsync(
                $"window.plutonium.scrollToFraction({pending.Fraction.ToString(CultureInfo.InvariantCulture)})");
        }
        UpdateStatusBar();
    }

    private async Task<string> ExecuteReaderScriptAsync(string script)
    {
        if (!_webViewReady)
        {
            return "";
        }
        try
        {
            return ReaderWebView is null ? "" : await ReaderWebView.ExecuteScriptAsync(script);
        }
        catch
        {
            return "";
        }
    }

    private void OnWebViewMessage(
        CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using var doc = JsonDocument.Parse(args.WebMessageAsJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp)
                || typeProp.GetString() is not string type)
            {
                return;
            }

            switch (type)
            {
                case "scroll":
                    HandleScrollMessage(root);
                    break;
                case "selection":
                    _pendingSelection = new SelectionInfo
                    {
                        Text = GetString(root, "text"),
                        Prefix = GetString(root, "prefix"),
                        Suffix = GetString(root, "suffix"),
                    };
                    if (!string.IsNullOrWhiteSpace(_pendingSelection.Text))
                    {
                        HighlightBar.Visibility = Visibility.Visible;
                    }
                    break;
                case "highlightClick":
                    _ = ShowHighlightNoteAsync(GetString(root, "id"));
                    break;
                case "link":
                    _ = HandleLinkAsync(GetString(root, "href"));
                    break;
                case "nextChapter":
                    GoChapter(1);
                    break;
                case "prevChapter":
                    GoChapter(-1);
                    break;
                case "key":
                    HandleKey(GetString(root, "key"),
                        GetBool(root, "ctrl"), GetBool(root, "shift"), GetBool(root, "alt"));
                    break;
            }
        }
        catch
        {
            // Malformed messages from the page are ignored.
        }
    }

    private static string GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? ""
            : "";

    private static bool GetBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.True;

    private void HandleScrollMessage(JsonElement root)
    {
        var tab = _activeTab;
        if (tab is null)
        {
            return;
        }
        double fraction = root.TryGetProperty("fraction", out var f) && f.ValueKind == JsonValueKind.Number
            ? f.GetDouble()
            : tab.ScrollFraction;
        double scrollHeight = root.TryGetProperty("scrollHeight", out var sh) && sh.ValueKind == JsonValueKind.Number
            ? sh.GetDouble() : 0;
        double clientHeight = root.TryGetProperty("clientHeight", out var ch) && ch.ValueKind == JsonValueKind.Number
            ? ch.GetDouble() : 0;

        tab.ScrollFraction = Math.Clamp(fraction, 0, 1);
        if (clientHeight > 0 && scrollHeight > 0)
        {
            tab.TotalPages = Math.Max(1, (int)Math.Ceiling(scrollHeight / clientHeight));
            tab.CurrentPage = tab.TotalPages <= 1
                ? 1
                : Math.Clamp((int)Math.Floor(tab.ScrollFraction * (tab.TotalPages - 1)) + 1, 1, tab.TotalPages);
        }
        UpdateStatusBar();
        UpdateBookmarkButton();
    }

    private async Task HandleLinkAsync(string href)
    {
        var tab = _activeTab;
        if (tab is null || string.IsNullOrEmpty(href))
        {
            return;
        }
        if (href.StartsWith('#'))
        {
            await ExecuteReaderScriptAsync(
                $"window.plutonium.scrollToFragment({JsonSerializer.Serialize(href[1..])})");
            return;
        }
        if (href.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || href.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await Windows.System.Launcher.LaunchUriAsync(new Uri(href));
            }
            catch
            {
                // Ignore broken external links.
            }
            return;
        }
        var (file, fragment) = EpubParser.SplitFragment(href);
        var chapter = tab.Book.ChapterByHref(file);
        if (chapter is not null)
        {
            await LoadChapterAsync(tab, chapter.Index, 0, fragment);
        }
    }

    // --------------------------------------------------------------- highlights

    private async Task CreateHighlightAsync(HighlightColorKind color)
    {
        var tab = _activeTab;
        if (tab is null)
        {
            return;
        }
        _settings.LastHighlightColor = color;
        PaintHighlightSwatches();
        _storage.SaveSettings(_settings);

        var selection = _pendingSelection;
        if (selection is null || string.IsNullOrWhiteSpace(selection.Text))
        {
            string quoted = await ExecuteReaderScriptAsync("window.getSelection().toString()");
            string text = "";
            if (!string.IsNullOrEmpty(quoted))
            {
                try
                {
                    text = JsonSerializer.Deserialize<string>(quoted) ?? "";
                }
                catch
                {
                    text = quoted.Trim('"');
                }
            }
            if (string.IsNullOrWhiteSpace(text))
            {
                await ShowMessageAsync("No text selected",
                    "Select some text in the book first, then choose a highlight colour (or press Ctrl+H).");
                return;
            }
            selection = new SelectionInfo { Text = text };
        }

        var highlight = new Highlight
        {
            ChapterHref = tab.Book.Chapters[tab.ChapterIndex].Href,
            ChapterIndex = tab.ChapterIndex,
            Quote = selection.Text,
            Prefix = selection.Prefix,
            Suffix = selection.Suffix,
            Color = color,
        };
        tab.State.Highlights.Add(highlight);
        SaveTabState(tab);
        HideHighlightBar();
        await LoadChapterAsync(tab, tab.ChapterIndex, tab.ScrollFraction);
        RefreshHighlightsPanel();
    }

    private void HideHighlightBar()
    {
        HighlightBar.Visibility = Visibility.Collapsed;
        _pendingSelection = null;
        _ = ExecuteReaderScriptAsync("window.getSelection().removeAllRanges()");
    }

    private async Task ShowHighlightNoteAsync(string highlightId)
    {
        var tab = _activeTab;
        var highlight = tab?.State.Highlights.FirstOrDefault(h => h.Id == highlightId);
        if (tab is null || highlight is null)
        {
            return;
        }

        var selectedColor = highlight.Color;
        var noteBox = new TextBox
        {
            Text = highlight.Note,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 90,
            PlaceholderText = "Write a note for this highlight…",
        };

        var swatches = new List<Button>();
        var colorRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (HighlightColorKind kind in Enum.GetValues<HighlightColorKind>())
        {
            var button = new Button
            {
                Content = new TextBlock { Text = kind.ToString(), FontSize = 11 },
                Background = new SolidColorBrush(ParseHexColor(_palette.HighlightSolidCss(kind))),
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black),
                Padding = new Thickness(8, 3, 8, 3),
                Tag = kind,
            };
            button.Click += (_, _) =>
            {
                selectedColor = kind;
                RefreshNoteSwatches(swatches, selectedColor);
            };
            swatches.Add(button);
            colorRow.Children.Add(button);
        }
        RefreshNoteSwatches(swatches, selectedColor);

        var panel = new StackPanel { Spacing = 8, Width = 420 };
        panel.Children.Add(new TextBlock
        {
            Text = "“" + highlight.Quote + "”",
            FontStyle = Windows.UI.Text.FontStyle.Italic,
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(colorRow);
        panel.Children.Add(noteBox);

        var dialog = new ContentDialog
        {
            Title = "Highlight & note",
            Content = panel,
            PrimaryButtonText = "Save",
            SecondaryButtonText = "Delete highlight",
            CloseButtonText = "Cancel",
            XamlRoot = RootGrid.XamlRoot,
        };
        var result = await dialog.ShowAsync();

        if (result == ContentDialogResult.Primary)
        {
            highlight.Note = noteBox.Text?.Trim() ?? "";
            highlight.Color = selectedColor;
            _settings.LastHighlightColor = selectedColor;
            PaintHighlightSwatches();
            SaveTabState(tab);
            await LoadChapterAsync(tab, tab.ChapterIndex, tab.ScrollFraction);
            RefreshHighlightsPanel();
        }
        else if (result == ContentDialogResult.Secondary)
        {
            tab.State.Highlights.Remove(highlight);
            SaveTabState(tab);
            await LoadChapterAsync(tab, tab.ChapterIndex, tab.ScrollFraction);
            RefreshHighlightsPanel();
        }
    }

    private static void RefreshNoteSwatches(List<Button> swatches, HighlightColorKind selected)
    {
        foreach (var button in swatches)
        {
            bool isSelected = button.Tag is HighlightColorKind kind && kind == selected;
            button.BorderThickness = new Thickness(isSelected ? 3 : 1);
            button.BorderBrush = new SolidColorBrush(isSelected ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Transparent);
        }
    }

    private async Task JumpToHighlightAsync(Highlight highlight)
    {
        var tab = _activeTab;
        if (tab is null)
        {
            return;
        }
        string needle = highlight.Quote.Length > 120 ? highlight.Quote[..120] : highlight.Quote;
        await LoadChapterAsync(tab, highlight.ChapterIndex, 0, findText: needle);
    }

    // ---------------------------------------------------------------- bookmarks

    private void ToggleBookmark()
    {
        var tab = _activeTab;
        if (tab is null)
        {
            return;
        }
        var existing = tab.State.Bookmarks.FirstOrDefault(b =>
            b.ChapterIndex == tab.ChapterIndex
            && Math.Abs(b.ScrollFraction - tab.ScrollFraction) < 0.03);
        if (existing is not null)
        {
            tab.State.Bookmarks.Remove(existing);
        }
        else
        {
            var chapter = tab.Book.Chapters[tab.ChapterIndex];
            tab.State.Bookmarks.Add(new Bookmark
            {
                ChapterHref = chapter.Href,
                ChapterIndex = tab.ChapterIndex,
                ChapterTitle = chapter.Title,
                ScrollFraction = tab.ScrollFraction,
                Page = tab.CurrentPage,
            });
        }
        SaveTabState(tab);
        UpdateBookmarkButton();
        RefreshBookmarksPanel();
    }

    private bool IsCurrentPositionBookmarked()
    {
        var tab = _activeTab;
        return tab is not null && tab.State.Bookmarks.Any(b =>
            b.ChapterIndex == tab.ChapterIndex
            && Math.Abs(b.ScrollFraction - tab.ScrollFraction) < 0.03);
    }

    private void UpdateBookmarkButton()
    {
        bool bookmarked = IsCurrentPositionBookmarked();
        BookmarkButtonLabel.Text = bookmarked ? "★ Bookmarked" : "☆ Bookmark";
        BookmarkButtonLabel.Foreground = bookmarked
            ? new SolidColorBrush(ParseHexColor(_palette.BookmarkStar))
            : (Brush)Application.Current.Resources["ThemeTextBrush"];
    }

    // -------------------------------------------------------------------- search

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchDebounce ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _searchDebounce.Tick -= SearchDebounce_Tick;
        _searchDebounce.Tick += SearchDebounce_Tick;
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private void SearchDebounce_Tick(object? sender, object e)
    {
        _searchDebounce?.Stop();
        _ = DoSearchAsync(SearchBox.Text ?? "");
    }

    private void SearchBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            _searchDebounce?.Stop();
            _ = DoSearchAsync(SearchBox.Text ?? "");
            e.Handled = true;
        }
    }

    private async Task DoSearchAsync(string query)
    {
        var tab = _activeTab;
        SearchResultsPanel.Children.Clear();
        if (tab is null)
        {
            SearchStatusText.Text = "Open a book to search inside it.";
            return;
        }
        if (string.IsNullOrWhiteSpace(query))
        {
            _currentSearchResults.Clear();
            SearchStatusText.Text = "";
            return;
        }
        SearchStatusText.Text = "Searching…";
        string term = query.Trim();
        var results = await Task.Run(() => BookSearch.Search(tab.Book, term));
        if (!ReferenceEquals(_activeTab, tab))
        {
            return;
        }
        _currentSearchResults = results;
        RenderSearchResults(results, term);
        if (!_settings.SidebarOpen)
        {
            ToggleSidebar();
        }
        ShowSegment("search");
    }

    private void JumpPageBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter)
        {
            return;
        }
        var tab = _activeTab;
        if (tab is null)
        {
            return;
        }
        if (int.TryParse(JumpPageBox.Text, out int page)
            && page >= 1 && page <= Math.Max(1, tab.TotalPages))
        {
            double fraction = tab.TotalPages <= 1
                ? 0
                : (page - 1) / (double)(tab.TotalPages - 1);
            tab.ScrollFraction = fraction;
            _ = ExecuteReaderScriptAsync(
                $"window.plutonium.scrollToFraction({fraction.ToString(CultureInfo.InvariantCulture)})");
        }
        else
        {
            PageText.Text = $"Page must be between 1 and {Math.Max(1, tab.TotalPages)}";
        }
        e.Handled = true;
    }
}
