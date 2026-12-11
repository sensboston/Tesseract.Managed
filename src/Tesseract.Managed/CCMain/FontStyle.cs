// Port of Tesseract 5.5.5 (tag 5.5.5, commit 4292f689) src/ccmain/fontstyle.cpp and src/ccmain/fontstyle.h: the
// estimation of bold, italic and underlined for the words that LSTM recognized (parameter lstm_font_attributes):
// TextShape and MeasureTextShape, NamelessFont, WordStrokes and SetWordWeights (with MeasureRow and Median),
// FindUnderlinedWords, the helpers StyleFromNeighbours, QuarterTurns, HasUprightScript, HasLineLikeStrokes,
// MeasureTurnedText, ClipBlockImage and MarkUnderlinedWords, and Tesseract::font_style_pass.
//
// Not ported, and why:
// - The debug output: the parameter tessedit_debug_fonts and its tprintf messages in MarkUnderlinedWords and
//   font_style_pass ("Word underline: ...", "Word style: ..."). They write to the log only and change no result.
//   MarkUnderlinedWords therefore has no debug argument. The value *median that only the second message prints is
//   still computed (it is the reference for bold).
// - TESS_API: the export attribute of the C++ functions has no meaning here; the functions are internal.
//
// Notes on fidelity:
// - Float and double intermediate values, the order of the operations and the integer conversions are those of the
//   C++ code (the reference is built with -ffp-contract=off). std::lround of a float is MathF.Round with
//   MidpointRounding.AwayFromZero; std::ceil, std::floor and std::fabs are the float functions of MathF. No
//   transcendental function is used.
// - std::sort and std::nth_element are StdAlgorithms.Sort and StdAlgorithms.NthElement. std::upper_bound and
//   std::max_element have a unique result for the inputs used here and are written out (UpperBound, first maximum).
// - The runs and the pointers into the image data of upstream are indices into the data of the Pix.
// - pix_removed_lines_ is set only by Tesseract::SetupPageSegAndDetectOrientation (the layout analysis of the
//   column modes, PageSegMain.cs); it is null, as it is upstream, for the modes without
//   a line finder.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Leptonica;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using Image = Tesseract.CCStruct.Image;

namespace Tesseract.CCMain;

/// <summary>Shape of the text in a binary image, measured without any knowledge of the characters (fontstyle.h: TextShape).</summary>
internal sealed class TextShape
{
    // Horizontal shear which makes the strokes of the text vertical. It is the tangent of the slant angle and
    // positive for text which leans to the right, so about 0 for upright and 0.1 to 0.3 for italic text.
    internal float slant = 0.0f;

    // False if the strongest strokes of the text have a slant outside the range of upright and italic text, which is
    // from -0.1 to 0.35. That is the case for text with mainly diagonal strokes, for example "wavy". The slant is 0
    // then.
    internal bool has_slant = false;

    // Typical width of the strokes in pixels, measured along the pixel rows.
    internal float stroke_width = 0.0f;
}

/// <summary>Measurements of a word for the estimation of bold (fontstyle.h: WordStrokes).</summary>
internal sealed class WordStrokes
{
    // Number of the text line of the word. The words of a line follow each other.
    internal int row = 0;

    // x-height of the text line from the layout analysis in pixels.
    internal float x_height = 0.0f;

    // Typical width of the strokes of the word in pixels.
    internal float stroke = 0.0f;

    // Height of the word above the baseline in pixels.
    internal float height = 0.0f;

    // The word has lowercase letters.
    internal bool has_lower = false;

    // The word has capital letters, no lowercase letters and no accents.
    internal bool capitals_only = false;

    // The word has enough text for a decision of its own.
    internal bool reliable = false;

    internal bool italic = false;

    // Result: width of the strokes relative to the size of the text.
    internal float weight = 0.0f;
}

/// <summary>The functions of fontstyle.cpp and fontstyle.h that do not belong to the Tesseract class.</summary>
internal static class FontStyle
{
    // fontstyle.cpp: kMinTextSlant, kMaxTextSlant. Range of the slants of upright and italic text, as tangents of the
    // slant angle. Strokes outside this range are diagonal strokes like those of v, w and y.
    internal const float kMinTextSlant = -0.1f;
    internal const float kMaxTextSlant = 0.35f;

    // fontstyle.cpp: kSlantStep, kNumSlants. The slants are tested in these steps. The test includes one more slant on
    // each side of the range to see whether a maximum at its limit is a real one, so kNumSlants is
    // (kMaxTextSlant - kMinTextSlant) / kSlantStep + 3.
    internal const float kSlantStep = 0.05f;
    internal const int kNumSlants = 12;

    // fontstyle.cpp: kSubPixels. Resolution of the shear in fractions of a pixel.
    internal const int kSubPixels = 4;

    // fontstyle.cpp: kItalicSlant. A word is italic if its slant is at least this value.
    internal const float kItalicSlant = 0.07f;

    // fontstyle.cpp: kBoldFactor. A word is bold if its strokes are at least this much wider than those of the typical
    // word of the page, relative to the size of the text.
    internal const float kBoldFactor = 1.25f;

    // fontstyle.cpp: kThinWordsQuantile, kThinWordsRange. The stroke width of the regular words of a text line is the
    // median of its thin words. Those are the words up to this factor above the stroke width at this quantile of the
    // words, so some bold words do not change it.
    internal const float kThinWordsQuantile = 0.15f;
    internal const float kThinWordsRange = 1.15f;

    // fontstyle.cpp: kSameStrokeTolerance, kSameHeightTolerance, kTallWordsQuantile. Text lines have the same font and
    // size if their regular stroke widths and the heights of their tall words differ by less than these shares. The
    // height of the tall words is the one at this quantile of the words.
    internal const float kSameStrokeTolerance = 0.08f;
    internal const float kSameHeightTolerance = 0.2f;
    internal const float kTallWordsQuantile = 0.75f;

    // fontstyle.cpp: kMaxLowWord, kMinLowWord. The x-height of a text line is too large if a word with lowercase letters
    // is lower than this share of it. A word cannot be lower than half of it.
    internal const float kMaxLowWord = 0.85f;
    internal const float kMinLowWord = 0.5f;

    // fontstyle.cpp: kXHeightOfCapitals. Typical x-height of a font relative to the height of its capital letters.
    internal const float kXHeightOfCapitals = 0.7f;

    // fontstyle.cpp: kMinItalicWords. The italic words of a page have a reference of their own for bold if there are at
    // least this many of them.
    internal const int kMinItalicWords = 5;

    // fontstyle.cpp: kMinStyleLetters. A word needs this number of letters and digits for a decision of its own.
    internal const int kMinStyleLetters = 3;

    // fontstyle.cpp: kMaxUnderlineRise, kMaxUnderlineOffset. An underline is searched from this share of the x-height
    // above the baseline to this share of it below the baseline. The search starts above the baseline, because the
    // baseline of the layout analysis is too low where descenders join the text and its underline.
    internal const float kMaxUnderlineRise = 0.3f;
    internal const float kMaxUnderlineOffset = 0.8f;

    // fontstyle.cpp: kUnderlineSlack. A line which was found there is followed to the neighbours of the word in rows
    // which are up to this share of the x-height further away, because the baseline is not exact.
    internal const float kUnderlineSlack = 0.5f;

    // fontstyle.cpp: kMinUnderlinePiece. A line consists of horizontal runs of pixels which are at least this share of
    // the x-height long. The serifs and the bars of the letters are shorter.
    internal const float kMinUnderlinePiece = 0.75f;

    // fontstyle.cpp: kMinUnderlineRun. One of its runs is at least this share of the x-height long, which is longer than
    // the bar of any letter, for example that of E, L or Z.
    internal const float kMinUnderlineRun = 1.5f;

    // fontstyle.cpp: kMaxUnderlineThickness. A line is thicker than a line of the background which is this share of the
    // x-height.
    internal const float kMaxUnderlineThickness = 0.3f;

    // fontstyle.cpp: kMinUnderlineCover. An underline covers at least this share of the columns of a word.
    internal const float kMinUnderlineCover = 0.8f;

    // fontstyle.cpp: kMaxUnderlineGap. A line can have gaps of this share of the x-height, for example next to a
    // descender.
    internal const float kMaxUnderlineGap = 0.15f;

    // fontstyle.cpp: kMaxUnderlineOverhang. A line which goes on for more than this share of the x-height beyond the
    // text is a ruling.
    internal const float kMaxUnderlineOverhang = 0.5f;

    // fontstyle.cpp: kUnderlineMargin. Space on both sides of a text line which is needed to see that, as a share of
    // the x-height.
    internal const float kUnderlineMargin = 1.0f;

    // fontstyle.cpp: kDiagonalLetters. Letters and symbols with diagonal strokes which can have the slant of the stems
    // of italic text. They are left out when the slant is measured.
    private static readonly byte[] kDiagonalLetters = { (byte)'A', (byte)'M', (byte)'V', (byte)'W', (byte)'X', (byte)'Y',
                                                        (byte)'v', (byte)'w', (byte)'x', (byte)'y', (byte)'/' };

    // fontstyle.cpp: PixelRun (anonymous namespace). A horizontal run of text pixels: row y, columns start to end - 1.
    private readonly struct PixelRun
    {
        internal readonly int y;
        internal readonly int start;
        internal readonly int end;

        internal PixelRun(int y, int start, int end)
        {
            this.y = y;
            this.start = start;
            this.end = end;
        }
    }

    // fontstyle.cpp: WordStyle (anonymous namespace). Style measurements and decisions for one word.
    internal sealed class WordStyle
    {
        internal WERD_RES? word = null;
        internal ROW? row = null;

        // Slant of the text relative to the perpendicular of the baseline.
        internal float slant = 0.0f;

        // Stroke width relative to the size of the text.
        internal float weight = 0.0f;

        // The word has enough text for a decision of its own on bold.
        internal bool bold_reliable = false;

        // The same for italic, which also needs strokes with a slant.
        internal bool italic_reliable = false;

        internal bool bold = false;
        internal bool italic = false;
    }

    // fontstyle.cpp: RowStyle (anonymous namespace). Text size and stroke width of the words of one text line, which are
    // the elements from begin to end - 1 of the words.
    private sealed class RowStyle
    {
        internal int begin = 0;
        internal int end = 0;

        // The x-height from the layout analysis, corrected with the recognized words.
        internal float x_height = 0.0f;

        // Stroke width of the regular words in pixels.
        internal float stroke = 0.0f;

        // Number of words which were used for the stroke width.
        internal int num_words = 0;

        // Height of the tall words above the baseline in pixels.
        internal float height = 0.0f;
    }

    // fontstyle.cpp: NamelessFont. The table of fonts without a name: the entries have the font id -1.
    private static readonly FontInfo[] nameless_fonts = MakeNamelessFonts();

    private static FontInfo[] MakeNamelessFonts()
    {
        var table = new FontInfo[4];
        for (int i = 0; i < table.Length; ++i)
        {
            table[i] = new FontInfo();
            // The properties are those of FontInfo: 1 = italic, 2 = bold.
            table[i].properties = (uint)i;
            table[i].universal_id = -1;
        }
        return table;
    }

    // fontstyle.cpp: MeasureTextShape.
    // Measures the shape of the text in the given image, which must have a depth of 1 bit. The set pixels are the text.
    // Returns false and leaves the shape untouched if the image is not usable or contains no text.
    internal static bool MeasureTextShape(Image? pix, TextShape shape)
    {
        Pix? image = pix?.Pix;
        if (image == null || image.Depth != 1)
        {
            return false;
        }
        int width = image.Width;
        int height = image.Height;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        // Collect the runs of text pixels and count them by their length. A run which touches no text in the row above
        // or below it is a speck of noise. Many of those would hide the strokes of the text, so they are left out.
        var runs = new List<PixelRun>();
        var specks = new List<PixelRun>();
        uint[] data = image.Data;
        int wpl = image.Wpl;
        for (int y = 0; y < height; ++y)
        {
            int line = y * wpl;
            int above = y > 0 ? line - wpl : -1;
            int below = y + 1 < height ? line + wpl : -1;
            int start = -1;
            bool connected = false;
            for (int x = 0; x <= width; ++x)
            {
                bool text = x < width && ArrayAccess.GetDataBit(data.AsSpan(line), x) != 0;
                if (text)
                {
                    if (start < 0)
                    {
                        start = x;
                        connected = false;
                    }
                    connected = connected || (above >= 0 && ArrayAccess.GetDataBit(data.AsSpan(above), x) != 0) ||
                                (below >= 0 && ArrayAccess.GetDataBit(data.AsSpan(below), x) != 0);
                }
                else if (start >= 0)
                {
                    (connected ? runs : specks).Add(new PixelRun(y, start, x));
                    start = -1;
                }
            }
        }
        if (runs.Count == 0)
        {
            // The text has no stroke which is higher than a pixel.
            runs = specks;
        }
        if (runs.Count == 0)
        {
            return false;
        }
        var num_runs = new int[width + 1];
        foreach (PixelRun run in runs)
        {
            ++num_runs[run.end - run.start];
        }

        // Most runs cross a single stroke, so the median of their lengths is the stroke width. The runs of the length l
        // count as spread evenly from l - 0.5 to l + 0.5, which gives a median between the integer lengths.
        double half = 0.5 * runs.Count;
        double shorter = 0.0;
        int length = 1;
        while (shorter + num_runs[length] < half)
        {
            shorter += num_runs[length++];
        }
        shape.stroke_width = length - 0.5f + (float)((half - shorter) / num_runs[length]);

        // Shear the text by a slant and add up the pixels in each column. The sum of the squares of the column sums has
        // a maximum where strokes are vertical. The rows are shifted in steps of 1 / kSubPixels pixel, because whole
        // pixels cannot show a slant of less than one pixel over the height of a stroke.
        float y_center = 0.5f * (height - 1);
        float max_slant = Math.Max(kSlantStep - kMinTextSlant, kMaxTextSlant + kSlantStep);
        int pad = (int)MathF.Ceiling(max_slant * y_center) + 1;
        // The columns hold the differences between neighbouring column sums.
        var columns = new int[kSubPixels * (width + 2 * pad) + 1];
        double score_of(float slant)
        {
            Array.Clear(columns, 0, columns.Length);
            int y = -1;
            int offset = 0;
            foreach (PixelRun run in runs)
            {
                if (run.y != y)
                {
                    y = run.y;
                    offset = (int)MathF.Round(kSubPixels * (pad + slant * (y - y_center)), MidpointRounding.AwayFromZero);
                }
                ++columns[kSubPixels * run.start + offset];
                --columns[kSubPixels * run.end + offset];
            }
            double score = 0.0;
            int sum = 0;
            foreach (int delta in columns)
            {
                sum += delta;
                score += (double)sum * sum;
            }
            return score;
        }
        float first_slant = kMinTextSlant - kSlantStep;
        var scores = new double[kNumSlants];
        for (int i = 0; i < kNumSlants; ++i)
        {
            scores[i] = score_of(first_slant + i * kSlantStep);
        }
        // The text has a slant if the best score is in the range of upright and italic text. If it is at one of the two
        // slants outside the range, the strongest strokes are diagonal ones.
        int best = 0;
        for (int i = 1; i < kNumSlants; ++i)
        {
            if (scores[best] < scores[i])
            {
                best = i;
            }
        }
        shape.has_slant = best > 0 && best + 1 < kNumSlants;
        shape.slant = 0.0f;
        if (shape.has_slant)
        {
            // Refine the maximum: test the slants half a step away from it, and fit a parabola to the best of the three
            // and its two neighbours.
            float half_step = 0.5f * kSlantStep;
            float slant = first_slant + best * kSlantStep;
            double below = score_of(slant - half_step);
            double peak = scores[best];
            double above = score_of(slant + half_step);
            if (below > peak && below >= above)
            {
                slant -= half_step;
                above = peak;
                peak = below;
                below = scores[best - 1];
            }
            else if (above > peak)
            {
                slant += half_step;
                below = peak;
                peak = above;
                above = scores[best + 1];
            }
            double curvature = below - 2.0 * peak + above;
            if (curvature < 0.0)
            {
                slant += (float)(half_step * 0.5 * (below - above) / curvature);
            }
            shape.slant = slant;
        }
        return true;
    }

    // fontstyle.cpp: NamelessFont.
    // Returns the entry of a table of fonts without a name for the given style. The entries have the font id -1. They
    // are used for words which get their font attributes from an estimation instead of from a font classifier.
    internal static FontInfo NamelessFont(bool bold, bool italic)
    {
        return nameless_fonts[(italic ? 1 : 0) | (bold ? 2 : 0)];
    }

    // fontstyle.cpp: Median.
    // Returns the median of the values, or the upper one of the two medians. Changes the order of the values, which must
    // not be empty.
    private static float Median(List<float> values)
    {
        int median = values.Count / 2;
        StdAlgorithms.NthElement(CollectionsMarshal.AsSpan(values), median);
        return values[median];
    }

    // std::upper_bound on a sorted list: the index of the first element which is greater than the value.
    private static int UpperBound(List<float> values, float value)
    {
        int first = 0;
        int count = values.Count;
        while (count > 0)
        {
            int step = count / 2;
            int middle = first + step;
            if (!(value < values[middle]))
            {
                first = middle + 1;
                count -= step + 1;
            }
            else
            {
                count = step;
            }
        }
        return first;
    }

    // fontstyle.cpp: MeasureRow.
    // Returns the text size and the regular stroke width of the text line with the given words. The strokes are the
    // stroke widths of all words.
    //
    // The x-height of the layout analysis is sometimes the height of the capital letters, mainly in lines with capital
    // letters which have accents. The recognized text shows that: a word with lowercase letters is at least as high as
    // the x-height, and a word of capital letters is higher. If words are too low for the x-height of the line, their
    // height replaces it.
    private static RowStyle MeasureRow(List<WordStrokes> words, List<float> strokes, int begin, int end)
    {
        var row = new RowStyle();
        row.begin = begin;
        row.end = end;
        row.x_height = words[begin].x_height;
        var x_heights = new List<float>();
        var row_strokes = new List<float>();
        // Heights of the words with letters of a known height, of the words with enough text, and of all words.
        var letter_heights = new List<float>();
        var reliable_heights = new List<float>();
        var heights = new List<float>();
        for (int i = begin; i < end; ++i)
        {
            WordStrokes word = words[i];
            heights.Add(word.height);
            if (!word.reliable)
            {
                continue;
            }
            reliable_heights.Add(word.height);
            if (word.has_lower || word.capitals_only)
            {
                letter_heights.Add(word.height);
            }
            row_strokes.Add(strokes[i]);
            float x_height = 0.0f;
            if (word.has_lower)
            {
                x_height = word.height;
            }
            else if (word.capitals_only)
            {
                x_height = kXHeightOfCapitals * word.height;
            }
            if (x_height >= kMinLowWord * row.x_height && x_height <= kMaxLowWord * row.x_height)
            {
                x_heights.Add(x_height);
            }
        }
        if (x_heights.Count != 0)
        {
            row.x_height = Median(x_heights);
        }
        if (row_strokes.Count == 0)
        {
            row_strokes.AddRange(strokes.GetRange(begin, end - begin));
        }
        StdAlgorithms.Sort(CollectionsMarshal.AsSpan(row_strokes));
        float thin = row_strokes[(int)(kThinWordsQuantile * (float)row_strokes.Count)];
        int num_thin = UpperBound(row_strokes, kThinWordsRange * thin);
        row.stroke = row_strokes[num_thin / 2];
        row.num_words = row_strokes.Count;
        // Capital letters with accents are higher than other tall letters, so prefer the words which cannot have them.
        List<float> tall = letter_heights.Count != 0
                               ? letter_heights
                               : reliable_heights.Count != 0 ? reliable_heights : heights;
        int quantile = Math.Min(tall.Count - 1, (int)(kTallWordsQuantile * (float)tall.Count));
        StdAlgorithms.NthElement(CollectionsMarshal.AsSpan(tall), quantile);
        row.height = tall[quantile];
        return row;
    }

    // fontstyle.cpp: SetWordWeights.
    // Sets the weight of the given words, which are those of one page.
    //
    // The size of the text is the x-height of the text line with two corrections. Words which are too low for the
    // x-height of their line replace it, because the layout analysis sometimes takes the height of the capital letters
    // for the x-height. And text lines whose regular words have the same stroke width and whose tall words have the
    // same height share the median of their x-heights, because they have the same font and size. The strokes of italic
    // words count as wider if the italic words of the page have thinner strokes than the upright ones.
    internal static void SetWordWeights(List<WordStrokes> words)
    {
        // The italic of some fonts has thinner strokes than the upright font, so its bold is not much heavier than
        // regular upright text. Compare italic words with the typical italic word then, by scaling their strokes.
        var upright = new List<float>();
        var italic = new List<float>();
        foreach (WordStrokes word in words)
        {
            if (word.reliable && word.x_height > 0.0f)
            {
                (word.italic ? italic : upright).Add(word.stroke / word.x_height);
            }
        }
        float italic_stroke = 1.0f;
        if (upright.Count != 0 && italic.Count >= kMinItalicWords)
        {
            italic_stroke = Math.Min(1.0f, Median(italic) / Median(upright));
        }
        var strokes = new List<float>();
        foreach (WordStrokes word in words)
        {
            strokes.Add(word.italic && italic_stroke > 0.0f ? word.stroke / italic_stroke : word.stroke);
        }

        var rows = new List<RowStyle>();
        for (int begin = 0; begin < words.Count;)
        {
            int end = begin + 1;
            while (end < words.Count && words[end].row == words[begin].row)
            {
                ++end;
            }
            rows.Add(MeasureRow(words, strokes, begin, end));
            begin = end;
        }
        // The x-height of a single text line is not exact enough, even after its correction. Lines with the same regular
        // stroke width and the same height of their words have the same font and size, so they share the median of their
        // x-heights. That leaves lines which are bold throughout as they are, because their strokes differ from those of
        // the other lines. Larger text can have the strokes of smaller bold text, but its words are higher.
        var x_heights = new List<(float first, int second)>();
        foreach (RowStyle row in rows)
        {
            x_heights.Clear();
            int num_words = 0;
            foreach (RowStyle other in rows)
            {
                if (row.stroke > 0.0f && row.height > 0.0f &&
                    MathF.Abs(other.stroke / row.stroke - 1.0f) <= kSameStrokeTolerance &&
                    MathF.Abs(other.height / row.height - 1.0f) <= kSameHeightTolerance)
                {
                    x_heights.Add((other.x_height, other.num_words));
                    num_words += other.num_words;
                }
            }
            // operator< of std::pair: the first values, and the second ones if the first are equal.
            StdAlgorithms.Sort(CollectionsMarshal.AsSpan(x_heights),
                               (a, b) => a.first < b.first || (!(b.first < a.first) && a.second < b.second));
            float x_height = row.x_height;
            int num_smaller = 0;
            foreach ((float first, int second) entry in x_heights)
            {
                num_smaller += entry.second;
                if (num_smaller > num_words / 2)
                {
                    x_height = entry.first;
                    break;
                }
            }
            for (int i = row.begin; i < row.end; ++i)
            {
                words[i].weight = x_height > 0.0f ? strokes[i] / x_height : 0.0f;
            }
        }
    }

    // fontstyle.cpp: FindUnderlinedWords.
    // Finds the underlined words of a text line in an image with a depth of 1 bit, which shows the text line, at least
    // from the top of its lowercase letters, and the space below it. The set pixels are the text.
    //
    // baseline has an entry for each column of the image: the distance of the baseline from the upper edge of the image
    // in pixels. x_height is the height of the lowercase letters in pixels. Each word is given by its first and its last
    // column. All words of the text line must be given, because a line which goes on beyond the text is a ruling, for
    // example that of a table, and not an underline. The image must therefore show some space on both sides of the text,
    // too.
    //
    // A word is underlined if a horizontal line below the baseline covers nearly all of its columns. The line follows
    // the baseline, so the text can be skewed. Returns a value for each word.
    internal static List<bool> FindUnderlinedWords(Image? pix, List<float> baseline, float x_height,
                                                   List<(int first, int second)> words)
    {
        var underlined = new List<bool>(new bool[words.Count]);
        Pix? image = pix?.Pix;
        if (image == null || image.Depth != 1 || x_height <= 0.0f || words.Count == 0)
        {
            return underlined;
        }
        int width = image.Width;
        int height = image.Height;
        if (width <= 0 || height <= 0 || baseline.Count != width)
        {
            return underlined;
        }
        // The rows of each column in which a line is searched.
        int rise = (int)MathF.Ceiling(kMaxUnderlineRise * x_height);
        int depth = (int)MathF.Ceiling(kMaxUnderlineOffset * x_height);
        int slack = (int)MathF.Ceiling(kUnderlineSlack * x_height);
        var first_rows = new int[width];
        int first_row = height;
        int last_row = -1;
        for (int x = 0; x < width; ++x)
        {
            first_rows[x] = (int)MathF.Floor(baseline[x] + 0.5f) - rise;
            first_row = Math.Min(first_row, first_rows[x] - slack);
            last_row = Math.Max(last_row, first_rows[x] + rise + depth + slack);
        }
        first_row = Math.Max(first_row, 0);
        last_row = Math.Min(last_row, height - 1);

        // Collect the long runs of pixels in these rows: for each column the number of rows in which it is part of such
        // a run, and the length of the longest of these runs. A line is followed in more rows than those in which it is
        // searched.
        int min_piece = Math.Max(2, (int)MathF.Ceiling(kMinUnderlinePiece * x_height));
        var thickness = new int[width];
        var longest = new int[width];
        var has_line = new bool[width];
        uint[] data = image.Data;
        int wpl = image.Wpl;
        for (int y = first_row; y <= last_row; ++y)
        {
            int line = y * wpl;
            int start = -1;
            for (int x = 0; x <= width; ++x)
            {
                if (x < width && ArrayAccess.GetDataBit(data.AsSpan(line), x) != 0)
                {
                    if (start < 0)
                    {
                        start = x;
                    }
                    continue;
                }
                if (start >= 0 && x - start >= min_piece)
                {
                    for (int run_x = start; run_x < x; ++run_x)
                    {
                        int offset = y - first_rows[run_x];
                        if (offset >= 0 && offset <= rise + depth)
                        {
                            ++thickness[run_x];
                        }
                        if (offset >= -slack && offset <= rise + depth + slack)
                        {
                            has_line[run_x] = true;
                            longest[run_x] = Math.Max(longest[run_x], x - start);
                        }
                    }
                }
                start = -1;
            }
        }

        // The text ends with its first and its last column which have a pixel that is not part of a line, from the top of
        // the lowercase letters to the descenders. The words alone do not tell that, because the layout analysis can add
        // the end of a ruling to a word.
        int text_left = width;
        int text_right = -1;
        foreach ((int first, int second) word in words)
        {
            text_left = Math.Min(text_left, word.first);
            text_right = Math.Max(text_right, word.second);
        }
        text_left = Math.Max(text_left, 0);
        text_right = Math.Min(text_right, width - 1);
        int text_height = (int)MathF.Ceiling(x_height) - rise;
        bool has_text(int x)
        {
            for (int y = Math.Max(first_rows[x] - text_height, 0); y < first_rows[x] + 2 * rise && y < height; ++y)
            {
                int line = y * wpl;
                if (ArrayAccess.GetDataBit(data.AsSpan(line), x) == 0)
                {
                    continue;
                }
                int start = x;
                while (start > 0 && x - start < min_piece && ArrayAccess.GetDataBit(data.AsSpan(line), start - 1) != 0)
                {
                    --start;
                }
                int end = x + 1;
                while (end < width && end - start < min_piece && ArrayAccess.GetDataBit(data.AsSpan(line), end) != 0)
                {
                    ++end;
                }
                if (end - start < min_piece)
                {
                    return true;
                }
            }
            return false;
        }
        while (text_left < text_right && !has_text(text_left))
        {
            ++text_left;
        }
        while (text_right > text_left && !has_text(text_right))
        {
            --text_right;
        }
        int max_thickness = Math.Max(2, (int)(kMaxUnderlineThickness * x_height));
        int max_gap = (int)(kMaxUnderlineGap * x_height) + 1;
        float max_overhang = kMaxUnderlineOverhang * x_height;
        for (int w = 0; w < words.Count; ++w)
        {
            int first = Math.Max(0, words[w].first);
            int last = Math.Min(width - 1, words[w].second);
            if (first > last)
            {
                continue;
            }
            int num_covered = 0;
            int num_thick = 0;
            for (int x = first; x <= last; ++x)
            {
                num_covered += thickness[x] > 0 ? 1 : 0;
                num_thick += thickness[x] > max_thickness ? 1 : 0;
            }
            // Text on a dark background has a line which is too thick.
            if (num_covered < kMinUnderlineCover * (last - first + 1) || 2 * num_thick > num_covered)
            {
                continue;
            }
            // Follow the line to both sides of the word.
            int line_left = first;
            for (int x = first - 1, gap = 0; x >= 0 && gap <= max_gap; --x)
            {
                if (has_line[x])
                {
                    line_left = x;
                    gap = 0;
                }
                else
                {
                    ++gap;
                }
            }
            int line_right = last;
            for (int x = last + 1, gap = 0; x < width && gap <= max_gap; ++x)
            {
                if (has_line[x])
                {
                    line_right = x;
                    gap = 0;
                }
                else
                {
                    ++gap;
                }
            }
            if (line_left < text_left - max_overhang || line_right > text_right + max_overhang)
            {
                continue;
            }
            int longest_run = longest[line_left];
            for (int x = line_left + 1; x <= line_right; ++x)
            {
                if (longest_run < longest[x])
                {
                    longest_run = longest[x];
                }
            }
            underlined[w] = longest_run >= kMinUnderlineRun * x_height;
        }
        return underlined;
    }

    // fontstyle.cpp: StyleFromNeighbours.
    // Returns the value which a word with too little text gets for a style attribute: the value of its reliable
    // neighbours in the same row if they agree or if there is only one, else the value from its own measurement.
    internal static bool StyleFromNeighbours(List<WordStyle> styles, int index, Func<WordStyle, bool> attribute,
                                             Func<WordStyle, bool> reliable)
    {
        WordStyle style = styles[index];
        WordStyle? prev = null;
        WordStyle? next = null;
        for (int i = index; i > 0 && styles[i - 1].row == style.row && prev == null; --i)
        {
            if (reliable(styles[i - 1]))
            {
                prev = styles[i - 1];
            }
        }
        for (int i = index + 1; i < styles.Count && styles[i].row == style.row && next == null; ++i)
        {
            if (reliable(styles[i]))
            {
                next = styles[i];
            }
        }
        if (prev != null && (next == null || attribute(prev) == attribute(next)))
        {
            return attribute(prev);
        }
        if (next != null && prev == null)
        {
            return attribute(next);
        }
        return attribute(style);
    }

    // fontstyle.cpp: QuarterTurns.
    // Returns the number of clockwise quarter turns of an image which the given rotation of a block stands for. Blocks
    // are only rotated by quarter turns, and the vector (0, 1) turns anticlockwise.
    internal static int QuarterTurns(FCOORD rotation)
    {
        if (rotation.y() < 0.0f)
        {
            return 1;
        }
        if (rotation.y() > 0.0f)
        {
            return 3;
        }
        return rotation.x() < 0.0f ? 2 : 0;
    }

    // fontstyle.cpp: HasUprightScript.
    // Returns true if the word has more characters of the scripts which keep their characters upright in vertical text
    // lines (Chinese, Japanese, Korean) than of other scripts. Characters which many scripts share do not count.
    internal static bool HasUprightScript(WERD_RES word)
    {
        UNICHARSET unicharset = word.uch_set!;
        WERD_CHOICE choice = word.best_choice!;
        int num_upright = 0;
        int num_others = 0;
        for (uint i = 0; i < choice.length(); ++i)
        {
            int script = unicharset.get_script(choice.unichar_id(i));
            if (script == unicharset.null_sid() || script == unicharset.common_sid())
            {
                continue;
            }
            if (script == unicharset.han_sid() || script == unicharset.hiragana_sid() ||
                script == unicharset.katakana_sid() || script == unicharset.hangul_sid())
            {
                ++num_upright;
            }
            else
            {
                ++num_others;
            }
        }
        return num_upright > num_others;
    }

    // fontstyle.cpp: HasLineLikeStrokes.
    // Returns true if the word has more characters of the scripts which have long horizontal strokes next to the
    // baseline than of other scripts. Those are Arabic, which joins its letters there, and Chinese, Japanese and Korean.
    // Such a stroke cannot be told from an underline.
    internal static bool HasLineLikeStrokes(WERD_RES word)
    {
        if (HasUprightScript(word))
        {
            return true;
        }
        UNICHARSET unicharset = word.uch_set!;
        WERD_CHOICE choice = word.best_choice!;
        int arabic_sid = unicharset.get_script_id_from_name("Arabic");
        if (arabic_sid == unicharset.null_sid())
        {
            return false;
        }
        int num_arabic = 0;
        int num_others = 0;
        for (uint i = 0; i < choice.length(); ++i)
        {
            int script = unicharset.get_script(choice.unichar_id(i));
            if (script == arabic_sid)
            {
                ++num_arabic;
            }
            else if (script != unicharset.null_sid() && script != unicharset.common_sid())
            {
                ++num_others;
            }
        }
        return num_arabic > num_others;
    }

    // fontstyle.cpp: MeasureTurnedText.
    // Measures the shape of the text in an image which needs the given number of clockwise quarter turns to get upright
    // characters.
    private static bool MeasureTurnedText(Pix pix, int turns, TextShape shape)
    {
        if (turns == 0)
        {
            return MeasureTextShape(new Image(pix), shape);
        }
        var upright = new Image(pix.RotateOrth(turns));
        bool measured = MeasureTextShape(upright, shape);
        upright.Destroy();
        return measured;
    }

    // fontstyle.cpp: ClipBlockImage.
    // Returns the part of the image which the given box of a block covers, turned like the block, so that the text lines
    // are horizontal. The boxes of a block refer to the block, which is rotated against the image if the page is not
    // upright or if the text lines are vertical. The box is reduced to its part in the image. Returns null if there is
    // none.
    internal static Pix? ClipBlockImage(Pix pix, FCOORD re_rotation, ref TBOX box)
    {
        var image_box = new TBOX(0, 0, unchecked((short)pix.Width), unchecked((short)pix.Height));
        TBOX image_part = box;
        image_part.rotate(re_rotation);
        image_part = image_part.intersection(image_box);
        if (image_part.null_box())
        {
            return null;
        }
        Box clip_box = Box.Create(image_part.left(), image_box.top() - image_part.top(), image_part.width(),
                                  image_part.height());
        // pixClipRectangle returns NULL when the box does not overlap the image or the result cannot be made.
        Pix? result = LeptCompat.CallOrNull(() => pix.ClipRectangle(clip_box, out _));
        int turns = (4 - QuarterTurns(re_rotation)) % 4;
        if (result != null && turns != 0)
        {
            Pix turned = result.RotateOrth(turns);
            result = turned;
        }
        image_part.rotate(new FCOORD(re_rotation.x(), -re_rotation.y()));
        box = image_part;
        return result;
    }

    // fontstyle.cpp: MarkUnderlinedWords.
    // Marks the underlined words of the page which have no font, which are those recognized by LSTM. removed_lines has
    // the pixels of the lines which the layout analysis removed from the image, or is null.
    internal static void MarkUnderlinedWords(Image pix, Image? removed_lines, PAGE_RES page_res)
    {
        var page_res_it = new PAGE_RES_IT(page_res);
        page_res_it.restart_page();
        while (page_res_it.word() != null)
        {
            // The words of the next text line.
            BLOCK? block = page_res_it.block()!.block;
            ROW? row = page_res_it.row()!.row;
            var row_words = new List<WERD_RES>();
            do
            {
                row_words.Add(page_res_it.word()!);
                page_res_it.forward();
            } while (page_res_it.word() != null && page_res_it.row()!.row == row);
            if (block == null || row == null || row.x_height() <= 0.0f)
            {
                continue;
            }
            float x_height = row.x_height();
            var text_box = new TBOX();
            bool has_candidate = false;
            foreach (WERD_RES word in row_words)
            {
                if (word.word != null)
                {
                    text_box = text_box + word.word.bounding_box();
                    has_candidate = has_candidate || (word.fontinfo == null && word.best_choice != null);
                }
            }
            if (!has_candidate || text_box.null_box())
            {
                continue;
            }
            // The image of the text line from the top of its lowercase letters to the space below the baseline, with a
            // margin on both sides.
            int margin = (int)MathF.Ceiling(kUnderlineMargin * x_height);
            int left = text_box.left() - margin;
            int right = text_box.right() + margin;
            float lowest = row.base_line(left);
            float highest = lowest;
            foreach (int x in new[] { (left + right) / 2, right })
            {
                lowest = Math.Min(lowest, row.base_line(x));
                highest = Math.Max(highest, row.base_line(x));
            }
            int depth = (int)MathF.Ceiling((kMaxUnderlineOffset + kUnderlineSlack) * x_height) + 2;
            // The lowercase letters show where the text ends.
            int rise = (int)MathF.Ceiling(x_height) + 2;
            var box = new TBOX(unchecked((short)left), unchecked((short)((int)MathF.Floor(lowest) - depth)),
                               unchecked((short)right), unchecked((short)((int)MathF.Ceiling(highest) + rise)));
            TBOX lines_box = box;
            Pix? row_pix = ClipBlockImage(pix.Pix!, block.re_rotation(), ref box);
            if (row_pix == null)
            {
                continue;
            }
            if (removed_lines != null)
            {
                Pix? row_lines = ClipBlockImage(removed_lines.Pix!, block.re_rotation(), ref lines_box);
                if (row_lines != null)
                {
                    Pix.Or(row_pix, row_pix, row_lines);
                }
            }
            var baseline = new List<float>(box.width());
            for (int x = 0; x < box.width(); ++x)
            {
                baseline.Add(box.top() - row.base_line(box.left() + x + 0.5f));
            }
            var columns = new List<(int first, int second)>();
            foreach (WERD_RES word in row_words)
            {
                if (word.word != null)
                {
                    TBOX word_box = word.word.bounding_box();
                    columns.Add((word_box.left() - box.left(), word_box.right() - 1 - box.left()));
                }
            }
            List<bool> underlined = FindUnderlinedWords(new Image(row_pix), baseline, x_height, columns);
            int index = 0;
            foreach (WERD_RES word in row_words)
            {
                if (word.word == null)
                {
                    continue;
                }
                bool has_line = underlined[index++];
                if (word.fontinfo != null || word.best_choice == null)
                {
                    continue;
                }
                // A word needs a letter or a digit. A line below a dash or below nothing is a line of its own. And the
                // line must not be a stroke of the word.
                bool has_text = false;
                WERD_CHOICE choice = word.best_choice;
                for (uint i = 0; i < choice.length(); ++i)
                {
                    int id = choice.unichar_id(i);
                    has_text = has_text || word.uch_set!.get_isalpha(id) || word.uch_set.get_isdigit(id);
                }
                word.underlined = has_line && has_text && !HasLineLikeStrokes(word);
            }
        }
    }

    // fontstyle.cpp: Tesseract::font_style_pass (the part that does not use the members of the Tesseract class).
    // The word measurements of one word: the box of the word in the image of its block and the shape of its text.
    // Returns false if the word is skipped.
    internal static bool MeasureWord(Image pix, WERD_RES word, BLOCK block, ROW row, out TBOX box, out TextShape shape,
                                     out Pix? word_pix)
    {
        shape = new TextShape();
        word_pix = null;
        // Vertical lines of a rotated page have upright characters in the block. Those of Chinese, Japanese and Korean
        // text are turned in the block, and the rotation for the classifier makes them upright. The block is the same
        // for both, so the script of the word decides.
        int upright_turns = HasUprightScript(word) ? QuarterTurns(block.classify_rotation()) : 0;
        // The image of the word as it is in the block, with a horizontal text line. From here on the box is the part of
        // the word in the image.
        box = word.word!.bounding_box();
        word_pix = ClipBlockImage(pix.Pix!, block.re_rotation(), ref box);
        if (word_pix == null)
        {
            return false;
        }
        // Invert white text on black. Such text has more set pixels than others, but so can heavy bold text. The upper
        // and lower edge of the box are above and below the text, so they must show the background, too.
        int num_set = word_pix.CountPixels(null);
        int num_top = word_pix.CountPixelsInRow(0, null);
        int num_bottom = word_pix.CountPixelsInRow(box.height() - 1, null);
        if (2 * (long)num_set > (long)box.width() * box.height() && num_top + num_bottom > box.width())
        {
            Pix.Invert(word_pix, word_pix);
        }
        if (!MeasureTurnedText(word_pix, upright_turns, shape))
        {
            word_pix = null;
            return false;
        }
        // Measure the slant again without the letters which have diagonal strokes.
        WERD_CHOICE choice = word.best_choice!;
        if (word.box_word != null && word.box_word.length() == choice.length())
        {
            bool erased = false;
            for (uint i = 0; i < choice.length(); ++i)
            {
                byte[] unichar = word.uch_set!.id_to_unichar(choice.unichar_id(i));
                if (unichar.Length == 0 || unichar[0] == 0 || Array.IndexOf(kDiagonalLetters, unichar[0]) < 0)
                {
                    continue;
                }
                TBOX letter_box = word.box_word.BlobBox(i).intersection(box);
                if (letter_box.null_box())
                {
                    continue;
                }
                Box letter = Box.Create(letter_box.left() - box.left(), 0, letter_box.width(), box.height());
                word_pix.ClearInRect(letter);
                erased = true;
            }
            if (erased)
            {
                var stem_shape = new TextShape();
                shape.has_slant = MeasureTurnedText(word_pix, upright_turns, stem_shape) && stem_shape.has_slant;
                shape.slant = stem_shape.slant;
            }
        }
        return true;
    }
}

internal sealed partial class Tesseract
{
    // tesseractclass.h: Tesseract::pix_removed_lines_. The lines which the layout analysis removed from pix_binary_,
    // for the underlined words. Set by SetupPageSegAndDetectOrientation when lstm_font_attributes is true.
    internal Image? pix_removed_lines_;

    // fontstyle.cpp: Tesseract::font_style_pass.
    // Estimate bold, italic and underlined for the words which have no font, which are those recognized by LSTM, from
    // the binary image.
    internal void font_style_pass(PAGE_RES page_res)
    {
        Image? pix = pix_binary();
        if (pix == null)
        {
            return;
        }
        // This needs the words without the fonts which they get below.
        FontStyle.MarkUnderlinedWords(pix, pix_removed_lines_, page_res);
        var styles = new List<FontStyle.WordStyle>();
        // The measurements for bold of the same words.
        var strokes = new List<WordStrokes>();
        var page_res_it = new PAGE_RES_IT(page_res);
        for (page_res_it.restart_page(); page_res_it.word() != null; page_res_it.forward())
        {
            WERD_RES word = page_res_it.word()!;
            if (word.fontinfo != null || word.best_choice == null || word.word == null)
            {
                continue;
            }
            BLOCK? block = page_res_it.block()!.block;
            ROW? row = page_res_it.row()!.row;
            if (block == null || row == null || row.x_height() <= 0.0f)
            {
                continue;
            }
            if (!FontStyle.MeasureWord(pix, word, block, row, out TBOX box, out TextShape shape, out Pix? word_pix))
            {
                continue;
            }
            WERD_CHOICE choice = word.best_choice;
            var style = new FontStyle.WordStyle();
            style.word = word;
            style.row = row;
            // Upright text on a baseline with the gradient g has the slant -g.
            float gradient = box.width() > 0
                                 ? (row.base_line(box.right()) - row.base_line(box.left())) / box.width()
                                 : 0.0f;
            style.slant = shape.slant + gradient;
            var word_strokes = new WordStrokes();
            word_strokes.x_height = row.x_height();
            word_strokes.stroke = shape.stroke_width;
            word_strokes.height = box.top() - row.base_line(0.5f * (box.left() + box.right()));
            int num_letters = 0;
            bool has_upper = false;
            bool ascii = true;
            for (uint i = 0; i < choice.length(); ++i)
            {
                int id = choice.unichar_id(i);
                if (word.uch_set!.get_isalpha(id) || word.uch_set.get_isdigit(id))
                {
                    ++num_letters;
                }
                word_strokes.has_lower = word_strokes.has_lower || word.uch_set.get_islower(id);
                has_upper = has_upper || word.uch_set.get_isupper(id);
                foreach (byte unichar_byte in word.uch_set.id_to_unichar(id))
                {
                    if (unichar_byte == 0)
                    {
                        break;
                    }
                    ascii = ascii && unichar_byte < 0x80;
                }
            }
            // Such a word has no accents, so it is as high as a capital letter.
            word_strokes.capitals_only = has_upper && !word_strokes.has_lower && ascii;
            style.bold_reliable = num_letters >= FontStyle.kMinStyleLetters;
            style.italic_reliable = style.bold_reliable && shape.has_slant;
            style.italic = shape.has_slant && style.slant >= FontStyle.kItalicSlant;
            word_strokes.reliable = style.bold_reliable;
            word_strokes.italic = style.italic;
            // The words of a text line follow each other.
            word_strokes.row = styles.Count == 0 ? 0 : strokes[strokes.Count - 1].row +
                                                          (styles[styles.Count - 1].row != row ? 1 : 0);
            styles.Add(style);
            strokes.Add(word_strokes);
        }
        if (styles.Count == 0)
        {
            return;
        }

        // The weight of the typical word of the page is the reference for bold.
        FontStyle.SetWordWeights(strokes);
        for (int i = 0; i < styles.Count; ++i)
        {
            styles[i].weight = strokes[i].weight;
        }
        var weights = new List<float>();
        foreach (FontStyle.WordStyle style in styles)
        {
            if (style.bold_reliable)
            {
                weights.Add(style.weight);
            }
        }
        if (weights.Count == 0)
        {
            foreach (FontStyle.WordStyle style in styles)
            {
                weights.Add(style.weight);
            }
        }
        int median = weights.Count / 2;
        StdAlgorithms.NthElement(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(weights), median);
        float bold_weight = FontStyle.kBoldFactor * weights[median];

        foreach (FontStyle.WordStyle style in styles)
        {
            style.bold = style.weight >= bold_weight;
        }
        for (int i = 0; i < styles.Count; ++i)
        {
            FontStyle.WordStyle style = styles[i];
            bool bold = style.bold;
            bool italic = style.italic;
            if (!style.bold_reliable)
            {
                bold = FontStyle.StyleFromNeighbours(styles, i, s => s.bold, s => s.bold_reliable);
            }
            if (!style.italic_reliable)
            {
                italic = FontStyle.StyleFromNeighbours(styles, i, s => s.italic, s => s.italic_reliable);
            }
            style.word!.fontinfo = FontStyle.NamelessFont(bold, italic);
            style.word.fontinfo_id_count = 1;
        }
    }
}
