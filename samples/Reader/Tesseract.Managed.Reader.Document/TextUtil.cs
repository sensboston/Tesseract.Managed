// Small text helpers of the builder: hyphens, sentence ends, joining spans.
using System;
using System.Collections.Generic;
using System.Text;

namespace Tesseract.Managed.Reader.Document;

internal static class TextUtil
{
    // Hyphen-minus, soft hyphen, hyphen and non-breaking hyphen.
    internal static bool IsHyphen(char c) => c == '-' || c == '­' || c == '‐' || c == '‑';

    // True when the text ends with a hyphen that cuts a word: a letter before the hyphen.
    internal static bool EndsWithWordHyphen(string text)
    {
        if (text.Length < 2)
        {
            return false;
        }
        return IsHyphen(text[text.Length - 1]) && char.IsLetter(text[text.Length - 2]);
    }

    // The first letter of the text, skipping quotes, brackets and dashes; '\0' if there is none.
    internal static char FirstLetter(string text)
    {
        foreach (char c in text)
        {
            if (char.IsLetter(c))
            {
                return c;
            }
            if (char.IsDigit(c))
            {
                return '\0';
            }
        }
        return '\0';
    }

    // True when the text starts with a lower case letter (after quotes and brackets).
    internal static bool StartsLower(string text)
    {
        char c = FirstLetter(text);
        return c != '\0' && char.IsLower(c);
    }

    // True when the text ends a sentence: a full stop, a question or exclamation mark, an ellipsis or a colon, also inside
    // closing quotes and brackets.
    internal static bool EndsSentence(string text)
    {
        for (int i = text.Length - 1; i >= 0; i--)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c) || c == '"' || c == '\'' || c == ')' || c == ']' || c == '»' || c == '”' ||
                c == '’' || c == '›' || c == '*')
            {
                continue;
            }
            return c == '.' || c == '?' || c == '!' || c == '…' || c == ':' || c == '。' || c == '！' ||
                   c == '？';
        }
        return true;
    }

    // The plain text of the spans.
    internal static string PlainText(IReadOnlyList<Span> spans)
    {
        if (spans.Count == 1)
        {
            return spans[0].Text;
        }
        var sb = new StringBuilder();
        foreach (Span span in spans)
        {
            sb.Append(span.Text);
        }
        return sb.ToString();
    }

    // The same formatting: spans with it can be merged.
    internal static bool SameFormat(Span a, Span b) =>
        a.Bold == b.Bold && a.Italic == b.Italic && a.SizePt == b.SizePt && a.Language == b.Language;

    // Joins two lists of spans. When the first ends with a hyphen that cuts a word and the second starts with a lower case
    // letter, the hyphen is dropped and nothing is put between them; otherwise a space.
    internal static IReadOnlyList<Span> JoinSpans(IReadOnlyList<Span> first, IReadOnlyList<Span> second, bool dehyphenate)
    {
        var result = new List<Span>(first);
        var tail = new List<Span>(second);
        string last = result[result.Count - 1].Text.TrimEnd();
        bool cut = dehyphenate && EndsWithWordHyphen(last) && StartsLower(TextUtil.PlainText(second));
        if (cut)
        {
            result[result.Count - 1] = result[result.Count - 1] with { Text = last.Substring(0, last.Length - 1) };
        }
        else if (!result[result.Count - 1].Text.EndsWith(' '))
        {
            result[result.Count - 1] = result[result.Count - 1] with { Text = result[result.Count - 1].Text + " " };
        }
        result.AddRange(tail);
        return Merge(result);
    }

    // Merges neighbouring spans of the same formatting and drops empty ones.
    internal static IReadOnlyList<Span> Merge(IEnumerable<Span> spans)
    {
        var result = new List<Span>();
        foreach (Span span in spans)
        {
            if (span.Text.Length == 0)
            {
                continue;
            }
            if (result.Count > 0 && SameFormat(result[result.Count - 1], span))
            {
                result[result.Count - 1] = result[result.Count - 1] with { Text = result[result.Count - 1].Text + span.Text };
            }
            else
            {
                result.Add(span);
            }
        }
        return result;
    }

    // The text without the characters that XML 1.0 cannot hold (control characters, lone surrogates).
    internal static string XmlClean(string text)
    {
        StringBuilder? sb = null;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            bool ok = System.Xml.XmlConvert.IsXmlChar(c);
            if (!ok && char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                sb?.Append(c).Append(text[i + 1]);
                i++;
                continue;
            }
            if (ok)
            {
                sb?.Append(c);
            }
            else if (sb == null)
            {
                sb = new StringBuilder(text, 0, i, text.Length);
            }
        }
        return sb == null ? text : sb.ToString();
    }

    // The median of a list of numbers; 0 for an empty list.
    internal static double Median(List<double> values)
    {
        if (values.Count == 0)
        {
            return 0;
        }
        values.Sort();
        int n = values.Count;
        return n % 2 == 1 ? values[n / 2] : (values[n / 2 - 1] + values[n / 2]) / 2;
    }
}
