namespace Plutonium.Core;

/// <summary>
/// Plain-text full-text search across a book (no regex, per spec).
/// Chapters are converted to plain text once per query; matches return a
/// context snippet plus the matched text so the reader can scroll to it.
/// </summary>
public static class BookSearch
{
    /// <summary>Hard cap so a huge book / tiny query cannot flood the UI.</summary>
    public const int MaxResults = 500;

    public static List<SearchResult> Search(EpubBookData book, string query)
    {
        var results = new List<SearchResult>();
        string needle = (query ?? "").Trim();
        if (needle.Length == 0)
        {
            return results;
        }

        foreach (var chapter in book.Chapters)
        {
            if (results.Count >= MaxResults)
            {
                break;
            }
            string text = TextUtil.HtmlToText(chapter.Html);
            int index = 0;
            while (index <= text.Length - needle.Length)
            {
                int found = text.IndexOf(needle, index, StringComparison.OrdinalIgnoreCase);
                if (found < 0)
                {
                    break;
                }
                const int context = 60;
                int start = Math.Max(0, found - context);
                int length = Math.Min(text.Length - start, context + needle.Length + context);
                string snippet = text[start..(start + length)].Trim();
                if (start > 0)
                {
                    snippet = "…" + snippet;
                }
                if (start + length < text.Length)
                {
                    snippet += "…";
                }
                results.Add(new SearchResult
                {
                    ChapterIndex = chapter.Index,
                    ChapterHref = chapter.Href,
                    ChapterTitle = chapter.Title,
                    Snippet = snippet,
                    CharIndex = found,
                    MatchedText = text.Substring(found, needle.Length),
                });
                if (results.Count >= MaxResults)
                {
                    break;
                }
                index = found + Math.Max(1, needle.Length);
            }
        }
        return results;
    }

    /// <summary>Search within a book's highlights and notes (sidebar search box).</summary>
    public static List<Highlight> SearchHighlights(IEnumerable<Highlight> highlights, string query)
    {
        string needle = (query ?? "").Trim();
        if (needle.Length == 0)
        {
            return highlights.ToList();
        }
        return highlights.Where(h =>
                h.Quote.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || h.Note.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }
}
