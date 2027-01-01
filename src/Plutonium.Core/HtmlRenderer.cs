using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Plutonium.Core;

/// <summary>How embedded images/CSS are referenced in rendered chapters.</summary>
public enum ResourceMode
{
    /// <summary>Images inlined as data URIs (simple, but large chapters can
    /// exceed WebView2's NavigateToString size limit).</summary>
    DataUri,

    /// <summary>Resources written to a folder and served through a WebView2
    /// virtual host (https://plutonium.epub/...). Used by the app.</summary>
    VirtualHost,
}

/// <summary>Reading-display settings needed to render a chapter.</summary>
public sealed class ReaderDisplaySettings
{
    public double FontScale { get; set; } = 1.0;
    public double LineSpacing { get; set; } = 1.5;
    public int Margin { get; set; } = 48;
    public int Columns { get; set; } = 1;
}

/// <summary>
/// Builds a complete, self-contained HTML document for one chapter:
/// themed CSS (palette, font zoom, line spacing, margins, columns),
/// rewritten resource references, neutralised scripts/links, persisted
/// highlights embedded in the page config, and the reader script.
/// </summary>
public static class HtmlRenderer
{
    public const string VirtualHost = "plutonium.epub";

    private static readonly Regex BodyRegex = new(
        @"<body\b[^>]*>(.*?)</body\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex HeadRegex = new(
        @"<head\b[^>]*>.*?</head\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex ScriptRegex = new(
        @"<script\b[^>]*>.*?</script\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex StyleBlockRegex = new(
        @"<style\b[^>]*>(.*?)</style\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex LinkTagRegex = new(@"<link\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ImgTagRegex = new(@"<img\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ImageTagRegex = new(@"<image\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AnchorTagRegex = new(@"<a\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CssUrlRegex = new(
        @"url\(\s*(['""]?)([^)'""]+)\1\s*\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string RenderChapterHtml(
        EpubBookData book,
        ChapterData chapter,
        AppPalette palette,
        ReaderDisplaySettings display,
        IReadOnlyList<Highlight> highlightsForChapter,
        ResourceMode mode = ResourceMode.VirtualHost)
    {
        string baseDir = EpubParser.DirectoryOf(chapter.Href);
        string content = ExtractBody(chapter.Html);
        content = ScriptRegex.Replace(content, "<!-- plutonium: scripts removed -->");

        content = RewriteStylesheetLinks(content, book, baseDir, mode);
        content = RewriteStyleBlocks(content, book, baseDir, mode);
        content = RewriteImages(content, book, baseDir, mode);
        content = RewriteAnchors(content, book, baseDir);

        string configJson = BuildConfigJson(palette, highlightsForChapter);
        string script = ReaderScript.Script.Replace("__PLUTONIUM_CONFIG__", configJson);

        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\">");
        sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.Append("<title>").Append(EscapeHtml(chapter.Title)).Append("</title>");
        sb.Append("<style>").Append(BuildBaseCss(palette, display)).Append("</style>");
        sb.Append("</head><body>\n");
        sb.Append(content);
        sb.Append('\n').Append(script);
        sb.Append("\n</body></html>");
        return sb.ToString();
    }

    /// <summary>The URL a resource is referenced by in VirtualHost mode.</summary>
    public static string VirtualHostUrl(string resolvedZipPath)
    {
        string escaped = string.Join("/", resolvedZipPath.Split('/').Select(Uri.EscapeDataString));
        return $"https://{VirtualHost}/{escaped}";
    }

    private static string BuildBaseCss(AppPalette palette, ReaderDisplaySettings display)
    {
        var inv = CultureInfo.InvariantCulture;
        int fontPercent = (int)Math.Round(Math.Clamp(display.FontScale, 0.5, 4.0) * 100);
        int margin = Math.Clamp(display.Margin, 0, 240);
        string lineHeight = display.LineSpacing.ToString("0.00", inv);
        string columnsCss = display.Columns >= 2
            ? "column-count:2;column-gap:2.5em;"
            : "";

        return $$"""
        :root { color-scheme: {{palette.CssColorScheme}}; }
        html, body { margin:0; padding:0; background:#{{palette.Background}}; color:#{{palette.TextPrimary}}; }
        body {
          font-family: Georgia, 'Iowan Old Style', 'Times New Roman', serif;
          font-size: {{fontPercent}}%;
          line-height: {{lineHeight}};
          padding: {{margin.ToString(inv)}}px {{(margin + 24).ToString(inv)}}px {{(margin + 48).ToString(inv)}}px;
          {{columnsCss}}
          word-wrap: break-word;
        }
        h1, h2, h3, h4, h5, h6 { color:#{{palette.TextPrimary}}; line-height:1.25; }
        p { margin: 0 0 1em 0; text-align: justify; }
        a { color:#{{palette.Accent}}; text-decoration:none; }
        a:hover { text-decoration:underline; }
        img { max-width:100%; height:auto; cursor:zoom-in; }
        mark.plutonium-hl { border-radius:3px; padding:0 1px; cursor:pointer; color:inherit; }
        mark.plutonium-find { border-radius:3px; padding:0 1px; color:inherit; }
        ::selection { background:#{{palette.Accent}}; color:#{{palette.Background}}; }
        """;
    }

    private static string BuildConfigJson(AppPalette palette, IReadOnlyList<Highlight> highlights)
    {
        var array = new JsonArray();
        foreach (var h in highlights)
        {
            string bg = palette.HighlightCss(h.Color) + "73"; // ~45% alpha
            array.Add(new JsonObject
            {
                ["id"] = h.Id,
                ["quote"] = h.Quote,
                ["prefix"] = h.Prefix,
                ["suffix"] = h.Suffix,
                ["color"] = bg,
            });
        }
        var root = new JsonObject { ["highlights"] = array };
        return root.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    private static string ExtractBody(string html)
    {
        var m = BodyRegex.Match(html);
        if (m.Success)
        {
            return m.Groups[1].Value;
        }
        string noHead = HeadRegex.Replace(html, "");
        noHead = Regex.Replace(noHead, @"</?(html|body)\b[^>]*>", "", RegexOptions.IgnoreCase);
        return noHead;
    }

    private static string RewriteStylesheetLinks(string content, EpubBookData book, string baseDir, ResourceMode mode)
    {
        return LinkTagRegex.Replace(content, match =>
        {
            string tag = match.Value;
            string rel = GetAttr(tag, "rel") ?? "";
            string href = GetAttr(tag, "href") ?? "";
            if (!rel.Contains("stylesheet", StringComparison.OrdinalIgnoreCase) || href.Length == 0)
            {
                return tag;
            }
            string resolved = EpubParser.ResolveHref(baseDir, href);
            if (!book.Resources.TryGetValue(resolved, out byte[]? cssBytes))
            {
                return "";
            }
            if (mode == ResourceMode.VirtualHost)
            {
                return $"<link rel=\"stylesheet\" href=\"{VirtualHostUrl(resolved)}\">";
            }
            string css = Encoding.UTF8.GetString(cssBytes);
            css = RewriteCssUrls(css, EpubParser.DirectoryOf(resolved), book, mode);
            return "<style>\n" + css + "\n</style>";
        });
    }

    private static string RewriteStyleBlocks(string content, EpubBookData book, string baseDir, ResourceMode mode)
    {
        return StyleBlockRegex.Replace(content, match =>
        {
            string rewritten = RewriteCssUrls(match.Groups[1].Value, baseDir, book, mode);
            return "<style>" + rewritten + "</style>";
        });
    }

    private static string RewriteCssUrls(string css, string baseDir, EpubBookData book, ResourceMode mode)
    {
        return CssUrlRegex.Replace(css, match =>
        {
            string url = match.Groups[2].Value.Trim();
            if (IsExternal(url) || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return match.Value;
            }
            string resolved = EpubParser.ResolveHref(baseDir, url);
            return book.Resources.ContainsKey(resolved)
                ? $"url(\"{ResourceUrl(resolved, book, mode)}\")"
                : match.Value;
        });
    }

    private static string RewriteImages(string content, EpubBookData book, string baseDir, ResourceMode mode)
    {
        string RewriteTag(string tag, string attrName)
        {
            string src = GetAttr(tag, attrName) ?? "";
            if (src.Length == 0 || IsExternal(src) || src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return tag;
            }
            var (file, _) = EpubParser.SplitFragment(src);
            string resolved = EpubParser.ResolveHref(baseDir, file);
            if (!book.Resources.TryGetValue(resolved, out _))
            {
                return tag;
            }
            string rewritten = SetAttr(RemoveAttr(tag, "srcset"), attrName, ResourceUrl(resolved, book, mode));
            return rewritten;
        }

        content = ImgTagRegex.Replace(content, m => RewriteTag(m.Value, "src"));
        content = ImageTagRegex.Replace(content, m =>
        {
            string tag = m.Value;
            if (GetAttr(tag, "href") is not null)
            {
                return RewriteTag(tag, "href");
            }
            if (GetAttr(tag, "xlink:href") is not null)
            {
                return RewriteTag(tag, "xlink:href");
            }
            return tag;
        });
        return content;
    }

    private static string RewriteAnchors(string content, EpubBookData book, string baseDir)
    {
        return AnchorTagRegex.Replace(content, match =>
        {
            string tag = match.Value;
            string href = GetAttr(tag, "href") ?? "";
            if (href.Length == 0)
            {
                return tag;
            }
            if (href.StartsWith('#'))
            {
                // Same-chapter fragment: keep it, JS forwards it to the host.
                string frag = href[1..];
                string rewritten = SetAttr(tag, "data-plutonium-link", "#" + frag);
                return rewritten;
            }
            if (IsExternal(href))
            {
                return SetAttr(tag, "data-plutonium-link", href);
            }
            var (file, fragment) = EpubParser.SplitFragment(href);
            string resolved = EpubParser.ResolveHref(baseDir, file);
            string linkTarget = fragment is not null ? resolved + "#" + fragment : resolved;
            string withData = SetAttr(tag, "data-plutonium-link", linkTarget);
            return SetAttr(withData, "href", "#");
        });
    }

    private static string ResourceUrl(string resolvedZipPath, EpubBookData book, ResourceMode mode)
    {
        if (mode == ResourceMode.VirtualHost)
        {
            return VirtualHostUrl(resolvedZipPath);
        }
        return book.Resources.TryGetValue(resolvedZipPath, out byte[]? bytes)
            ? DataUriForResource(resolvedZipPath, bytes)
            : VirtualHostUrl(resolvedZipPath);
    }
    public static string MimeForPath(string path)
    {
        string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".svg" => "image/svg+xml",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".css" => "text/css",
            ".ttf" => "font/ttf",
            ".otf" => "font/otf",
            ".woff" => "font/woff",
            ".woff2" => "font/woff2",
            _ => "application/octet-stream",
        };
    }

    public static string DataUriForResource(string resolvedZipPath, byte[] bytes) =>
        $"data:{MimeForPath(resolvedZipPath)};base64,{Convert.ToBase64String(bytes)}";

    private static bool IsExternal(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("//", StringComparison.OrdinalIgnoreCase);

    private static string? GetAttr(string tag, string name)
    {
        var m = Regex.Match(tag, $@"\b{Regex.Escape(name)}\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            return m.Groups[1].Value;
        }
        m = Regex.Match(tag, $@"\b{Regex.Escape(name)}\s*=\s*'([^']*)'", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            return m.Groups[1].Value;
        }
        return null;
    }

    private static string RemoveAttr(string tag, string name)
    {
        string result = Regex.Replace(tag, $@"\s+{Regex.Escape(name)}\s*=\s*""[^""]*""", "", RegexOptions.IgnoreCase);
        result = Regex.Replace(result, $@"\s+{Regex.Escape(name)}\s*=\s*'[^']*'", "", RegexOptions.IgnoreCase);
        return result;
    }

    private static string SetAttr(string tag, string name, string value)
    {
        string cleaned = RemoveAttr(tag, name);
        string escaped = value.Replace("\"", "&quot;");
        // Insert before the closing '>' (handling self-closing '/>').
        int gt = cleaned.LastIndexOf('>');
        if (gt < 0)
        {
            return cleaned;
        }
        string before = cleaned[..gt];
        string after = cleaned[gt..];
        string trimmedBefore = before.TrimEnd();
        if (trimmedBefore.EndsWith('/'))
        {
            string open = trimmedBefore[..^1].TrimEnd();
            return $"{open} {name}=\"{escaped}\"{after}";
        }
        return $"{before} {name}=\"{escaped}\"{after}";
    }

    private static string EscapeHtml(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
