// Not in upstream (OcrOptions.ColumnReadingOrder): puts the text blocks of a page of two columns in the order of reading,
// down the left column and then down the right one, within the bands of the page that full-width blocks (headings) and
// the running head and foot divide it into. Tesseract orders the blocks by the sets of columns that the layout found;
// next to a picture that spans both columns this put the top of the right column before the narrow part of the left one.
// Pages where no gap between two columns of text is found are left as they are.
using System;
using System.Collections.Generic;
using System.Linq;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

namespace Tesseract.CCMain;

internal static class ColumnOrder
{
    // A block of words: its box (y grows downwards here) and the boxes of its lines.
    internal sealed class TextBlock
    {
        internal BLOCK_RES? Block;
        internal int Left = int.MaxValue;
        internal int Right = int.MinValue;
        internal int Top = int.MaxValue;
        internal int Bottom = int.MinValue;
        internal readonly Dictionary<object, (int Left, int Right)> Lines = new();

        internal int MiddleX => (Left + Right) / 2;
        internal int MiddleY => (Top + Bottom) / 2;
        internal bool Overlaps(TextBlock other) => !(other.Bottom <= Top || other.Top >= Bottom);
    }

    // A block of this many lines or more is the body of a column.
    private const int BodyLines = 3;

    internal static void Apply(PAGE_RES pageRes)
    {
        var blocks = new Dictionary<BLOCK_RES, TextBlock>();
        var it = new PAGE_RES_IT(pageRes);
        for (it.restart_page(); it.word() != null; it.forward())
        {
            BLOCK_RES block = it.block()!;
            if (!blocks.TryGetValue(block, out TextBlock? text))
            {
                text = new TextBlock { Block = block };
                blocks[block] = text;
            }
            TBOX box = it.word()!.word!.bounding_box();
            text.Left = Math.Min(text.Left, box.left());
            text.Right = Math.Max(text.Right, box.right());
            text.Top = Math.Min(text.Top, -box.top());
            text.Bottom = Math.Max(text.Bottom, -box.bottom());
            ROW_RES row = it.row()!;
            (int l, int r) = text.Lines.GetValueOrDefault(row, (int.MaxValue, int.MinValue));
            text.Lines[row] = (Math.Min(l, box.left()), Math.Max(r, box.right()));
        }
        List<TextBlock> texts = InListOrder(pageRes).Where(blocks.ContainsKey).Select(b => blocks[b]).ToList();
        if (OrderIfColumns(texts) is not List<TextBlock> ordered || ordered.SequenceEqual(texts))
        {
            return;
        }
        // The text blocks take the places of the text blocks in the new order; the others (pictures, rules, empty
        // blocks) keep theirs.
        var queue = new Queue<BLOCK_RES>(ordered.Select(t => t.Block!));
        List<BLOCK_RES> all = InListOrder(pageRes);
        var list = new IntrusiveForwardList<BLOCK_RES>.Iterator(pageRes.block_res_list);
        for (list.MarkCyclePt(); !list.CycledList(); list.Forward())
        {
            list.Extract();
        }
        foreach (BLOCK_RES block in all)
        {
            list.AddToEnd(blocks.ContainsKey(block) ? queue.Dequeue() : block);
        }
    }

    // The blocks in the order of reading, or null when the page has no two columns.
    internal static List<TextBlock>? OrderIfColumns(List<TextBlock> texts)
    {
        if (texts.Count < 2 || FindSplit(texts) is not int split)
        {
            return null;
        }
        return Order(texts, split);
    }

    private static List<BLOCK_RES> InListOrder(PAGE_RES pageRes)
    {
        var result = new List<BLOCK_RES>();
        var list = new IntrusiveForwardList<BLOCK_RES>.Iterator(pageRes.block_res_list);
        for (list.MarkCyclePt(); !list.CycledList(); list.Forward())
        {
            result.Add(list.Data());
        }
        return result;
    }

    // The x of the middle of the widest gap that no line of a column body crosses, in the middle 40% of the text, if
    // both sides have at least BodyLines lines. Lines wider than 60% of the text (full-width lines) are not counted.
    private static int? FindSplit(List<TextBlock> texts)
    {
        int x0 = texts.Min(t => t.Left);
        int width = texts.Max(t => t.Right) - x0;
        if (width <= 0)
        {
            return null;
        }
        var covered = new int[width + 1];
        foreach (TextBlock text in texts.Where(t => t.Lines.Count >= BodyLines))
        {
            foreach ((int left, int right) in text.Lines.Values)
            {
                if (right - left > 0.6 * width)
                {
                    continue;
                }
                for (int x = Math.Max(0, left - x0); x <= Math.Min(width, right - x0); x++)
                {
                    covered[x]++;
                }
            }
        }
        int minRun = Math.Max(10, width / 100);
        int run = 0;
        int bestRun = 0;
        int bestX = 0;
        for (int x = (int)(0.3 * width); x <= (int)(0.7 * width); x++)
        {
            run = covered[x] == 0 ? run + 1 : 0;
            if (run >= minRun && run > bestRun)
            {
                bestRun = run;
                bestX = x - run / 2;
            }
        }
        if (bestRun == 0)
        {
            return null;
        }
        int split = x0 + bestX;
        int leftLines = texts.Where(t => t.Right <= split).Sum(t => t.Lines.Count);
        int rightLines = texts.Where(t => t.Left >= split).Sum(t => t.Lines.Count);
        return leftLines >= BodyLines && rightLines >= BodyLines ? split : null;
    }

    // The block reaches into both columns by more than a tenth of its width (a stray mark at the end of a line of the
    // left column does not make it a heading).
    private static bool Crosses(TextBlock t, int split) => Math.Min(split - t.Left, t.Right - split) > (t.Right - t.Left) / 10;

    private static List<TextBlock> Order(List<TextBlock> texts, int split)
    {
        List<TextBlock> body = texts.Where(t => t.Lines.Count >= BodyLines && (t.Right <= split || t.Left >= split)).ToList();
        if (body.Count == 0)
        {
            return texts;
        }
        int top = body.Min(t => t.Top);
        int bottom = body.Max(t => t.Bottom);
        // A band break: a block above or below all the column bodies (running head, foot), or one that crosses the gap
        // between the columns where no column body is beside it (a heading).
        bool IsBreak(TextBlock t) =>
            !body.Contains(t) &&
            (t.Bottom <= top || t.Top >= bottom || (Crosses(t, split) && !body.Any(b => b.Overlaps(t))));
        List<TextBlock> breaks = texts.Where(IsBreak).OrderBy(t => t.Top).ToList();
        List<TextBlock> items = texts.Where(t => !IsBreak(t)).ToList();
        var result = new List<TextBlock>(texts.Count);
        int previous = int.MinValue;
        for (int i = 0; i <= breaks.Count; i++)
        {
            int bound = i < breaks.Count ? breaks[i].Top : int.MaxValue;
            result.AddRange(items.Where(t => previous <= t.MiddleY && t.MiddleY < bound)
                                 .OrderBy(t => t.MiddleX < split ? 0 : 1).ThenBy(t => t.Top));
            if (i < breaks.Count)
            {
                result.Add(breaks[i]);
                previous = bound;
            }
        }
        // Blocks that fell in no band (above the first break and below its top) go at their place by position.
        foreach (TextBlock t in texts.Where(t => !result.Contains(t)))
        {
            result.Add(t);
        }
        return result;
    }
}
