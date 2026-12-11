using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;

namespace Tesseract.Managed.Reader.Import;

/// <summary>
/// Files of the user as paths, the way the page sources and the exporters work. On the desktop they are the files themselves.
/// In the browser a picked file has no path: it is copied into the memory file system of the page first, and an export is
/// written to a temporary file there and then copied into the file the user chose.
/// </summary>
public static class LocalFiles
{
    // The copies of the opened files (browser only). Each Open replaces the copies of the previous one.
    private static readonly string Copies = Path.Combine(Path.GetTempPath(), "reader-open");

    /// <summary>The paths of the picked or dropped files and folders.</summary>
    public static async Task<List<string>> PathsAsync(IEnumerable<IStorageItem> items)
    {
        var paths = new List<string>();
        bool cleared = false;
        foreach (IStorageItem item in items)
        {
            string? local = item.TryGetLocalPath();
            if (local != null)
            {
                paths.Add(local);
                continue;
            }
            if (!cleared)
            {
                if (Directory.Exists(Copies))
                {
                    Directory.Delete(Copies, true);
                }
                cleared = true;
            }
            if (item is IStorageFile file)
            {
                paths.Add(await CopyAsync(file, Copies));
            }
            else if (item is IStorageFolder folder)
            {
                string dir = Path.Combine(Copies, Safe(folder.Name));
                await foreach (IStorageItem child in folder.GetItemsAsync())
                {
                    if (child is IStorageFile childFile)
                    {
                        await CopyAsync(childFile, dir);
                    }
                }
                paths.Add(dir);
            }
        }
        return paths;
    }

    /// <summary>Where to write an export for the chosen file: its own path, or a temporary file (browser).</summary>
    public static string TargetPath(IStorageFile file)
    {
        return file.TryGetLocalPath() ?? Path.Combine(Path.GetTempPath(), "reader-export-" + Safe(file.Name));
    }

    /// <summary>After the export: copies a temporary file into the chosen one (browser) and deletes it.</summary>
    public static async Task DeliverAsync(IStorageFile file, string path)
    {
        if (file.TryGetLocalPath() != null)
        {
            return;
        }
        await using (Stream target = await file.OpenWriteAsync())
        await using (Stream source = File.OpenRead(path))
        {
            await source.CopyToAsync(target);
        }
        File.Delete(path);
    }

    private static async Task<string> CopyAsync(IStorageFile file, string dir)
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, Safe(file.Name));
        await using Stream source = await file.OpenReadAsync();
        await using Stream target = File.Create(path);
        await source.CopyToAsync(target);
        return path;
    }

    private static string Safe(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '_');
        }
        return name.Length == 0 ? "file" : name;
    }
}
