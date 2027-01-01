using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Plutonium.Core;

/// <summary>Small text helpers shared by the parser, renderer and search.</summary>
public static class TextUtil
{
    private static readonly Regex ScriptStyleRegex = new(
        @"<(script|style)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex TagRegex = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    /// <summary>Decode the handful of HTML entities that commonly appear in EPUB titles/text.</summary>
    public static string DecodeEntities(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('&'))
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            if (text[i] == '&')
            {
                int semi = text.IndexOf(';', i, i + 12);
                if (semi > i)
                {
                    string entity = text.Substring(i, semi - i + 1);
                    string? replacement = entity switch
                    {
                        "&amp;" => "&",
                        "&lt;" => "<",
                        "&gt;" => ">",
                        "&quot;" => "\"",
                        "&apos;" => "'",
                        "&nbsp;" => " ",
                        _ => null,
                    };
                    if (replacement is null && entity.StartsWith("&#", StringComparison.Ordinal))
                    {
                        string num = entity[2..^1];
                        int code;
                        bool ok = num.StartsWith('x') || num.StartsWith('X')
                            ? int.TryParse(num[1..], System.Globalization.NumberStyles.HexNumber, null, out code)
                            : int.TryParse(num, out code);
                        if (ok && code > 0 && code < 0x110000)
                        {
                            replacement = char.ConvertFromUtf32(code);
                        }
                    }
                    if (replacement is not null)
                    {
                        sb.Append(replacement);
                        i = semi + 1;
                        continue;
                    }
                }
            }
            sb.Append(text[i]);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>Strip HTML tags/scripts/styles and collapse whitespace.</summary>
    public static string HtmlToText(string? html)
    {
        if (string.IsNullOrEmpty(html))
        {
            return "";
        }
        string noScripts = ScriptStyleRegex.Replace(html, " ");
        string noTags = TagRegex.Replace(noScripts, " ");
        string decoded = DecodeEntities(noTags);
        return WhitespaceRegex.Replace(decoded, " ").Trim();
    }

    /// <summary>Extract a readable heading/title from a chapter's HTML.</summary>
    public static string ExtractChapterTitle(string html, string fallback)
    {
        foreach (string pattern in new[]
        {
            @"<title[^>]*>(.*?)</title\s*>",
            @"<h1[^>]*>(.*?)</h1\s*>",
            @"<h2[^>]*>(.*?)</h2\s*>",
        })
        {
            var m = Regex.Match(html, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (m.Success)
            {
                string title = HtmlToText(m.Groups[1].Value);
                if (!string.IsNullOrWhiteSpace(title))
                {
                    return title;
                }
            }
        }
        string text = HtmlToText(html);
        return text.Length > 0 ? fallback : fallback;
    }
}

/// <summary>
/// Minimal, dependency-free EPUB2/EPUB3 parser.
///
/// An EPUB is a zip archive: META-INF/container.xml points at the package
/// document (.opf), which lists metadata, the manifest (all files) and the
/// spine (reading order). The table of contents comes from the EPUB3 nav
/// document when present, otherwise from the EPUB2 NCX, otherwise we fall
/// back to spine titles. DRM is detected via META-INF/encryption.xml.
/// </summary>
public static class EpubParser
{
    private sealed record ManifestItem(string Id, string Href, string MediaType, string Properties);

    public static EpubBookData Parse(string filePath)
    {
        if (!File.Exists(filePath))
        {
            throw new EpubException($"The file could not be found:\n{filePath}");
        }

        try
        {
            using var stream = File.OpenRead(filePath);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            return Parse(archive, filePath);
        }
        catch (EpubException)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw new EpubException(
                "This file could not be read as an EPUB. It may be corrupt, or it may not be an EPUB file at all.", ex);
        }
    }

    private static EpubBookData Parse(ZipArchive archive, string filePath)
    {
        // --- DRM check ------------------------------------------------------
        if (FindEntry(archive, "META-INF/encryption.xml") is not null)
        {
            throw new EpubDrmException();
        }

        // --- container.xml -> OPF ------------------------------------------
        var containerEntry = FindEntry(archive, "META-INF/container.xml")
            ?? throw new EpubException("This file is not a valid EPUB: the META-INF/container.xml file is missing.");
        string opfPath;
        try
        {
            var container = LoadXml(ReadEntryText(containerEntry));
            var rootfile = container.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile");
            opfPath = (rootfile?.Attribute("full-path")?.Value ?? "")
                .Replace('\\', '/').TrimStart('/');
        }
        catch (EpubException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new EpubException("This EPUB's container.xml could not be read. The file may be corrupt.", ex);
        }
        if (string.IsNullOrEmpty(opfPath))
        {
            throw new EpubException("This EPUB does not point to a package document (OPF). The file may be corrupt.");
        }

        var opfEntry = FindEntry(archive, opfPath)
            ?? throw new EpubException("The EPUB package document listed in container.xml is missing from the archive.");
        XDocument opf;
        try
        {
            opf = LoadXml(ReadEntryText(opfEntry));
        }
        catch (Exception ex)
        {
            throw new EpubException("The EPUB package document could not be read. The file may be corrupt.", ex);
        }

        string opfDir = DirectoryOf(opfPath);
        var book = new EpubBookData { FilePath = filePath };

        // --- metadata --------------------------------------------------------
        var metadata = opf.Descendants().FirstOrDefault(e => e.Name.LocalName == "metadata");
        if (metadata is not null)
        {
            book.Title = ChildText(metadata, "title") is { Length: > 0 } t ? t : book.Title;
            book.Author = ChildText(metadata, "creator") ?? "";
            book.Identifier = ChildText(metadata, "identifier") ?? "";
        }

        // --- manifest --------------------------------------------------------
        var manifest = new Dictionary<string, ManifestItem>(StringComparer.Ordinal);
        var manifestElement = opf.Descendants().FirstOrDefault(e => e.Name.LocalName == "manifest");
        if (manifestElement is not null)
        {
            foreach (var item in manifestElement.Elements().Where(e => e.Name.LocalName == "item"))
            {
                string id = item.Attribute("id")?.Value ?? "";
                string href = item.Attribute("href")?.Value ?? "";
                string mediaType = item.Attribute("media-type")?.Value ?? "";
                string properties = AttributeByLocalName(item, "properties") ?? "";
                if (id.Length > 0 && href.Length > 0)
                {
                    manifest[id] = new ManifestItem(id, href, mediaType, properties);
                }
            }
        }
        if (manifest.Count == 0)
        {
            throw new EpubException("This EPUB has an empty manifest. The file may be corrupt.");
        }

        // --- spine (reading order) -------------------------------------------
        var spineIds = new List<(string Id, bool Linear)>();
        string? spineTocId = null;
        var spineElement = opf.Descendants().FirstOrDefault(e => e.Name.LocalName == "spine");
        if (spineElement is not null)
        {
            spineTocId = spineElement.Attribute("toc")?.Value;
            foreach (var itemRef in spineElement.Elements().Where(e => e.Name.LocalName == "itemref"))
            {
                string idref = itemRef.Attribute("idref")?.Value ?? "";
                if (idref.Length == 0)
                {
                    continue;
                }
                string linear = itemRef.Attribute("linear")?.Value ?? "yes";
                spineIds.Add((idref, !string.Equals(linear, "no", StringComparison.OrdinalIgnoreCase)));
            }
        }

        // --- resources (images / css / fonts) --------------------------------
        foreach (var item in manifest.Values)
        {
            if (!IsResourceMediaType(item.MediaType))
            {
                continue;
            }
            string resolved = ResolveHref(opfDir, item.Href);
            var entry = FindEntry(archive, resolved);
            if (entry is not null)
            {
                book.Resources[resolved] = ReadEntryBytes(entry);
            }
        }

        // --- cover -------------------------------------------------------------
        string? coverId = null;
        if (metadata is not null)
        {
            var coverMeta = metadata.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "meta"
                    && string.Equals(e.Attribute("name")?.Value, "cover", StringComparison.OrdinalIgnoreCase));
            coverId = coverMeta?.Attribute("content")?.Value;
        }
        ManifestItem? coverItem = null;
        if (!string.IsNullOrEmpty(coverId) && manifest.TryGetValue(coverId, out var byId))
        {
            coverItem = byId;
        }
        else
        {
            coverItem = manifest.Values.FirstOrDefault(i =>
                i.Properties.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Any(p => string.Equals(p, "cover-image", StringComparison.OrdinalIgnoreCase)));
        }
        if (coverItem is not null)
        {
            string coverPath = ResolveHref(opfDir, coverItem.Href);
            var coverEntry = FindEntry(archive, coverPath);
            if (coverEntry is not null)
            {
                book.CoverImage = ReadEntryBytes(coverEntry);
                book.CoverMediaType = coverItem.MediaType;
                if (!book.Resources.ContainsKey(coverPath))
                {
                    book.Resources[coverPath] = book.CoverImage;
                }
            }
        }

        // --- chapters from spine ---------------------------------------------
        int index = 0;
        foreach (var (id, linear) in spineIds)
        {
            if (!manifest.TryGetValue(id, out var item))
            {
                continue;
            }
            string href = ResolveHref(opfDir, item.Href);
            var entry = FindEntry(archive, href);
            if (entry is null)
            {
                continue;
            }
            string html;
            try
            {
                html = ReadEntryText(entry);
            }
            catch
            {
                continue;
            }
            book.Chapters.Add(new ChapterData
            {
                Index = index,
                Href = href,
                Title = TextUtil.ExtractChapterTitle(html, $"Chapter {index + 1}"),
                Html = html,
                Linear = linear,
            });
            index++;
        }

        if (book.Chapters.Count == 0)
        {
            // Fall back to every XHTML file in the manifest, in manifest order.
            foreach (var item in manifest.Values.Where(i => IsHtmlMediaType(i.MediaType)))
            {
                string href = ResolveHref(opfDir, item.Href);
                var entry = FindEntry(archive, href);
                if (entry is null)
                {
                    continue;
                }
                string html = ReadEntryText(entry);
                book.Chapters.Add(new ChapterData
                {
                    Index = book.Chapters.Count,
                    Href = href,
                    Title = TextUtil.ExtractChapterTitle(html, $"Chapter {book.Chapters.Count + 1}"),
                    Html = html,
                    Linear = true,
                });
            }
        }

        if (book.Chapters.Count == 0)
        {
            throw new EpubException("This EPUB contains no readable chapters.");
        }

        // --- table of contents -----------------------------------------------
        book.Toc = ParseToc(archive, manifest, spineTocId, opfDir, book);
        return book;
    }

    private static List<TocEntry> ParseToc(
        ZipArchive archive,
        Dictionary<string, ManifestItem> manifest,
        string? spineTocId,
        string opfDir,
        EpubBookData book)
    {
        // EPUB3: nav document (properties="nav").
        var navItem = manifest.Values.FirstOrDefault(i =>
            i.Properties.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Any(p => string.Equals(p, "nav", StringComparison.OrdinalIgnoreCase)));
        if (navItem is not null)
        {
            string navPath = ResolveHref(opfDir, navItem.Href);
            var entry = FindEntry(archive, navPath);
            if (entry is not null)
            {
                try
                {
                    var toc = ParseNavDocument(ReadEntryText(entry), DirectoryOf(navPath));
                    if (toc.Count > 0)
                    {
                        return toc;
                    }
                }
                catch
                {
                    // fall through to NCX / spine
                }
            }
        }

        // EPUB2: NCX referenced by spine@toc or by media type.
        ManifestItem? ncxItem = null;
        if (!string.IsNullOrEmpty(spineTocId) && manifest.TryGetValue(spineTocId, out var byId))
        {
            ncxItem = byId;
        }
        ncxItem ??= manifest.Values.FirstOrDefault(i =>
            string.Equals(i.MediaType, "application/x-dtbncx+xml", StringComparison.OrdinalIgnoreCase));
        if (ncxItem is not null)
        {
            string ncxPath = ResolveHref(opfDir, ncxItem.Href);
            var entry = FindEntry(archive, ncxPath);
            if (entry is not null)
            {
                try
                {
                    var toc = ParseNcx(ReadEntryText(entry), DirectoryOf(ncxPath));
                    if (toc.Count > 0)
                    {
                        return toc;
                    }
                }
                catch
                {
                    // fall through to spine
                }
            }
        }

        // Fallback: one entry per chapter.
        return book.Chapters.Select(c => new TocEntry
        {
            Title = c.Title,
            ChapterHref = c.Href,
            Depth = 0,
        }).ToList();
    }

    private static List<TocEntry> ParseNavDocument(string navHtml, string navDir)
    {
        var result = new List<TocEntry>();
        XDocument doc;
        try
        {
            // Nav documents are XHTML, normally well-formed XML. If not, we
            // still try a regex-free best effort by wrapping in a root.
            doc = LoadXml(navHtml);
        }
        catch
        {
            return result;
        }

        XElement? tocNav = doc.Descendants().FirstOrDefault(e =>
                e.Name.LocalName == "nav" &&
                (AttributeByLocalName(e, "type") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Any(t => string.Equals(t, "toc", StringComparison.OrdinalIgnoreCase)))
            ?? doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "nav");
        if (tocNav is null)
        {
            return result;
        }

        // The toc nav normally contains a single top-level <ol>.
        var topOl = tocNav.Elements().FirstOrDefault(e => e.Name.LocalName == "ol");
        if (topOl is not null)
        {
            WalkNavList(topOl, navDir, 0, result, isRoot: false);
            if (result.Count == 0)
            {
                WalkNavList(tocNav, navDir, 0, result, isRoot: true);
            }
        }
        else
        {
            WalkNavList(tocNav, navDir, 0, result, isRoot: true);
        }
        return result;
    }

    private static void WalkNavList(XElement element, string baseDir, int depth, List<TocEntry> result, bool isRoot)
    {
        // A nav list item: <li><a href="...">Title</a><ol>...</ol></li>
        foreach (var li in element.Elements().Where(e => e.Name.LocalName == "li"))
        {
            var anchor = li.Elements().FirstOrDefault(e => e.Name.LocalName == "a");
            if (anchor is not null)
            {
                string href = anchor.Attribute("href")?.Value ?? "";
                string title = TextUtil.HtmlToText(anchor.Value);
                if (href.Length > 0 && title.Length > 0)
                {
                    var (file, fragment) = ResolveWithFragment(baseDir, href);
                    result.Add(new TocEntry { Title = title, ChapterHref = file, Fragment = fragment, Depth = depth });
                }
                else if (title.Length > 0)
                {
                    result.Add(new TocEntry { Title = title, ChapterHref = "", Depth = depth });
                }
            }
            foreach (var ol in li.Elements().Where(e => e.Name.LocalName == "ol"))
            {
                WalkNavList(ol, baseDir, depth + 1, result, isRoot: false);
            }
        }
        if (isRoot && result.Count == 0)
        {
            // Flat fallback: every link inside the nav, in document order.
            foreach (var a in element.Descendants().Where(e => e.Name.LocalName == "a"))
            {
                string href = a.Attribute("href")?.Value ?? "";
                string title = TextUtil.HtmlToText(a.Value);
                if (href.Length > 0 && title.Length > 0)
                {
                    var (file, fragment) = ResolveWithFragment(baseDir, href);
                    result.Add(new TocEntry { Title = title, ChapterHref = file, Fragment = fragment, Depth = depth });
                }
            }
        }
    }

    private static List<TocEntry> ParseNcx(string ncxXml, string ncxDir)
    {
        var result = new List<TocEntry>();
        var doc = LoadXml(ncxXml);
        var navMap = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "navMap");
        if (navMap is null)
        {
            return result;
        }
        WalkNavPoints(navMap, ncxDir, 0, result);
        return result;
    }

    private static void WalkNavPoints(XElement parent, string baseDir, int depth, List<TocEntry> result)
    {
        foreach (var point in parent.Elements().Where(e => e.Name.LocalName == "navPoint"))
        {
            string title = "";
            var label = point.Elements().FirstOrDefault(e => e.Name.LocalName == "navLabel");
            if (label is not null)
            {
                var text = label.Elements().FirstOrDefault(e => e.Name.LocalName == "text");
                title = TextUtil.HtmlToText(text?.Value ?? label.Value);
            }
            string src = point.Elements().FirstOrDefault(e => e.Name.LocalName == "content")
                ?.Attribute("src")?.Value ?? "";
            if (title.Length > 0 || src.Length > 0)
            {
                var (file, fragment) = src.Length > 0
                    ? ResolveWithFragment(baseDir, src)
                    : ("", (string?)null);
                result.Add(new TocEntry
                {
                    Title = title.Length > 0 ? title : file,
                    ChapterHref = file,
                    Fragment = fragment,
                    Depth = depth,
                });
            }
            WalkNavPoints(point, baseDir, depth + 1, result);
        }
    }

    // --- helpers -------------------------------------------------------------

    /// <summary>Resolve <paramref name="href"/> relative to a zip directory,
    /// returning a normalised zip path ( '/' separators, "." / ".." folded,
    /// fragment stripped).</summary>
    public static string ResolveHref(string baseDirectory, string href)
    {
        string clean = (href ?? "").Trim();
        int hash = clean.IndexOf('#');
        if (hash >= 0)
        {
            clean = clean[..hash];
        }
        int query = clean.IndexOf('?');
        if (query >= 0)
        {
            clean = clean[..query];
        }
        try
        {
            clean = Uri.UnescapeDataString(clean);
        }
        catch
        {
            // keep raw
        }
        clean = clean.Replace('\\', '/');
        if (clean.StartsWith('/'))
        {
            return NormalizePath(clean.TrimStart('/'));
        }
        string combined = string.IsNullOrEmpty(baseDirectory) ? clean : baseDirectory.TrimEnd('/') + "/" + clean;
        return NormalizePath(combined);
    }

    /// <summary>Split off the #fragment first, then resolve the file part —
    /// ResolveHref strips fragments, so the order matters.</summary>
    public static (string File, string? Fragment) ResolveWithFragment(string baseDirectory, string href)
    {
        var (file, fragment) = SplitFragment(href ?? "");
        return (ResolveHref(baseDirectory, file), fragment);
    }

    public static (string File, string? Fragment) SplitFragment(string href)
    {
        int hash = href.IndexOf('#');
        if (hash < 0)
        {
            return (href, null);
        }
        string fragment = href[(hash + 1)..];
        try
        {
            fragment = Uri.UnescapeDataString(fragment);
        }
        catch
        {
            // keep raw
        }
        return (href[..hash], fragment.Length > 0 ? fragment : null);
    }

    public static string DirectoryOf(string zipPath)
    {
        int slash = zipPath.LastIndexOf('/');
        return slash >= 0 ? zipPath[..slash] : "";
    }

    private static string NormalizePath(string path)
    {
        var stack = new List<string>();
        foreach (string part in path.Split('/'))
        {
            if (part.Length == 0 || part == ".")
            {
                continue;
            }
            if (part == "..")
            {
                if (stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                }
                continue;
            }
            stack.Add(part);
        }
        return string.Join("/", stack);
    }

    private static bool IsHtmlMediaType(string mediaType) =>
        mediaType.Contains("html", StringComparison.OrdinalIgnoreCase)
        || mediaType.Contains("xhtml", StringComparison.OrdinalIgnoreCase);

    private static bool IsResourceMediaType(string mediaType)
    {
        string mt = mediaType.ToLowerInvariant();
        return mt.StartsWith("image/", StringComparison.Ordinal)
            || mt == "text/css"
            || mt.Contains("font", StringComparison.Ordinal);
    }

    private static string? ChildText(XElement parent, string localName)
    {
        var child = parent.Elements().FirstOrDefault(e => e.Name.LocalName == localName);
        string? text = child?.Value?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static string? AttributeByLocalName(XElement element, string localName) =>
        element.Attributes().FirstOrDefault(a => a.Name.LocalName == localName)?.Value;

    private static ZipArchiveEntry? FindEntry(ZipArchive archive, string path)
    {
        var entry = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/'), path, StringComparison.Ordinal));
        return entry ?? archive.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/'), path, StringComparison.OrdinalIgnoreCase));
    }

    private static string ReadEntryText(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static byte[] ReadEntryBytes(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static XDocument LoadXml(string xml)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
        };
        using var sr = new StringReader(xml);
        using var reader = XmlReader.Create(sr, settings);
        return XDocument.Load(reader);
    }
}
