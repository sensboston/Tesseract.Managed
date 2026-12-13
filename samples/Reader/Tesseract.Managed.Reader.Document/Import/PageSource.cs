using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Leptonica;

namespace Tesseract.Managed.Reader.Import;

/// <summary>Opens what the user picked: a PDF, a DjVu file, a folder of images or some image files.</summary>
public static class PageSources
{
    /// <summary>The image formats that are read from files.</summary>
    public static readonly string[] ImageExtensions =
        { ".png", ".jpg", ".jpeg", ".tif", ".tiff", ".bmp", ".gif", ".webp", ".jp2", ".pnm", ".pgm", ".ppm", ".pbm" };

    /// <summary>Opens the paths: one PDF, one DjVu file, one folder, or any number of image files.</summary>
    public static IPageSource Open(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            throw new ImportException("Nothing to open.");
        }
        if (paths.Count == 1)
        {
            string path = paths[0];
            if (Directory.Exists(path))
            {
                List<string> files = Directory.EnumerateFiles(path).Where(IsImage).ToList();
                if (files.Count == 0)
                {
                    throw new ImportException($"The folder {path} has no images (png, jpg, tif, bmp ...).");
                }
                return new ImageFilesSource(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), files);
            }
            if (!File.Exists(path))
            {
                throw new ImportException($"{path} does not exist.");
            }
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".pdf")
            {
                return new PdfSource(path);
            }
            if (ext is ".djvu" or ".djv")
            {
                return DjvuSource.Open(path);
            }
        }
        List<string> images = paths.Where(File.Exists).Where(IsImage).ToList();
        if (images.Count == 0)
        {
            throw new ImportException("These files are not images, PDF or DjVu documents.");
        }
        string name = images.Count == 1 ? Path.GetFileNameWithoutExtension(images[0])
                                        : Path.GetFileName(Path.GetDirectoryName(images[0])) ?? "Book";
        return new ImageFilesSource(name, images);
    }

    private static bool IsImage(string path)
    {
        return ImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>Image files, one page per file, in natural order (page2 before page10).</summary>
public sealed class ImageFilesSource : IPageSource
{
    private readonly List<string> files_;

    public ImageFilesSource(string name, IEnumerable<string> files)
    {
        Name = name;
        files_ = files.Order(NaturalComparer.Instance).ToList();
    }

    public string Name { get; }

    public string Description => files_.Count == 1 ? "Image" : $"{files_.Count} images";

    public int PageCount => files_.Count;

    public Pix GetPage(int index)
    {
        try
        {
            return Pix.Read(files_[index]);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw new ImportException($"Cannot read {Path.GetFileName(files_[index])}: {e.Message}", e);
        }
    }

    public void Dispose()
    {
    }
}

/// <summary>
/// Compares file names the way a person sorts them: digit runs are compared as numbers, the rest ignoring case.
/// </summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }
        if (x == null)
        {
            return -1;
        }
        if (y == null)
        {
            return 1;
        }
        int i = 0;
        int j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
            {
                int si = i;
                int sj = j;
                while (i < x.Length && char.IsDigit(x[i]))
                {
                    i++;
                }
                while (j < y.Length && char.IsDigit(y[j]))
                {
                    j++;
                }
                // Skip leading zeros, then the longer number is the larger one; equal lengths compare as text.
                ReadOnlySpan<char> a = x.AsSpan(si, i - si).TrimStart('0');
                ReadOnlySpan<char> b = y.AsSpan(sj, j - sj).TrimStart('0');
                if (a.Length != b.Length)
                {
                    return a.Length < b.Length ? -1 : 1;
                }
                int c = a.CompareTo(b, StringComparison.Ordinal);
                if (c != 0)
                {
                    return c;
                }
            }
            else
            {
                int c = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
                if (c != 0)
                {
                    return c;
                }
                i++;
                j++;
            }
        }
        return (x.Length - i).CompareTo(y.Length - j);
    }
}
