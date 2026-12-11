// Tables by word clustering: the words of a table block become rows (words on one baseline band) and cells (words that are
// close together), and the cells become columns by the vertical gutters that most rows leave empty.
using System;
using System.Collections.Generic;
using System.Linq;

namespace Tesseract.Managed.Reader.Document;

internal static class TableBuilder
{
    private sealed class Cell
    {
        internal int Left;
        internal int Right;
        internal readonly List<OcrWord> Words = new List<OcrWord>();
        internal string Text => string.Join(" ", Words.Select(w => w.Text));
    }

    /// <summary>Clusters the words of a table block into rows of cell texts; null when the words do not form a grid.</summary>
    internal static IReadOnlyList<IReadOnlyList<string>>? TryBuild(IReadOnlyList<OcrWord> allWords)
    {
        var words = allWords.Where(w => w.Text.Trim().Length > 0 && w.Bounds.Width > 0 && w.Bounds.Height > 0).ToList();
        if (words.Count < 4)
        {
            return null;
        }
        double wordHeight = TextUtil.Median(words.Select(w => (double)w.Bounds.Height).ToList());

        // Rows: sort by the vertical center, a word joins the last row when its center is near the center of the row.
        words.Sort((a, b) => (a.Bounds.Top + a.Bounds.Bottom).CompareTo(b.Bounds.Top + b.Bounds.Bottom));
        var rows = new List<List<OcrWord>>();
        var rowCenters = new List<double>();
        foreach (OcrWord word in words)
        {
            double center = (word.Bounds.Top + word.Bounds.Bottom) / 2.0;
            if (rows.Count > 0 && Math.Abs(center - rowCenters[rows.Count - 1]) < 0.6 * wordHeight)
            {
                List<OcrWord> row = rows[rows.Count - 1];
                rowCenters[rows.Count - 1] = (rowCenters[rows.Count - 1] * row.Count + center) / (row.Count + 1);
                row.Add(word);
            }
            else
            {
                rows.Add(new List<OcrWord> { word });
                rowCenters.Add(center);
            }
        }
        if (rows.Count < 2)
        {
            return null;
        }

        // Cells: words of a row that are closer than about one word height belong together.
        double cellGap = 1.0 * wordHeight;
        var cellRows = new List<List<Cell>>();
        foreach (List<OcrWord> row in rows)
        {
            row.Sort((a, b) => a.Bounds.Left.CompareTo(b.Bounds.Left));
            var cells = new List<Cell>();
            Cell? current = null;
            foreach (OcrWord word in row)
            {
                if (current != null && word.Bounds.Left - current.Right <= cellGap)
                {
                    current.Words.Add(word);
                    current.Right = Math.Max(current.Right, word.Bounds.Right);
                }
                else
                {
                    current = new Cell { Left = word.Bounds.Left, Right = word.Bounds.Right };
                    current.Words.Add(word);
                    cells.Add(current);
                }
            }
            cellRows.Add(cells);
        }

        // Columns: the x ranges that are covered by cells of more than a few rows, separated by gutters.
        int xMin = cellRows.SelectMany(r => r).Min(c => c.Left);
        int xMax = cellRows.SelectMany(r => r).Max(c => c.Right);
        int[] coverage = new int[xMax - xMin + 2];
        foreach (List<Cell> cells in cellRows)
        {
            foreach (Cell cell in cells)
            {
                for (int x = cell.Left; x < cell.Right; x++)
                {
                    coverage[x - xMin]++;
                }
            }
        }
        int tolerated = (int)Math.Floor(0.15 * rows.Count);
        int minGutter = Math.Max(4, (int)(0.6 * wordHeight));
        var columns = new List<(int Left, int Right)>();
        int start = -1;
        int gutter = 0;
        for (int x = 0; x < coverage.Length; x++)
        {
            bool covered = coverage[x] > tolerated;
            if (covered)
            {
                if (start < 0)
                {
                    start = x;
                }
                else if (gutter >= minGutter)
                {
                    columns.Add((start, x - gutter));
                    start = x;
                }
                gutter = 0;
            }
            else if (start >= 0)
            {
                gutter++;
            }
        }
        if (start >= 0)
        {
            columns.Add((start, coverage.Length - 1 - gutter));
        }
        if (columns.Count < 2)
        {
            return null;
        }

        var result = new List<IReadOnlyList<string>>();
        int rowsWithManyCells = 0;
        foreach (List<Cell> cells in cellRows)
        {
            string[] texts = new string[columns.Count];
            for (int c = 0; c < texts.Length; c++)
            {
                texts[c] = string.Empty;
            }
            foreach (Cell cell in cells)
            {
                int column = ColumnOf(columns, cell.Left - xMin, cell.Right - xMin);
                texts[column] = texts[column].Length == 0 ? cell.Text : texts[column] + " " + cell.Text;
            }
            if (texts.Count(t => t.Length > 0) >= 2)
            {
                rowsWithManyCells++;
            }
            result.Add(texts);
        }
        if (rowsWithManyCells < 0.6 * rows.Count)
        {
            return null;
        }
        return result;
    }

    // The column with the largest overlap with the cell; the nearest one when the cell lies in a gutter.
    private static int ColumnOf(List<(int Left, int Right)> columns, int left, int right)
    {
        int best = 0;
        int bestOverlap = int.MinValue;
        for (int i = 0; i < columns.Count; i++)
        {
            int overlap = Math.Min(right, columns[i].Right) - Math.Max(left, columns[i].Left);
            if (overlap > bestOverlap)
            {
                bestOverlap = overlap;
                best = i;
            }
        }
        return best;
    }
}
