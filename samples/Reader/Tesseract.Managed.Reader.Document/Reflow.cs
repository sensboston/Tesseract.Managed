// The document level steps of the builder: running headers, footers and page numbers are dropped, paragraphs that a page
// or column break cut are joined (with the hyphen of a cut word removed), footnotes are moved out of the way of that join,
// and the flow is split into sections at the level 1 headings.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Tesseract.Managed.Reader.Document;

internal static class Reflow
{
    // The top and the bottom of the page where a running header or footer can be (share of the page height).
    private const double Zone = 0.10;

    // The zone where a small line is taken for a header or footer even without a repeat.
    private const double SmallZone = 0.08;

    private static readonly Regex PageNumber =
        new Regex(@"^[\s\-–—.·•\[\(<]*\d{1,5}[\s\-–—.·•\]\)>]*$", RegexOptions.Compiled);

    internal static Book Build(IReadOnlyList<Page> pages, BuilderOptions options)
    {
        HashSet<Block> removed = options.RemoveHeadersAndFooters ? FindRunningLines(pages) : new HashSet<Block>();
        HashSet<Block> footnotes = options.JoinAcrossPages ? FindFootnotes(pages, removed) : new HashSet<Block>();

        // The flow: the blocks of all pages in order, without the removed ones. The footnotes at the foot of a page wait until
        // the paragraph that the page break cut is joined with its end on the next page, and follow it.
        var flow = new List<Block>();
        var waiting = new List<Block>();
        foreach (Page page in pages)
        {
            foreach (Block block in page.Blocks)
            {
                if (removed.Contains(block))
                {
                    continue;
                }
                if (footnotes.Contains(block))
                {
                    waiting.Add(block);
                    continue;
                }
                if (options.JoinAcrossPages && flow.Count > 0 && block is Paragraph next &&
                    flow[flow.Count - 1] is Paragraph previous && CanJoin(previous, next))
                {
                    flow[flow.Count - 1] = Join(previous, next, options.Dehyphenate);
                    continue;
                }
                flow.AddRange(waiting);
                waiting.Clear();
                flow.Add(block);
            }
        }
        flow.AddRange(waiting);

        List<Section> sections = Split(flow);
        string title = TitleOf(flow, options);
        return new Book(title, options.Languages, sections, pages);
    }

    // The book title: the given or found one, else the first heading, else the fallback (the file name), else a fixed text.
    private static string TitleOf(List<Block> flow, BuilderOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.Title))
        {
            return options.Title!;
        }
        Paragraph? first = flow.OfType<Paragraph>().FirstOrDefault(p => p.Style.HeadingLevel > 0);
        if (first != null)
        {
            string text = TextUtil.PlainText(first.Spans).Trim();
            if (text.Length > 0)
            {
                return text;
            }
        }
        return string.IsNullOrWhiteSpace(options.FallbackTitle) ? "Untitled" : options.FallbackTitle!;
    }

    // The sections: a level 1 heading opens a section and becomes its title.
    private static List<Section> Split(List<Block> flow)
    {
        var sections = new List<Section>();
        string? title = null;
        var blocks = new List<Block>();
        foreach (Block block in flow)
        {
            if (block is Paragraph p && p.Style.HeadingLevel == 1)
            {
                if (title != null || blocks.Count > 0)
                {
                    sections.Add(new Section(title, blocks));
                }
                title = TextUtil.PlainText(p.Spans).Trim();
                blocks = new List<Block>();
            }
            else
            {
                blocks.Add(block);
            }
        }
        if (title != null || blocks.Count > 0)
        {
            sections.Add(new Section(title, blocks));
        }
        return sections;
    }

    // Two body paragraphs that follow each other in the flow belong together when the first does not end a sentence and the
    // second goes on with a lower case letter.
    internal static bool CanJoin(Paragraph previous, Paragraph next)
    {
        if (previous.Style.HeadingLevel != 0 || next.Style.HeadingLevel != 0 || previous.Spans.Count == 0 ||
            next.Spans.Count == 0)
        {
            return false;
        }
        string a = TextUtil.PlainText(previous.Spans).TrimEnd();
        string b = TextUtil.PlainText(next.Spans).TrimStart();
        if (a.Length == 0 || b.Length == 0)
        {
            return false;
        }
        bool hyphenCut = TextUtil.EndsWithWordHyphen(a);
        // The indent is not asked about: the first line of a page is often taken for indented, and a paragraph does not
        // begin with a lower case letter after a sentence that is not finished.
        return (hyphenCut || !TextUtil.EndsSentence(a)) && TextUtil.StartsLower(b);
    }

    // The footnotes: the last body paragraphs of a page, in its lower half, in a smaller type than the text of the book and
    // below text of the usual size.
    private static HashSet<Block> FindFootnotes(IReadOnlyList<Page> pages, HashSet<Block> removed)
    {
        var notes = new HashSet<Block>();
        double bodySize = BodySize(pages);
        if (bodySize <= 0)
        {
            return notes;
        }
        foreach (Page page in pages)
        {
            List<Paragraph> paragraphs = page.Blocks.OfType<Paragraph>().Where(p => !removed.Contains(p) && p.Spans.Count > 0).ToList();
            int first = paragraphs.Count;
            while (first > 0 && IsNote(paragraphs[first - 1], page, bodySize))
            {
                first--;
            }
            // Only under text of the usual size: a page of small type has no footnotes to move.
            if (first > 0 && first < paragraphs.Count && (paragraphs[first - 1].Spans[0].SizePt ?? 0) > 0.9 * bodySize)
            {
                notes.UnionWith(paragraphs.Skip(first));
            }
        }
        return notes;
    }

    private static bool IsNote(Paragraph p, Page page, double bodySize) =>
        p.Style.HeadingLevel == 0 && p.Spans[0].SizePt is float size && size <= 0.85 * bodySize &&
        page.Height > 0 && p.Bounds.Top > 0.5 * page.Height;

    internal static Paragraph Join(Paragraph previous, Paragraph next, bool dehyphenate)
    {
        IReadOnlyList<Span> spans = TextUtil.JoinSpans(previous.Spans, next.Spans, dehyphenate);
        return previous with { Spans = spans };
    }

    // The paragraphs that are running headers, footers or page numbers.
    private static HashSet<Block> FindRunningLines(IReadOnlyList<Page> pages)
    {
        var removed = new HashSet<Block>();
        if (pages.Count == 0)
        {
            return removed;
        }
        double bodySize = BodySize(pages);

        // Candidates: short paragraphs in the top or bottom zone.
        var candidates = new List<(Page Page, Paragraph Paragraph, string Key, bool Top, double Y)>();
        foreach (Page page in pages)
        {
            if (page.Height <= 0)
            {
                continue;
            }
            foreach (Paragraph p in page.Blocks.OfType<Paragraph>())
            {
                string text = TextUtil.PlainText(p.Spans).Trim();
                if (text.Length == 0 || text.Length > 140 || p.Style.HeadingLevel == 1 && !IsPageNumber(text))
                {
                    continue;
                }
                double center = p.Bounds.Top + p.Bounds.Height / 2.0;
                bool top = center < Zone * page.Height;
                bool bottom = center > (1 - Zone) * page.Height;
                if (!top && !bottom)
                {
                    continue;
                }
                // A running line is one or two lines high.
                double points = p.Bounds.Height * 72.0 / Math.Max(1, page.Dpi);
                double size = p.Spans[0].SizePt ?? 10;
                if (points > 2.6 * size)
                {
                    continue;
                }
                candidates.Add((page, p, Normalize(text), top, center / page.Height));
            }
        }

        int minCount = Math.Max(2, (int)Math.Ceiling(0.3 * pages.Count));
        foreach (var candidate in candidates)
        {
            string text = TextUtil.PlainText(candidate.Paragraph.Spans).Trim();
            if (IsPageNumber(text))
            {
                removed.Add(candidate.Paragraph);
                continue;
            }
            int same = candidates.Count(o => o.Top == candidate.Top && o.Key == candidate.Key &&
                                             Math.Abs(o.Y - candidate.Y) < 0.025);
            if (same >= minCount && candidate.Key.Length > 0)
            {
                removed.Add(candidate.Paragraph);
                continue;
            }
            // A small line in the margin that has no repeat: still a header or footer.
            double size = candidate.Paragraph.Spans[0].SizePt ?? 10;
            double yCenter = candidate.Y;
            bool inSmallZone = yCenter < SmallZone || yCenter > 1 - SmallZone;
            if (inSmallZone && bodySize > 0 && size <= 0.9 * bodySize && candidate.Paragraph.Style.HeadingLevel == 0)
            {
                removed.Add(candidate.Paragraph);
            }
        }
        return removed;
    }

    // The most common size of body paragraphs in points.
    private static double BodySize(IReadOnlyList<Page> pages)
    {
        var sizes = new List<double>();
        foreach (Page page in pages)
        {
            foreach (Paragraph p in page.Blocks.OfType<Paragraph>())
            {
                if (p.Style.HeadingLevel == 0 && p.Spans.Count > 0 && p.Spans[0].SizePt.HasValue && p.Bounds.Height > 0 &&
                    p.Bounds.Height * 72.0 / Math.Max(1, page.Dpi) > 2.6 * p.Spans[0].SizePt!.Value)
                {
                    sizes.Add(p.Spans[0].SizePt!.Value);
                }
            }
        }
        return TextUtil.Median(sizes);
    }

    internal static bool IsPageNumber(string text) => PageNumber.IsMatch(text);

    // The key of a line for the comparison between pages: lower case, the digits replaced, no punctuation at the ends.
    internal static string Normalize(string text)
    {
        var sb = new StringBuilder();
        bool space = false;
        foreach (char c in text.ToLower(CultureInfo.InvariantCulture))
        {
            if (char.IsDigit(c))
            {
                if (sb.Length == 0 || sb[sb.Length - 1] != '#')
                {
                    sb.Append('#');
                }
                space = false;
            }
            else if (char.IsWhiteSpace(c))
            {
                space = true;
            }
            else
            {
                if (space && sb.Length > 0)
                {
                    sb.Append(' ');
                }
                space = false;
                sb.Append(c);
            }
        }
        return sb.ToString().Trim(' ', '-', '.', '–', '—');
    }
}
