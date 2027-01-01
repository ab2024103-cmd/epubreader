namespace Plutonium.Core;

/// <summary>The three reading themes supported by Plutonium.</summary>
public enum ReaderTheme
{
    Dark,
    Light,
    Sepia,
}

/// <summary>The four highlight colours.</summary>
public enum HighlightColorKind
{
    Yellow,
    Green,
    Blue,
    Pink,
}

/// <summary>
/// Colour palette for one theme. Hex strings are stored without a leading '#'
/// (e.g. "121212") so they can be used from C#, XAML and CSS alike.
/// Values come straight from the Plutonium design spec.
/// </summary>
public sealed class AppPalette
{
    public required ReaderTheme Theme { get; init; }
    public required string Background { get; init; }
    public required string Surface { get; init; }
    public required string TextPrimary { get; init; }
    public required string TextSecondary { get; init; }
    public required string Accent { get; init; }
    public required string SidebarBackground { get; init; }
    public required string HighlightYellow { get; init; }
    public required string HighlightGreen { get; init; }
    public required string HighlightBlue { get; init; }
    public required string HighlightPink { get; init; }
    public required string BookmarkStar { get; init; }

    /// <summary>CSS colour-scheme ("dark" or "light") for scrollbars/form controls in the reader.</summary>
    public string CssColorScheme => Theme == ReaderTheme.Dark ? "dark" : "light";

    public string HighlightCss(HighlightColorKind color) => color switch
    {
        HighlightColorKind.Green => "#" + HighlightGreen,
        HighlightColorKind.Blue => "#" + HighlightBlue,
        HighlightColorKind.Pink => "#" + HighlightPink,
        _ => "#" + HighlightYellow,
    };

    /// <summary>Solid highlight colour (for small colour swatches in the UI).</summary>
    public string HighlightSolidCss(HighlightColorKind color) => HighlightCss(color);
}

/// <summary>Built-in palettes for Dark / Light / Sepia (see spec).</summary>
public static class ThemeCatalog
{
    private static readonly AppPalette Dark = new()
    {
        Theme = ReaderTheme.Dark,
        Background = "121212",
        Surface = "1E1E2E",
        TextPrimary = "E8E8E8",
        TextSecondary = "909090",
        Accent = "60A5FA",
        SidebarBackground = "1A1A24",
        HighlightYellow = "FBBF24",
        HighlightGreen = "4ADE80",
        HighlightBlue = "60A5FA",
        HighlightPink = "F472B6",
        BookmarkStar = "FBBF24",
    };

    private static readonly AppPalette Light = new()
    {
        Theme = ReaderTheme.Light,
        Background = "FAFAFA",
        Surface = "FFFFFF",
        TextPrimary = "1A1A1A",
        TextSecondary = "666666",
        Accent = "2563EB",
        SidebarBackground = "F0F0F0",
        HighlightYellow = "F59E0B",
        HighlightGreen = "16A34A",
        HighlightBlue = "2563EB",
        HighlightPink = "EC4899",
        BookmarkStar = "F59E0B",
    };

    private static readonly AppPalette Sepia = new()
    {
        Theme = ReaderTheme.Sepia,
        Background = "F4ECD8",
        Surface = "EFE8D5",
        TextPrimary = "3A2E1A",
        TextSecondary = "7A6A50",
        Accent = "8B6F47",
        SidebarBackground = "EDE6D4",
        HighlightYellow = "D4A030",
        HighlightGreen = "5A8A3C",
        HighlightBlue = "4A6FA5",
        HighlightPink = "C47A8A",
        BookmarkStar = "D4A030",
    };

    public static AppPalette Get(ReaderTheme theme) => theme switch
    {
        ReaderTheme.Light => Light,
        ReaderTheme.Sepia => Sepia,
        _ => Dark,
    };

    public static ReaderTheme Next(ReaderTheme theme) => theme switch
    {
        ReaderTheme.Dark => ReaderTheme.Light,
        ReaderTheme.Light => ReaderTheme.Sepia,
        _ => ReaderTheme.Dark,
    };

    public static string DisplayName(ReaderTheme theme) => theme switch
    {
        ReaderTheme.Light => "Light",
        ReaderTheme.Sepia => "Sepia",
        _ => "Dark",
    };
}

/// <summary>One recently-opened file (most recent first, max 10 kept).</summary>
public sealed class RecentFileEntry
{
    public string Path { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime LastOpenedUtc { get; set; }
}

/// <summary>User preferences, persisted to %APPDATA%\Plutonium\settings.json.</summary>
public sealed class AppSettings
{
    public ReaderTheme Theme { get; set; } = ReaderTheme.Dark;

    /// <summary>Text zoom: 1.0 = 100%. UI slider range 80%–200%.</summary>
    public double FontScale { get; set; } = 1.0;

    /// <summary>Line-height multiplier (tight 1.2 / normal 1.5 / relaxed 1.8).</summary>
    public double LineSpacing { get; set; } = 1.5;

    /// <summary>Inner padding of the reading area, in CSS pixels.</summary>
    public int Margin { get; set; } = 48;

    /// <summary>1 = single page/column, 2 = double-page two-column layout.</summary>
    public int Columns { get; set; } = 1;

    public bool ShowCoverOnOpen { get; set; } = true;
    public bool SidebarOpen { get; set; } = true;

    /// <summary>Last highlight colour chosen by the user (for Ctrl+H).</summary>
    public HighlightColorKind LastHighlightColor { get; set; } = HighlightColorKind.Yellow;

    public List<RecentFileEntry> RecentFiles { get; set; } = new();

    public void TouchRecent(string path, string title)
    {
        RecentFiles.RemoveAll(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, new RecentFileEntry
        {
            Path = path,
            Title = string.IsNullOrWhiteSpace(title) ? System.IO.Path.GetFileName(path) : title,
            LastOpenedUtc = DateTime.UtcNow,
        });
        if (RecentFiles.Count > 10)
        {
            RecentFiles.RemoveRange(10, RecentFiles.Count - 10);
        }
    }
}

/// <summary>A user highlight. The text quote plus surrounding context is stored
/// so the highlight can be re-located inside the chapter HTML on reload.</summary>
public sealed class Highlight
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ChapterHref { get; set; } = "";
    public int ChapterIndex { get; set; }
    public string Quote { get; set; } = "";
    public string Prefix { get; set; } = "";
    public string Suffix { get; set; } = "";
    public HighlightColorKind Color { get; set; } = HighlightColorKind.Yellow;
    public string Note { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>A bookmarked page (chapter + scroll fraction).</summary>
public sealed class Bookmark
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ChapterHref { get; set; } = "";
    public int ChapterIndex { get; set; }
    public string ChapterTitle { get; set; } = "";
    public double ScrollFraction { get; set; }
    public int Page { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Per-book reading statistics.</summary>
public sealed class ReadingStats
{
    public long TotalReadingSeconds { get; set; }
    public int MaxPageReached { get; set; }
    public int Sessions { get; set; }
    public DateTime LastOpenedUtc { get; set; }
}

/// <summary>All persisted per-book state (one JSON file per book).</summary>
public sealed class BookState
{
    public string BookId { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";

    /// <summary>Reading position.</summary>
    public int ChapterIndex { get; set; }
    public string ChapterHref { get; set; } = "";
    public double ScrollFraction { get; set; }
    public int Page { get; set; } = 1;

    public List<Highlight> Highlights { get; set; } = new();
    public List<Bookmark> Bookmarks { get; set; } = new();
    public ReadingStats Stats { get; set; } = new();
}

/// <summary>One row of the table of contents.</summary>
public sealed class TocEntry
{
    public string Title { get; set; } = "";
    /// <summary>Normalised zip path of the target chapter file (no fragment).</summary>
    public string ChapterHref { get; set; } = "";
    /// <summary>Optional in-chapter fragment (#id) to scroll to.</summary>
    public string? Fragment { get; set; }
    public int Depth { get; set; }
}

/// <summary>One spine item (a chapter) of an EPUB.</summary>
public sealed class ChapterData
{
    public int Index { get; set; }
    /// <summary>Normalised zip path of this chapter's XHTML file.</summary>
    public string Href { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Raw chapter XHTML/HTML.</summary>
    public string Html { get; set; } = "";
    public bool Linear { get; set; } = true;
}

/// <summary>A fully parsed EPUB, ready to render.</summary>
public sealed class EpubBookData
{
    public string FilePath { get; set; } = "";
    public string Title { get; set; } = "Untitled";
    public string Author { get; set; } = "";
    public string Identifier { get; set; } = "";
    public byte[]? CoverImage { get; set; }
    public string CoverMediaType { get; set; } = "";
    public List<ChapterData> Chapters { get; set; } = new();
    public List<TocEntry> Toc { get; set; } = new();

    /// <summary>
    /// Embedded resources keyed by normalised zip path (images, CSS, fonts),
    /// so the renderer can either embed them as data URIs or write them to
    /// disk and serve them through a WebView2 virtual host.
    /// </summary>
    public Dictionary<string, byte[]> Resources { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public ChapterData? ChapterByHref(string href) =>
        Chapters.FirstOrDefault(c => string.Equals(c.Href, href, StringComparison.OrdinalIgnoreCase));
}

/// <summary>One full-text search hit.</summary>
public sealed class SearchResult
{
    public int ChapterIndex { get; set; }
    public string ChapterHref { get; set; } = "";
    public string ChapterTitle { get; set; } = "";
    public string Snippet { get; set; } = "";
    /// <summary>Character offset of the match inside the chapter's plain text
    /// (kept for ordering/debugging; navigation uses <see cref="MatchedText"/>).</summary>
    public int CharIndex { get; set; }
    public string MatchedText { get; set; } = "";
}

/// <summary>Thrown when an EPUB cannot be opened (corrupt, not an EPUB, ...).
/// The message is user-friendly and safe to show in a dialog.</summary>
public class EpubException : Exception
{
    public EpubException(string message) : base(message) { }
    public EpubException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>Thrown when an EPUB is DRM-protected. Plutonium is DRM-free only.</summary>
public sealed class EpubDrmException : EpubException
{
    public EpubDrmException()
        : base("This book appears to be protected by DRM (digital rights management). " +
               "Plutonium only supports DRM-free EPUB files — please try a copy without DRM.") { }
}
