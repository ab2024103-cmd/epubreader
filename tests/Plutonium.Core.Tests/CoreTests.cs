using Plutonium.Core;
using Xunit;

namespace Plutonium.Core.Tests;

public sealed class EpubParserTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "plutonium-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void ParsesEpub3MetadataTocChaptersCoverAndResources()
    {
        string path = EpubTestBuilder.CreateEpub3(_dir);
        var book = EpubParser.Parse(path);

        Assert.Equal("The Sample Book", book.Title);
        Assert.Equal("Ada Tester", book.Author);
        Assert.Equal(2, book.Chapters.Count);
        Assert.Equal("Chapter One", book.Chapters[0].Title);
        Assert.Equal("OEBPS/Text/ch1.xhtml", book.Chapters[0].Href);

        Assert.Equal(3, book.Toc.Count);
        Assert.Equal("Chapter One", book.Toc[0].Title);
        Assert.Equal(0, book.Toc[0].Depth);
        Assert.Equal("Section 1.1", book.Toc[1].Title);
        Assert.Equal(1, book.Toc[1].Depth);
        Assert.Equal("sec1", book.Toc[1].Fragment);
        Assert.Equal("Chapter Two", book.Toc[2].Title);

        Assert.NotNull(book.CoverImage);
        Assert.Equal(new byte[] { 9, 9, 9, 9 }, book.CoverImage);
        Assert.True(book.Resources.ContainsKey("OEBPS/Images/pic.png"));
        Assert.True(book.Resources.ContainsKey("OEBPS/Styles/style.css"));
    }

    [Fact]
    public void ParsesEpub2WithNcxTocAndCoverMeta()
    {
        string path = EpubTestBuilder.CreateEpub2(_dir);
        var book = EpubParser.Parse(path);

        Assert.Equal("Old Book", book.Title);
        Assert.Equal("Bob Tester", book.Author);
        Assert.Single(book.Chapters);
        Assert.Single(book.Toc);
        Assert.Equal("Opening", book.Toc[0].Title);
        Assert.Equal("start", book.Toc[0].Fragment);
        Assert.NotNull(book.CoverImage);
    }

    [Fact]
    public void DrmBookThrowsFriendlyDrmException()
    {
        string path = EpubTestBuilder.CreateDrmBook(_dir);
        var ex = Assert.Throws<EpubDrmException>(() => EpubParser.Parse(path));
        Assert.Contains("DRM", ex.Message);
    }

    [Fact]
    public void CorruptFileThrowsFriendlyEpubException()
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, "junk.epub");
        File.WriteAllText(path, "this is not a zip at all");
        var ex = Assert.Throws<EpubException>(() => EpubParser.Parse(path));
        Assert.Contains("could not be read", ex.Message);
    }

    [Fact]
    public void MissingFileThrowsEpubException()
    {
        Assert.Throws<EpubException>(() => EpubParser.Parse(Path.Combine(_dir, "nope.epub")));
    }

    [Fact]
    public void ResolveHrefFoldsDotDotAndFragments()
    {
        Assert.Equal("OEBPS/Images/pic.png", EpubParser.ResolveHref("OEBPS/Text", "../Images/pic.png#frag"));
        Assert.Equal("a/b/c.xhtml", EpubParser.ResolveHref("a", "./b/c.xhtml"));
        Assert.Equal("top.xhtml", EpubParser.ResolveHref("a/b", "../../top.xhtml"));
    }
}

public sealed class SearchAndRendererTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "plutonium-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void PlainTextSearchFindsMatchesAcrossChapters()
    {
        var book = EpubParser.Parse(EpubTestBuilder.CreateEpub3(_dir));
        var results = BookSearch.Search(book, "FOX");

        Assert.Equal(2, results.Count);
        Assert.Equal(0, results[0].ChapterIndex);
        Assert.Equal(1, results[1].ChapterIndex);
        Assert.Contains("quick brown fox", results[0].Snippet, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SearchWithNoQueryReturnsEmpty()
    {
        var book = EpubParser.Parse(EpubTestBuilder.CreateEpub3(_dir));
        Assert.Empty(BookSearch.Search(book, "   "));
    }

    [Fact]
    public void RendererVirtualHostRewritesImagesLinksAndAppliesTheme()
    {
        var book = EpubParser.Parse(EpubTestBuilder.CreateEpub3(_dir));
        var palette = ThemeCatalog.Get(ReaderTheme.Sepia);
        var highlight = new Highlight
        {
            ChapterHref = book.Chapters[0].Href,
            Quote = "quick brown fox",
            Prefix = "The ",
            Suffix = " jumps",
            Color = HighlightColorKind.Green,
        };

        string html = HtmlRenderer.RenderChapterHtml(
            book, book.Chapters[0], palette,
            new ReaderDisplaySettings { FontScale = 1.25, LineSpacing = 1.8, Margin = 64, Columns = 2 },
            new[] { highlight },
            ResourceMode.VirtualHost);

        Assert.Contains("https://plutonium.epub/OEBPS/Images/pic.png", html);
        Assert.Contains("F4ECD8", html);                    // sepia background
        Assert.Contains("font-size: 125%", html);
        Assert.Contains("line-height: 1.80", html);
        Assert.Contains("column-count:2", html);
        Assert.Contains("data-plutonium-link", html);      // chapter link intercepted
        Assert.Contains("quick brown fox", html);          // highlight config embedded
        Assert.Contains("#5A8A3C", html, StringComparison.OrdinalIgnoreCase); // sepia green
        Assert.DoesNotContain("<script src", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RendererDataUriModeEmbedsImages()
    {
        var book = EpubParser.Parse(EpubTestBuilder.CreateEpub3(_dir));
        string html = HtmlRenderer.RenderChapterHtml(
            book, book.Chapters[0], ThemeCatalog.Get(ReaderTheme.Dark),
            new ReaderDisplaySettings(),
            Array.Empty<Highlight>(),
            ResourceMode.DataUri);

        Assert.Contains("data:image/png;base64,", html);
    }

    [Fact]
    public void HighlightSearchFiltersByQuoteAndNote()
    {
        var highlights = new[]
        {
            new Highlight { Quote = "alpha text", Note = "remember this" },
            new Highlight { Quote = "beta text", Note = "" },
        };
        Assert.Single(BookSearch.SearchHighlights(highlights, "REMEMBER"));
        Assert.Single(BookSearch.SearchHighlights(highlights, "beta"));
        Assert.Equal(2, BookSearch.SearchHighlights(highlights, "").Count);
    }
}

public sealed class StorageAndThemeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "plutonium-store-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void ThemeCycleGoesDarkLightSepiaDark()
    {
        Assert.Equal(ReaderTheme.Light, ThemeCatalog.Next(ReaderTheme.Dark));
        Assert.Equal(ReaderTheme.Sepia, ThemeCatalog.Next(ReaderTheme.Light));
        Assert.Equal(ReaderTheme.Dark, ThemeCatalog.Next(ReaderTheme.Sepia));
        Assert.Equal("121212", ThemeCatalog.Get(ReaderTheme.Dark).Background);
        Assert.Equal("F4ECD8", ThemeCatalog.Get(ReaderTheme.Sepia).Background);
        Assert.Equal("#FBBF24", ThemeCatalog.Get(ReaderTheme.Dark).HighlightCss(HighlightColorKind.Yellow));
    }

    [Fact]
    public void SettingsAndBookStateRoundTrip()
    {
        var storage = new StorageService(_dir);
        var settings = new AppSettings { Theme = ReaderTheme.Sepia, FontScale = 1.4 };
        settings.TouchRecent(@"C:\books\a.epub", "A");
        settings.TouchRecent(@"C:\books\b.epub", "B");
        storage.SaveSettings(settings);

        var loaded = storage.LoadSettings();
        Assert.Equal(ReaderTheme.Sepia, loaded.Theme);
        Assert.Equal(1.4, loaded.FontScale);
        Assert.Equal(2, loaded.RecentFiles.Count);
        Assert.Equal("B", loaded.RecentFiles[0].Title);

        var book = EpubParser.Parse(EpubTestBuilder.CreateEpub3(_dir));
        string bookId = StorageService.GetBookId(book);
        var state = storage.LoadBookState(bookId, book.FilePath, book.Title, book.Author);
        state.ChapterIndex = 1;
        state.ScrollFraction = 0.42;
        state.Highlights.Add(new Highlight { Quote = "fox", Note = "note" });
        state.Bookmarks.Add(new Bookmark { ChapterIndex = 1, Page = 12 });
        state.Stats.TotalReadingSeconds = 3600;
        storage.SaveBookState(state);

        var reloaded = storage.LoadBookState(bookId, book.FilePath, book.Title, book.Author);
        Assert.Equal(1, reloaded.ChapterIndex);
        Assert.Equal(0.42, reloaded.ScrollFraction);
        Assert.Single(reloaded.Highlights);
        Assert.Equal("note", reloaded.Highlights[0].Note);
        Assert.Single(reloaded.Bookmarks);
        Assert.Equal(3600, reloaded.Stats.TotalReadingSeconds);

        storage.ClearAllReadingData();
        var fresh = storage.LoadBookState(bookId, book.FilePath, book.Title, book.Author);
        Assert.Empty(fresh.Highlights);
        Assert.Equal(0, fresh.ChapterIndex);
    }

    [Fact]
    public void RecentFilesAreCappedAtTen()
    {
        var settings = new AppSettings();
        for (int i = 0; i < 15; i++)
        {
            settings.TouchRecent($@"C:\books\book{i}.epub", $"Book {i}");
        }
        Assert.Equal(10, settings.RecentFiles.Count);
        Assert.Equal("Book 14", settings.RecentFiles[0].Title);
    }
}
