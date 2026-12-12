using System.Collections.Generic;

namespace Tesseract.Managed.Reader;

/// <summary>
/// The command line. A path (file or folder) is opened at the start. The other options exist for automatic checks of the app:
/// <c>--tessdata DIR</c> uses that models folder for this run, <c>--languages rus+eng</c> sets the languages,
/// <c>--recognize</c> starts the recognition at once, <c>--page N</c> shows page N (from 1) when it is done,
/// <c>--screenshot FILE.png</c> saves a picture of the window when the recognition is done (or when the book is open,
/// without --recognize), <c>--log FILE</c> writes the timings and <c>--exit</c> closes the app after that.
/// With --exit and --recognize or --export the run is a batch: no dialogs, errors to stderr, the exit code is 0 or 1.
/// </summary>
public sealed class StartupOptions
{
    public List<string> Paths { get; } = new();

    public string? TessdataDir { get; private set; }

    public string? Languages { get; private set; }

    /// <summary>Detect the language among these (a+b+c; "all" for every installed one).</summary>
    public string? AutoAmong { get; private set; }

    public bool Recognize { get; private set; }

    public int Page { get; private set; } = 1;

    public string? Screenshot { get; private set; }

    /// <summary>The tab of the phone layout for a screenshot: pages, page or text.</summary>
    public string? Tab { get; private set; }

    /// <summary>The size of the window for a screenshot, for example 400x820 for the layout of a phone; null for the usual one.</summary>
    public (int Width, int Height)? Size { get; private set; }

    public bool Exit { get; private set; }

    /// <summary>
    /// The files to export the recognized book to; the format follows the extension (.fb2, .epub, .docx, .pdf, .txt).
    /// <c>--export</c> can be given several times.
    /// </summary>
    public List<string> Exports { get; } = new();

    /// <summary>A file for the timings of the run (open, recognition, export).</summary>
    public string? Log { get; private set; }

    /// <summary>
    /// A run without a person: the app was told to recognize or export, and to exit. Errors go to stderr instead of dialogs
    /// and the exit code tells if it worked.
    /// </summary>
    public bool Batch => Exit && (Recognize || Exports.Count > 0);

    /// <summary>"settings" or "languages": the screenshot shows that window instead of the main one.</summary>
    public string? Dialog { get; private set; }

    public static StartupOptions Parse(string[] args)
    {
        var options = new StartupOptions();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--tessdata" when i + 1 < args.Length:
                    options.TessdataDir = args[++i];
                    break;
                case "--languages" when i + 1 < args.Length:
                    options.Languages = args[++i];
                    break;
                case "--auto" when i + 1 < args.Length:
                    options.AutoAmong = args[++i];
                    break;
                case "--page" when i + 1 < args.Length:
                    options.Page = int.TryParse(args[++i], out int page) ? page : 1;
                    break;
                case "--tab" when i + 1 < args.Length:
                    options.Tab = args[++i];
                    break;
                case "--size" when i + 1 < args.Length:
                    string[] size = args[++i].Split('x');
                    if (size.Length == 2 && int.TryParse(size[0], out int w) && int.TryParse(size[1], out int h))
                    {
                        options.Size = (w, h);
                    }
                    break;
                case "--screenshot" when i + 1 < args.Length:
                    options.Screenshot = args[++i];
                    break;
                case "--export" when i + 1 < args.Length:
                    options.Exports.Add(args[++i]);
                    break;
                case "--log" when i + 1 < args.Length:
                    options.Log = args[++i];
                    break;
                case "--dialog" when i + 1 < args.Length:
                    options.Dialog = args[++i];
                    break;
                case "--recognize":
                    options.Recognize = true;
                    break;
                case "--exit":
                    options.Exit = true;
                    break;
                default:
                    if (!args[i].StartsWith("--"))
                    {
                        options.Paths.Add(args[i]);
                    }
                    break;
            }
        }
        return options;
    }
}
