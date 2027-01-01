using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Plutonium.Core;
using Windows.UI;

namespace Plutonium;

public sealed partial class MainWindow
{
    // ------------------------------------------------------------------ sidebar

    private void ApplySidebarState()
    {
        bool open = _settings.SidebarOpen;
        SidebarColumn.Width = new GridLength(open ? 300 : 0);
        SidebarPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToggleSidebar()
    {
        _settings.SidebarOpen = !_settings.SidebarOpen;
        ApplySidebarState();
        _storage.SaveSettings(_settings);
        if (_settings.SidebarOpen)
        {
            RefreshAllPanels();
        }
    }

    private void SegmentButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is string key)
        {
            ShowSegment(key);
            if (key == "stats")
            {
                RefreshStatsPanel();
            }
        }
    }

    private void ShowSegment(string key)
    {
        _currentSegment = key;
        TocPanel.Visibility = key == "toc" ? Visibility.Visible : Visibility.Collapsed;
        BookmarksPanel.Visibility = key == "bookmarks" ? Visibility.Visible : Visibility.Collapsed;
        HighlightsPanel.Visibility = key == "highlights" ? Visibility.Visible : Visibility.Collapsed;
        StatsPanel.Visibility = key == "stats" ? Visibility.Visible : Visibility.Collapsed;
        SearchPanel.Visibility = key == "search" ? Visibility.Visible : Visibility.Collapsed;

        StyleSegmentButton(SegTocButton, key == "toc");
        StyleSegmentButton(SegBookmarksButton, key == "bookmarks");
        StyleSegmentButton(SegHighlightsButton, key == "highlights");
        StyleSegmentButton(SegStatsButton, key == "stats");
        StyleSegmentButton(SegSearchButton, key == "search");
    }

    private void StyleSegmentButton(Button button, bool selected)
    {
        button.Background = selected
            ? new SolidColorBrush(ParseHexColor(_palette.Accent))
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.Foreground = selected
            ? new SolidColorBrush(Microsoft.UI.Colors.White)
            : (Brush)Application.Current.Resources["ThemeTextBrush"];
    }

    private void RefreshAllPanels()
    {
        RefreshTocPanel();
        RefreshBookmarksPanel();
        RefreshHighlightsPanel();
        RefreshStatsPanel();
        UpdateBookmarkButton();
    }

    private TextBlock PlaceholderText(string text) => new()
    {
        Text = text,
        Foreground = (Brush)Application.Current.Resources["ThemeSecondaryBrush"],
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(8),
        FontSize = 13,
    };

    private Button RowButton(UIElement content)
    {
        return new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 5, 8, 5),
        };
    }

    // ---------------------------------------------------------------------- TOC

    private void RefreshTocPanel()
    {
        TocListPanel.Children.Clear();
        var tab = _activeTab;
        if (tab is null)
        {
            TocListPanel.Children.Add(PlaceholderText("Open a book to see its table of contents."));
            return;
        }

        TocListPanel.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(tab.Book.Author)
                ? tab.Book.Title
                : $"{tab.Book.Title} — {tab.Book.Author}",
            FontWeight = new Windows.UI.Text.FontWeight { Weight = 600 },
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(8, 6, 8, 2),
        });

        bool markedActive = false;
        foreach (var entry in tab.Book.Toc)
        {
            var captured = entry;
            var text = new TextBlock
            {
                Text = captured.Title,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(captured.Depth * 16, 0, 0, 0),
            };
            var button = RowButton(text);

            var chapter = string.IsNullOrEmpty(captured.ChapterHref)
                ? null
                : tab.Book.ChapterByHref(captured.ChapterHref);
            if (!markedActive && chapter is not null && chapter.Index == tab.ChapterIndex)
            {
                button.Background = new SolidColorBrush(ParseHexColor(_palette.Accent, 0x40));
                markedActive = true;
            }

            button.Click += async (_, _) =>
            {
                var active = _activeTab;
                if (active is null || string.IsNullOrEmpty(captured.ChapterHref))
                {
                    return;
                }
                var target = active.Book.ChapterByHref(captured.ChapterHref);
                if (target is null)
                {
                    ChapterStatusText.Text = $"“{captured.Title}” isn't part of this book's reading order.";
                    return;
                }
                await LoadChapterAsync(active, target.Index, 0, captured.Fragment);
            };
            TocListPanel.Children.Add(button);
        }
    }

    // ---------------------------------------------------------------- bookmarks

    private void RefreshBookmarksPanel()
    {
        BookmarksListPanel.Children.Clear();
        var tab = _activeTab;
        if (tab is null)
        {
            BookmarksListPanel.Children.Add(PlaceholderText("Open a book to see its bookmarks."));
            return;
        }
        if (tab.State.Bookmarks.Count == 0)
        {
            BookmarksListPanel.Children.Add(PlaceholderText(
                "No bookmarks yet. Press Ctrl+Shift+B (or the ☆ Bookmark button) to bookmark this page."));
            return;
        }

        foreach (var bookmark in tab.State.Bookmarks.OrderByDescending(b => b.CreatedUtc))
        {
            var captured = bookmark;
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = $"★ {captured.ChapterTitle}",
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            panel.Children.Add(new TextBlock
            {
                Text = $"Page {captured.Page} · {captured.CreatedUtc.ToLocalTime():g}",
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["ThemeSecondaryBrush"],
            });
            var button = RowButton(panel);
            button.Click += async (_, _) =>
            {
                var active = _activeTab;
                if (active is not null)
                {
                    await LoadChapterAsync(active, captured.ChapterIndex, captured.ScrollFraction);
                }
            };
            BookmarksListPanel.Children.Add(button);
        }
    }

    // ------------------------------------------------------- highlights & notes

    private void HighlightSearchBox_TextChanged(object sender, TextChangedEventArgs e) =>
        RefreshHighlightsPanel();

    private void RefreshHighlightsPanel()
    {
        HighlightsListPanel.Children.Clear();
        var tab = _activeTab;
        if (tab is null)
        {
            HighlightsListPanel.Children.Add(PlaceholderText("Open a book to see its highlights."));
            return;
        }

        string filter = HighlightSearchBox?.Text ?? "";
        var matches = BookSearch.SearchHighlights(tab.State.Highlights, filter)
            .OrderByDescending(h => h.CreatedUtc)
            .ToList();
        if (matches.Count == 0)
        {
            HighlightsListPanel.Children.Add(PlaceholderText(
                string.IsNullOrWhiteSpace(filter)
                    ? "No highlights yet. Select text in the book, then press Ctrl+H or pick a colour in the toolbar. Click a highlight here (or in the book) to add a note."
                    : "No highlights or notes match your search."));
            return;
        }

        foreach (var highlight in matches)
        {
            var captured = highlight;
            var colorBar = new Border
            {
                Width = 6,
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(ParseHexColor(_palette.HighlightSolidCss(captured.Color))),
                VerticalAlignment = VerticalAlignment.Stretch,
            };

            var textPanel = new StackPanel { Spacing = 2, Margin = new Thickness(8, 0, 0, 0) };
            textPanel.Children.Add(new TextBlock
            {
                Text = captured.Quote,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 3,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            textPanel.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(captured.Note)
                    ? captured.ChapterTitleFor(tab)
                    : $"“{captured.Note}”",
                FontStyle = Windows.UI.Text.FontStyle.Italic,
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["ThemeSecondaryBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 2,
            });

            var mainButton = RowButton(textPanel);
            mainButton.Click += async (_, _) => await JumpToHighlightAsync(captured);

            var editButton = new Button
            {
                Content = new TextBlock { Text = "✎" },
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6, 2, 6, 2),
                VerticalAlignment = VerticalAlignment.Top,
            };
            ToolTipService.SetToolTip(editButton, "View / edit this highlight's note");
            editButton.Click += async (_, _) => await ShowHighlightNoteAsync(captured.Id);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(colorBar, 0);
            Grid.SetColumn(mainButton, 1);
            Grid.SetColumn(editButton, 2);
            grid.Children.Add(colorBar);
            grid.Children.Add(mainButton);
            grid.Children.Add(editButton);
            grid.Padding = new Thickness(6, 4, 6, 4);

            HighlightsListPanel.Children.Add(grid);
        }
    }

    // -------------------------------------------------------------------- stats

    private void RefreshStatsPanel()
    {
        var tab = _activeTab;
        if (tab is null)
        {
            StatsText.Text = "Open a book to see reading statistics for it.";
            return;
        }
        var stats = tab.State.Stats;
        long seconds = Math.Max(stats.TotalReadingSeconds, tab.SecondsRead);
        int furthest = Math.Max(stats.MaxPageReached, tab.CurrentPage);
        StatsText.Text =
            $"{tab.Book.Title}\n" +
            (string.IsNullOrEmpty(tab.Book.Author) ? "" : $"by {tab.Book.Author}\n") +
            $"\nTime spent reading: {FormatDuration(seconds)}" +
            $"\nFurthest page reached: {furthest} of ~{Math.Max(tab.TotalPages, furthest)}" +
            $"\nProgress in this chapter: {tab.ScrollFraction * 100:0}%" +
            $"\nHighlights: {tab.State.Highlights.Count}" +
            $"\nBookmarks: {tab.State.Bookmarks.Count}" +
            $"\nReading sessions: {stats.Sessions}" +
            $"\nLast opened: {stats.LastOpenedUtc.ToLocalTime():g}";
    }

    private static string FormatDuration(long totalSeconds)
    {
        if (totalSeconds < 60)
        {
            return $"{totalSeconds} sec";
        }
        long minutes = totalSeconds / 60;
        if (minutes < 60)
        {
            return $"{minutes} min";
        }
        return $"{minutes / 60} h {minutes % 60} min";
    }

    // -------------------------------------------------------------------- search

    private void RenderSearchResults(List<SearchResult> results, string term)
    {
        SearchResultsPanel.Children.Clear();
        SearchStatusText.Text = results.Count == 0
            ? $"No matches for “{term}” in this book."
            : $"{results.Count} match(es) for “{term}”" +
              (results.Count >= BookSearch.MaxResults ? " (first 500 shown)" : "");

        foreach (var result in results)
        {
            var captured = result;
            var panel = new StackPanel { Spacing = 2 };
            panel.Children.Add(new TextBlock
            {
                Text = captured.ChapterTitle,
                FontWeight = new Windows.UI.Text.FontWeight { Weight = 600 },
                FontSize = 12,
                Foreground = new SolidColorBrush(ParseHexColor(_palette.Accent)),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            panel.Children.Add(new TextBlock
            {
                Text = captured.Snippet,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 3,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var button = RowButton(panel);
            button.Click += async (_, _) =>
            {
                var active = _activeTab;
                if (active is not null)
                {
                    await LoadChapterAsync(active, captured.ChapterIndex, 0,
                        findText: captured.MatchedText);
                }
            };
            SearchResultsPanel.Children.Add(button);
        }
    }

    // --------------------------------------------------------------------- home

    private void RefreshHome()
    {
        RecentListPanel.Children.Clear();
        if (_settings.RecentFiles.Count == 0)
        {
            RecentListPanel.Children.Add(new TextBlock
            {
                Text = "No recent books yet — open an .epub to get started.",
                Foreground = (Brush)Application.Current.Resources["ThemeSecondaryBrush"],
                FontSize = 13,
            });
            return;
        }

        foreach (var recent in _settings.RecentFiles.ToList())
        {
            var captured = recent;
            var panel = new StackPanel { Spacing = 1 };
            panel.Children.Add(new TextBlock
            {
                Text = captured.Title,
                FontWeight = new Windows.UI.Text.FontWeight { Weight = 600 },
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 500,
            });
            panel.Children.Add(new TextBlock
            {
                Text = captured.Path,
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["ThemeSecondaryBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 500,
            });
            var button = RowButton(panel);
            button.Background = (Brush)Application.Current.Resources["ThemeSurfaceBrush"];
            button.CornerRadius = new CornerRadius(6);
            button.Margin = new Thickness(0, 0, 0, 2);
            button.Click += async (_, _) =>
            {
                if (!File.Exists(captured.Path))
                {
                    _settings.RecentFiles.Remove(captured);
                    _storage.SaveSettings(_settings);
                    RefreshHome();
                    await ShowMessageAsync("File not found",
                        $"This file no longer exists and was removed from your recent books:\n{captured.Path}");
                    return;
                }
                await OpenBookAsync(captured.Path);
            };
            RecentListPanel.Children.Add(button);
        }
    }

    // ---------------------------------------------------------------- status bar

    private void UpdateStatusBar()
    {
        var tab = _activeTab;
        if (tab is null)
        {
            PageText.Text = "No book open";
            PercentText.Text = "";
            ChapterStatusText.Text = "";
            ReadingProgressBar.Value = 0;
            BookmarkButtonLabel.Text = "☆ Bookmark";
            BookmarkButtonLabel.Foreground = (Brush)Application.Current.Resources["ThemeTextBrush"];
            return;
        }

        PageText.Text = $"Page {tab.CurrentPage} of {Math.Max(1, tab.TotalPages)}";
        PercentText.Text = $"{tab.ScrollFraction * 100:0}%";
        ReadingProgressBar.Value = tab.ScrollFraction * 100;
        var chapter = tab.ChapterIndex >= 0 && tab.ChapterIndex < tab.Book.Chapters.Count
            ? tab.Book.Chapters[tab.ChapterIndex]
            : null;
        ChapterStatusText.Text = chapter is null
            ? ""
            : $"{chapter.Title}  ·  Chapter {tab.ChapterIndex + 1} of {tab.Book.Chapters.Count}";
    }
}

/// <summary>Small helpers for highlight rows in the sidebar.</summary>
internal static class HighlightRowExtensions
{
    public static string ChapterTitleFor(this Highlight highlight, BookTab tab)
    {
        var chapter = tab.Book.Chapters.FirstOrDefault(c => c.Index == highlight.ChapterIndex);
        string where = chapter?.Title ?? "Unknown chapter";
        return $"(no note) — {where}";
    }
}
