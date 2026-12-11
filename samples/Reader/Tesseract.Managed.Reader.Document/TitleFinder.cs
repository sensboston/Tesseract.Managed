// The title of a book from its recognized pages, by two simple signs:
//
// 1. The running header: many books print their title at the top of every other page. The most frequent first line of the
//    pages, if it is on a good share of them, is taken.
// 2. The title page: among the first pages, a page with few lines whose largest line is much larger than the body text.
//    That line (with the lines of the same size right below it) is the title.
//
// The running header wins when both are found and do not agree: the largest line of an early page may also be the name of
// a series or a publisher. When they agree, the title page gives the text, its line breaks and case are usually better.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Tesseract.Managed.Reader.Document;

/// <summary>Finds the title of a book in its recognized pages.</summary>
public static class TitleFinder
{
    // The top of the page where a running header is (share of the page height).
    private const double HeaderZone = 0.10;

    // The share of the pages that must carry the same header.
    private const double HeaderShare = 0.25;

    // The first pages searched for a title page, and the most lines such a page has.
    private const int TitlePages = 15;
    private const int TitlePageMaxLines = 15;

    // How much higher than a line of body text the title line must be (body lines have letters that go below the line,
    // titles are often in capitals that do not, so a title in a much larger type is only about 1.4 times as high).
    private const double TitleScale = 1.3;

    // The confidence a title page line needs.
    private const float MinConfidence = 70;

    // Short words that stay in lower case when a title in capitals is turned into title case.
    private static readonly HashSet<string> SmallWords = new(StringComparer.Ordinal)
    {
        "a", "an", "and", "as", "at", "by", "for", "from", "in", "of", "on", "or", "the", "to", "with",
    };

    /// <summary>The title; null if neither sign is found.</summary>
    /// <param name="pages">The recognized pages in the order of the book.</param>
    public static string? Find(IReadOnlyList<OcrPage> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        string? header = RunningHeader(pages);
        string? titlePage = TitlePage(pages);
        string? title = header ?? titlePage;
        if (header != null && titlePage != null)
        {
            string a = Key(header);
            string b = Key(titlePage);
            title = Agree(a, b) ? titlePage : header;
        }
        return title == null ? null : Tidy(title);
    }

    private static string? RunningHeader(IReadOnlyList<OcrPage> pages)
    {
        var counts = new Dictionary<string, (int Count, string Text)>(StringComparer.Ordinal);
        foreach (OcrPage page in pages)
        {
            OcrLine? first = Lines(page).FirstOrDefault();
            if (first == null || page.Height <= 0 || first.Bounds.Top + first.Bounds.Height / 2.0 > HeaderZone * page.Height)
            {
                continue;
            }
            string text = StripPageNumber(first.Text);
            string key = Key(text);
            if (key.Length < 3)
            {
                continue;
            }
            counts[key] = counts.TryGetValue(key, out var seen) ? (seen.Count + 1, seen.Text) : (1, text);
        }
        if (counts.Count == 0)
        {
            return null;
        }
        var best = counts.Values.MaxBy(v => v.Count);
        return pages.Count >= 8 && best.Count >= Math.Max(3, HeaderShare * pages.Count) ? best.Text : null;
    }

    private static string? TitlePage(IReadOnlyList<OcrPage> pages)
    {
        double body = BodyLineHeight(pages);
        if (body <= 0)
        {
            return null;
        }
        string? best = null;
        double bestHeight = 0;
        foreach (OcrPage page in pages.Take(TitlePages))
        {
            // Lines with a few letters and a good confidence: a logo or an ornament is read as a short line of junk.
            List<OcrLine> lines = Lines(page).Where(l => l.Text.Count(char.IsLetter) >= 4 && l.Confidence >= MinConfidence).ToList();
            if (lines.Count == 0 || lines.Count > TitlePageMaxLines)
            {
                continue;
            }
            int top = 0;
            for (int i = 1; i < lines.Count; i++)
            {
                if (Height(lines[i]) > Height(lines[top]))
                {
                    top = i;
                }
            }
            double height = Height(lines[top]);
            if (height < TitleScale * body || height <= bestHeight)
            {
                continue;
            }
            // A title of two or three lines: the lines of about the same size right above and below the largest one.
            int first = top;
            while (first > 0 && SameTitle(lines[first - 1], lines[first], height))
            {
                first--;
            }
            int last = top;
            while (last + 1 < lines.Count && SameTitle(lines[last], lines[last + 1], height))
            {
                last++;
            }
            string text = string.Join(' ', lines.Skip(first).Take(last - first + 1).Select(l => l.Text.Trim()));
            bestHeight = height;
            best = text;
        }
        return best;
    }

    // The lower line goes on the title of the upper one: about as large as the title, and close below it.
    private static bool SameTitle(OcrLine upper, OcrLine lower, double height)
    {
        int gap = lower.Bounds.Top - upper.Bounds.Top - upper.Bounds.Height;
        return Height(upper) >= 0.8 * height && Height(lower) >= 0.8 * height && gap <= 1.2 * height;
    }

    // The usual height of a line of body text: the median of the longer lines.
    private static double BodyLineHeight(IReadOnlyList<OcrPage> pages)
    {
        var heights = new List<double>();
        foreach (OcrPage page in pages)
        {
            foreach (OcrLine line in Lines(page))
            {
                if (line.Text.Length >= 30)
                {
                    heights.Add(Height(line));
                }
            }
        }
        return TextUtil.Median(heights);
    }

    // The height of the type of a line: the median height of its words. The box of the whole line can be much higher when
    // a picture or a rule next to it was taken into the line.
    private static double Height(OcrLine line)
    {
        List<double> words = line.Words.Where(w => w.Text.Count(char.IsLetter) >= 2).Select(w => (double)w.Bounds.Height).ToList();
        return words.Count > 0 ? TextUtil.Median(words) : line.Bounds.Height;
    }

    private static IEnumerable<OcrLine> Lines(OcrPage page)
    {
        return page.Blocks.SelectMany(b => b.Paragraphs).SelectMany(p => p.Lines).Where(l => l.Text.Trim().Length > 0)
                   .OrderBy(l => l.Bounds.Top);
    }

    // Two keys name the same title when most of the shorter one is the start of the longer one: a recognition error in the
    // last letters ("Assist" for "Assisi") or a subtitle on the title page does not matter.
    private static bool Agree(string a, string b)
    {
        int shorter = Math.Min(a.Length, b.Length);
        int same = 0;
        while (same < shorter && a[same] == b[same])
        {
            same++;
        }
        return same >= 0.8 * shorter;
    }

    // A running header often has the page number at one end.
    private static string StripPageNumber(string text)
    {
        return text.Trim().Trim("0123456789 .,-–—|".ToCharArray()).Trim();
    }

    // The letters of a line in lower case, for the comparison of lines.
    private static string Key(string text)
    {
        var key = new StringBuilder();
        foreach (char c in text)
        {
            if (char.IsLetter(c))
            {
                key.Append(char.ToLowerInvariant(c));
            }
        }
        return key.ToString();
    }

    // Spaces made single, the punctuation at the end dropped, and a title in capitals written as titles are: "St. Francis of
    // Assisi", "Гиганты техники".
    private static string Tidy(string title)
    {
        string text = string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.', ',', ';', ':');
        int letters = text.Count(char.IsLetter);
        if (letters == 0 || text.Count(char.IsUpper) < 0.8 * letters)
        {
            return text;
        }
        string lower = text.ToLower(CultureInfo.CurrentCulture);
        if (lower.Any(c => c >= '\u0400' && c <= '\u04FF'))
        {
            // Russian and the other Cyrillic languages write only the first word of a title with a capital.
            return char.ToUpper(lower[0], CultureInfo.CurrentCulture) + lower[1..];
        }
        string[] words = lower.Split(' ');
        for (int i = 0; i < words.Length; i++)
        {
            if (i > 0 && SmallWords.Contains(words[i]))
            {
                continue;
            }
            words[i] = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(words[i]);
        }
        return string.Join(' ', words);
    }
}
