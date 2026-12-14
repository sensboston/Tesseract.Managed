using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Leptonica;
using Tesseract.Managed.Reader.Document;
using Tesseract.Managed.Reader.Import;
using Tesseract.Managed.Reader.Remote;
using Tesseract.Managed.Reader.Ocr;
using Tesseract.Managed.Reader.Settings;
using Tesseract.Managed.Reader.Views;

namespace Tesseract.Managed.Reader;

public partial class MainView : UserControl, IDialogHost
{
    private const string TessdataFastUrl = "https://github.com/tesseract-ocr/tessdata_fast";

    private readonly StartupOptions options_;
    private readonly AppSettings settings_ = AppSettings.Load();
    private readonly ZoomPan zoom_ = new();
    private BookSession? book_;
    private PageImages? images_;
    // The page that is shown (or asked for), -1 for none.
    private int shownPage_ = -1;
    // The page image itself is on the screen (not the thumbnail that stands in for it).
    private bool fullPageShown_;
    private CancellationTokenSource? recognizeCancel_;
    private string defaultTitle_ = "";

    // The title of the book for the exported files: the name of the file at first, then what the user gave at Export or the
    // title the book builder found.
    private string bookTitle_ = "";

    // The languages in use for this book, for example "rus+eng", and how they were chosen.
    private string languages_ = "";

    // The named controls of MainView.axaml, looked up by name like in the Explorer sample of Leptonica.Managed.
    private readonly Button openButton_, openFolderButton_, recognizeButton_, settingsButton_, exportButton_;
    private readonly ComboBox languageBox_;
    private readonly Button cancelButton_, zoomInButton_, zoomOutButton_, fitButton_;
    private readonly MenuItem exportFb2_, exportEpub_, exportDocx_, exportPdf_;
    private readonly PageContentView pageContent_;

    // Counts the requests to show a result, so that a slow one does not overwrite the page that is shown now.
    private int resultRequest_;
    private int contentIndex_ = -1;
    private OcrPage? contentPage_;
    // The views of the builder made with the page image (the second pass), by page; a page that is shown again needs no
    // second decoding of its image.
    private readonly Dictionary<int, (OcrPage Page, Document.Page View)> fullViews_ = new();
    private bool contentFull_;
    private readonly TextBlock status_, pageInfo_, hint_, languageText_;
    private readonly ProgressBar progress_;
    private readonly ListBox thumbs_;
    private readonly Image pageImage_;
    private readonly BlockOverlay overlay_;
    private readonly ToggleButton showBlocks_;
    private readonly TextBlock zoomText_;

    // The width in pixels of the image of the shown page; 0 while the thumbnail stands in for it.
    private int shownImageWidth_;
    private readonly Panel viewPanel_;
    private readonly Grid pageGrid_;

    private bool started_;

    // The window (desktop) or the page (browser) that shows this view.
    private TopLevel Host => TopLevel.GetTopLevel(this) ?? throw new InvalidOperationException("The view is not shown.");

    private IStorageProvider Storage => Host.StorageProvider;

    // The dialog layer of MainView.axaml: a shade over the view with one dialog in a card.
    private readonly Border dialogLayer_;
    private readonly TextBlock dialogTitle_;
    private readonly ContentControl dialogContent_;
    private readonly ScrollViewer dialogScroll_;
    private readonly StackPanel legend_;

    /// <summary>Shows a dialog over the view and waits until it is closed.</summary>
    public async Task<object?> ShowDialogAsync(Dialog dialog)
    {
        dialogTitle_.Text = dialog.Title;
        FitDialog(dialog, dialogScroll_);
        dialogContent_.Content = dialog;
        dialogLayer_.IsVisible = true;
        try
        {
            return await dialog.Result;
        }
        finally
        {
            dialogLayer_.IsVisible = false;
            dialogContent_.Content = null;
        }
    }

    private void SetHostTitle(string title)
    {
        if (TopLevel.GetTopLevel(this) is Window window)
        {
            window.Title = title;
        }
    }

    private void CloseHost()
    {
        if (TopLevel.GetTopLevel(this) is Window window)
        {
            window.Close();
        }
    }

    // For the XAML previewer.
    public MainView() : this(new StartupOptions())
    {
    }

    public MainView(StartupOptions options)
    {
        options_ = options;
        AvaloniaXamlLoader.Load(this);
        T Get<T>(string name) where T : Control => this.FindControl<T>(name) ?? throw new InvalidOperationException(name);
        openButton_ = Get<Button>("OpenButton");
        openFolderButton_ = Get<Button>("OpenFolderButton");
        recognizeButton_ = Get<Button>("RecognizeButton");
        languageBox_ = Get<ComboBox>("LanguageBox");
        settingsButton_ = Get<Button>("SettingsButton");
        exportButton_ = Get<Button>("ExportButton");
        cancelButton_ = Get<Button>("CancelButton");
        zoomInButton_ = Get<Button>("ZoomInButton");
        zoomOutButton_ = Get<Button>("ZoomOutButton");
        fitButton_ = Get<Button>("FitButton");
        exportFb2_ = Get<MenuItem>("ExportFb2");
        exportEpub_ = Get<MenuItem>("ExportEpub");
        exportDocx_ = Get<MenuItem>("ExportDocx");
        exportPdf_ = Get<MenuItem>("ExportPdf");
        pageContent_ = Get<PageContentView>("PageContent");
        status_ = Get<TextBlock>("Status");
        pageInfo_ = Get<TextBlock>("PageInfo");
        hint_ = Get<TextBlock>("Hint");
        languageText_ = Get<TextBlock>("LanguageText");
        progress_ = Get<ProgressBar>("Progress");
        thumbs_ = Get<ListBox>("Thumbs");
        pageImage_ = Get<Image>("PageImage");
        overlay_ = Get<BlockOverlay>("Overlay");
        showBlocks_ = Get<ToggleButton>("ShowBlocks");
        zoomText_ = Get<TextBlock>("ZoomText");
        legend_ = Get<StackPanel>("Legend");
        // A click on the bar itself, between its buttons, must not start dragging the page under it.
        Get<Border>("PageBar").PointerPressed += (_, e) => e.Handled = true;
        viewPanel_ = Get<Panel>("ViewPanel");
        pageGrid_ = Get<Grid>("PageGrid");
        // The splitter between the page and its text, and the layout for narrow screens: MainView.Layout.cs.
        SetUpLayout();
        dialogLayer_ = Get<Border>("DialogLayer");
        dialogScroll_ = Get<ScrollViewer>("DialogScroll");
        dialogTitle_ = Get<TextBlock>("DialogTitle");
        dialogContent_ = Get<ContentControl>("DialogContent");

        if (options.TessdataDir != null)
        {
            settings_.TessdataDir = options.TessdataDir;
        }
        if (options.Languages != null)
        {
            settings_.ManualLanguages = options.Languages.Split('+', ',').ToList();
            settings_.AutoLanguage = false;
        }

        if (options.AutoAmong != null)
        {
            settings_.ExpectedLanguages = options.AutoAmong == "all" ? new List<string>() : options.AutoAmong.Split('+', ',').ToList();
            settings_.AutoLanguage = true;
        }

        zoom_.Attach(pageGrid_, viewPanel_);
        AddHandler(DragDrop.DropEvent, OnDrop);

        openButton_.Click += async (_, _) => await OpenFileAsync();
        openFolderButton_.Click += async (_, _) => await OpenFolderAsync();
        recognizeButton_.Click += async (_, _) => await RecognizeAllAsync();
        cancelButton_.Click += (_, _) => recognizeCancel_?.Cancel();
        languageBox_.SelectionChanged += OnLanguageBoxChanged;
        settingsButton_.Click += async (_, _) => await ShowSettingsAsync();
        // The site always uses the fast models, so the browser has nothing to set.
        settingsButton_.IsVisible = !OperatingSystem.IsBrowser();
        exportFb2_.Click += async (_, _) => await ExportAsync(ExportFormat.Fb2);
        exportEpub_.Click += async (_, _) => await ExportAsync(ExportFormat.Epub);
        exportDocx_.Click += async (_, _) => await ExportAsync(ExportFormat.Docx);
        exportPdf_.Click += async (_, _) => await ExportPdfAsync();
        zoomInButton_.Click += (_, _) => zoom_.ZoomBy(1.4);
        zoomOutButton_.Click += (_, _) => zoom_.ZoomBy(1 / 1.4);
        fitButton_.Click += (_, _) => zoom_.Reset();
        showBlocks_.IsCheckedChanged += (_, _) =>
        {
            overlay_.IsVisible = showBlocks_.IsChecked == true;
            legend_.IsVisible = showBlocks_.IsChecked == true && !compact_;
        };
        zoom_.Changed += UpdateZoomText;
        viewPanel_.SizeChanged += (_, _) => UpdateZoomText();
        thumbs_.SelectionChanged += (_, _) =>
        {
            if (thumbs_.SelectedItem is PageItem item)
            {
                ShowPage(item.Index);
            }
        };
        BuildMenu();

        FillLanguageBox();
        UpdateLanguageText();
        UpdateButtons();
        // The window (desktop) or the page (browser) is on the screen: start once.
        Loaded += async (_, _) =>
        {
            if (started_)
            {
                return;
            }
            started_ = true;
            // The desktop window puts the menu on itself; in the browser the page is the top level, so the view does it.
            if (Host is not Window && Menu != null)
            {
                NativeMenu.SetMenu(Host, Menu);
            }
            StartWarmUp();
            await StartAsync();
        };
    }

    // What to do when the window is on the screen: open the book of the command line, recognize, export and so on.
    private async Task StartAsync()
    {
        try
        {
            await RunCommandLineAsync();
        }
        catch (Exception e)
        {
            Fail($"{e.GetType().Name}: {e.Message}");
        }
        await FinishAsync();
    }

    private async Task RunCommandLineAsync()
    {
        UpdateHint();
        var total = Stopwatch.StartNew();
        if (options_.Paths.Count > 0)
        {
            var open = Stopwatch.StartNew();
            await OpenAsync(options_.Paths);
            Log($"open: {open.Elapsed.TotalSeconds:0.000} s, {book_?.Items.Count ?? 0} pages");
        }
        if (options_.Batch && book_ == null)
        {
            Fail("Nothing was opened: give a file or a folder.");
            return;
        }
        // An export needs the recognized book, so it starts the recognition itself.
        bool needPdf = options_.Exports.Any(e => Path.GetExtension(e).Equals(".pdf", StringComparison.OrdinalIgnoreCase));
        if ((options_.Recognize || options_.Exports.Count > 0) && book_ != null)
        {
            if (!await RecognizeAllAsync(needPdf) || pageErrors_ > 0)
            {
                Fail(pageErrors_ > 0 ? $"{pageErrors_} pages were not recognized." : "The recognition did not finish.");
                return;
            }
            foreach (string file in options_.Exports)
            {
                var export = Stopwatch.StartNew();
                if (!await ExportFileAsync(book_, file))
                {
                    Fail($"The export to {file} failed.");
                    return;
                }
                Log($"export {Path.GetExtension(file).TrimStart('.').ToLowerInvariant()}: {export.Elapsed.TotalSeconds:0.000} s ({file})");
            }
        }
        Log($"total: {total.Elapsed.TotalSeconds:0.000} s");
    }

    // The end of the command line run: the log file, the exit code and the closing of the window.
    private async Task FinishAsync()
    {
        if (options_.Page > 1 && book_ != null && options_.Page <= book_.Items.Count)
        {
            thumbs_.SelectedIndex = options_.Page - 1;
        }
        if (options_.Screenshot != null)
        {
            await Task.Delay(1500);
            if (options_.Tab != null)
            {
                ShowTab(options_.Tab switch { "pages" => Tab.Pages, "text" => Tab.Text, _ => Tab.Page });
                await Task.Delay(1500);
            }
            Dialog? shown = null;
            if (options_.Dialog != null)
            {
                shown = options_.Dialog == "settings" ? new SettingsDialog(settings_)
                                                      : new LanguagesDialog(settings_, InstalledLanguages(), DetectedText());
                _ = ShowDialogAsync(shown);
                await Task.Delay(1000);
            }
            SaveScreenshot(Host, options_.Screenshot);
            shown?.Close();
        }
        if (options_.Log != null)
        {
            Log(failed_ ? "result: failed" : "result: ok");
            try
            {
                File.WriteAllLines(options_.Log, logLines_);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Cannot write the log {options_.Log}: {e.Message}");
                failed_ = true;
            }
        }
        if (options_.Batch && failed_)
        {
            App.ExitCode = 1;
        }
        if (options_.Exit)
        {
            CloseHost();
        }
    }

    // The log of a batch run (--log), and the failures of it.
    private readonly List<string> logLines_ = new();
    private bool failed_;
    private int pageErrors_;

    private void Log(string line) => logLines_.Add(line);

    private void Fail(string message)
    {
        failed_ = true;
        if (options_.Batch)
        {
            Console.Error.WriteLine(message);
        }
    }

    // A message for the user. A batch run has nobody to read a dialog: the message goes to stderr and the run fails.
    private async Task ShowErrorAsync(string title, string message)
    {
        if (options_.Batch)
        {
            Console.Error.WriteLine($"{title}: {message}");
            failed_ = true;
            return;
        }
        await MessageDialog.Show(this, title, message);
    }

    // Writes the recognized book to a file; the format follows the extension.
    private async Task<bool> ExportFileAsync(BookSession book, string file)
    {
        string ext = Path.GetExtension(file).ToLowerInvariant();
        switch (ext)
        {
            case ".pdf":
                return await SavePdfAsync(book, file);
            case ".txt":
                return await SaveTextAsync(book, file);
            case ".fb2":
            case ".epub":
            case ".docx":
                ExportFormat format = ext == ".epub" ? ExportFormat.Epub : ext == ".docx" ? ExportFormat.Docx : ExportFormat.Fb2;
                return await SaveBookAsync(book, format, file, bookTitle_);
            default:
                await ShowErrorAsync("Export", $"Unknown format of {file}: use .fb2, .epub, .docx, .pdf or .txt.");
                return false;
        }
    }

    // The plain text of the pages, see PlainText.
    private async Task<bool> SaveTextAsync(BookSession book, string path)
    {
        try
        {
            status_.Text = "Writing the text...";
            int count = book.Items.Count;
            await Task.Run(() => PlainText.Save(Enumerable.Range(0, count).Select(i => book.Results[i].Text).ToList(), path));
            status_.Text = $"Saved {path} ({count} pages).";
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            status_.Text = "";
            await ShowErrorAsync("Export failed", e.Message);
            return false;
        }
    }

    // ---------------------------------------------------------------- opening

    private async Task OpenFileAsync()
    {
        var files = await Storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a book or images",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Books and images")
                {
                    Patterns = ["*.pdf", "*.djvu", "*.djv", .. PageSources.ImageExtensions.Select(e => "*" + e)],
                },
                FilePickerFileTypes.All,
            ],
        });
        if (files.Count == 0)
        {
            return;
        }
        // In the browser the file is copied into the page first, which takes a while for a big book: say so at once.
        string loading = files.Count == 1 ? $"Loading {files[0].Name}..." : $"Loading {files.Count} files...";
        status_.Text = loading;
        hint_.Text = loading;
        List<string> paths = await LocalFiles.PathsAsync(files);
        if (paths.Count > 0)
        {
            await OpenAsync(paths);
        }
    }

    private async Task OpenFolderAsync()
    {
        var folders = await Storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Open a folder of page images" });
        List<string> paths = await LocalFiles.PathsAsync(folders);
        if (paths.Count > 0)
        {
            await OpenAsync(paths);
        }
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        List<string> paths = await LocalFiles.PathsAsync(e.DataTransfer.TryGetFiles() ?? Array.Empty<IStorageItem>());
        if (paths.Count > 0)
        {
            await OpenAsync(paths);
        }
    }

    private async Task OpenAsync(IReadOnlyList<string> paths)
    {
        if (recognizeCancel_ != null)
        {
            await ShowErrorAsync("Busy", "Wait for the recognition to end, or cancel it, before you open another book.");
            return;
        }
        status_.Text = "Opening...";
        try
        {
            IPageSource source = await Task.Run(() => PageSources.Open(paths));
            CancelDetection();
            images_?.Dispose();
            book_?.Dispose();
            book_ = new BookSession(source);
            fullViews_.Clear();
            shownPage_ = -1;
            BookSession session = book_!;
            images_ = new PageImages(source.GetPage, source.PageCount, bitmap => pageImage_.Source == bitmap,
                                     busy => session.PauseThumbnails(busy));
            images_.Loaded += OnPageLoaded;
            images_.Failed += OnPageFailed;
            defaultTitle_ = source.Name;
            bookTitle_ = source.Name;
            languages_ = "";
            thumbs_.ItemsSource = book_.Items;
            foreach (PageItem item in book_.Items)
            {
                item.PropertyChanged += OnItemChanged;
            }
            book_.StartThumbnails();
            // The site keeps a book of one file with its recognized pages: opening the same file again brings them back.
            if (OperatingSystem.IsBrowser() && Server is { } server && paths.Count == 1 && File.Exists(paths[0]))
            {
                book_.FilePath = paths[0];
                book_.ServerId = HashOrNullAsync(paths[0]);
                _ = FollowServerBookAsync(book_, server);
            }
            SetHostTitle($"{source.Name} - Tesseract.Managed Reader");
            status_.Text = $"{source.Description}";
            UpdateLanguageText();
            UpdateButtons();
            UpdateHint();
            StartDetection();
            if (book_.Items.Count > 0)
            {
                thumbs_.SelectedIndex = 0;
            }
        }
        catch (ImportException e)
        {
            status_.Text = "";
            await ShowErrorAsync("Cannot open", e.Message);
        }
    }

    // ---------------------------------------------------------------- the page view

    // Shows a page at once: from the cache of page images when it is there, otherwise the thumbnail stands in for the page
    // until the image is ready (OnPageLoaded). The text of the page needs no image and is shown at once too.
    private void ShowPage(int index)
    {
        if (book_ == null || images_ == null)
        {
            return;
        }
        shownPage_ = index;
        UpdatePageNumber();
        hint_.Text = "";
        zoom_.Reset();
        PageBitmap? page = images_.TryGet(index);
        fullPageShown_ = page != null;
        if (page != null)
        {
            pageImage_.Source = page.Bitmap;
            ShowResult(index, page.ImageWidth, page.ImageHeight);
        }
        else
        {
            pageImage_.Source = book_.Items[index].Thumbnail;
            ShowResult(index, 0, 0);
        }
        images_.Request(index);
    }

    // The scale on the bar over the page: "Fit" for the whole page, otherwise the share of the pixels of the image, as other
    // viewers count it (100% is one pixel of the image on one pixel of the screen).
    private void UpdateZoomText()
    {
        double shown = pageImage_.Bounds.Width * zoom_.Scale * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        zoomText_.Text = zoom_.Scale <= 1 || shownImageWidth_ <= 0 || shown <= 0
                             ? "Fit"
                             : $"{Math.Round(100 * shown / shownImageWidth_)}%";
    }

    private void OnPageLoaded(int index, PageBitmap page)
    {
        if (index == shownPage_ && pageImage_.Source != page.Bitmap)
        {
            fullPageShown_ = true;
            pageImage_.Source = page.Bitmap;
            ShowResult(index, page.ImageWidth, page.ImageHeight);
        }
    }

    // A thumbnail that is made after its page was asked for stands in for the page until the page image is ready.
    private void OnItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is PageItem item && e.PropertyName == nameof(PageItem.Thumbnail) && item.Index == shownPage_ && !fullPageShown_)
        {
            pageImage_.Source = item.Thumbnail;
        }
    }

    private void OnPageFailed(int index, string message)
    {
        if (index == shownPage_)
        {
            pageImage_.Source = null;
            overlay_.SetBlocks(null, 0, 0);
            ShowContent(-1, null);
            pageInfo_.Text = "";
            hint_.Text = message;
        }
    }

    // Moves the selection of the thumbnails, which shows the page.
    private void GoToPage(int index)
    {
        if (book_ != null && book_.Items.Count > 0)
        {
            thumbs_.SelectedIndex = Math.Clamp(index, 0, book_.Items.Count - 1);
            thumbs_.ScrollIntoView(thumbs_.SelectedIndex);
        }
    }

    // Blocks and text of the page that is shown (if it was recognized).
    private void ShowResult(int index, int imageWidth, int imageHeight)
    {
        shownImageWidth_ = fullPageShown_ ? imageWidth : 0;
        UpdateZoomText();
        if (book_ != null && book_.Results.TryGetValue(index, out OcrPage? page))
        {
            // The blocks and the text come from the book builder (ShowContent).
            ShowContent(index, page);
        }
        else
        {
            overlay_.SetBlocks(null, 0, 0);
            ShowContent(-1, null);
            string? error = book_?.Items[index].Error;
            pageInfo_.Text = error == null
                ? $"Page {index + 1}: not recognized yet"
                : $"Page {index + 1}: the recognition failed: {error}";
        }
    }

    // The page as the book builder sees it. The text comes at once; the pictures are cut out of the page image, which takes a
    // moment for a big scan, so a page with pictures gets them in the background.
    private async void ShowContent(int index, OcrPage? page)
    {
        BookSession? book = book_;
        bool sameContent = index == contentIndex_ && ReferenceEquals(page, contentPage_);
        // The same page again (the page image came after the thumbnail): only the second pass may be left.
        if (sameContent && (contentFull_ || page == null))
        {
            return;
        }
        int request = ++resultRequest_;
        if (!sameContent)
        {
            contentIndex_ = index;
            contentPage_ = page;
            contentFull_ = false;
            if (page == null || book == null)
            {
                pageContent_.Show(null);
                return;
            }
        }
        try
        {
            if (fullViews_.TryGetValue(index, out var known) && ReferenceEquals(known.Page, page))
            {
                ShowView(page!, known.View, keepScroll: sameContent);
                contentFull_ = true;
                return;
            }
            if (!sameContent)
            {
                ShowView(page!, BookBuilder.BuildPage(index, new BuilderPage(page!, () => null)), keepScroll: false);
            }
            // With the page image the builder also finds the photographs and the drawings that the engine missed. It reads
            // the image once the viewer has its own, so that the two do not slow each other down.
            if (images_?.TryGet(index) == null || book == null)
            {
                return;
            }
            contentFull_ = true;
            OcrPage ocr = page!;
            Pix? shown = images_?.ImageOf(index);
            Document.Page view = await Task.Run(() => BookBuilder.BuildPage(index, new BuilderPage(ocr, () => shown ?? book.Source.GetPage(index))));
            fullViews_[index] = (ocr, view);
            if (request == resultRequest_)
            {
                ShowView(ocr, view, keepScroll: true);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (request == resultRequest_)
            {
                pageContent_.Show(null);
                pageInfo_.Text += " (the page view failed: " + e.Message + ")";
            }
        }
    }

    // The blocks of the builder over the page (over the thumbnail too: the boxes are in the pixels of the page that was
    // recognized, and the thumbnail has its shape), its text on the right, and the counts over the text.
    private void ShowView(OcrPage page, Document.Page view, bool keepScroll)
    {
        var blocks = new List<OcrBlock>();
        foreach (Document.Block b in view.Blocks.Where(b => b is not Document.Paragraph))
        {
            blocks.Add(Frame(b is Document.Picture ? Tesseract.CCStruct.PolyBlockType.PT_FLOWING_IMAGE : Tesseract.CCStruct.PolyBlockType.PT_TABLE,
                             b.Bounds, null));
        }
        // The text is shown as regions, not paragraph by paragraph: the paragraphs of a column that follow each other make one
        // region (two plain columns are two regions). A region that runs into a picture is outlined along its lines.
        var pictures = view.Blocks.OfType<Document.Picture>().Select(p => p.Bounds).ToList();
        foreach (List<Document.Paragraph> region in TextRegions(view.Blocks.OfType<Document.Paragraph>().ToList()))
        {
            Document.Rect r = region.Select(p => p.Bounds).Aggregate(Union);
            bool touches = pictures.Any(p => r.Left < p.Left + p.Width && p.Left < r.Left + r.Width &&
                                             r.Top < p.Top + p.Height && p.Top < r.Top + r.Height);
            var lines = region.SelectMany(p => p.Lines ?? Array.Empty<Document.Rect>()).ToList();
            blocks.Add(Frame(Tesseract.CCStruct.PolyBlockType.PT_FLOWING_TEXT, r,
                             touches && lines.Count > 0 ? BlockOverlay.Outline(lines.Select(l => new OcrRect(l.Left, l.Top, l.Width, l.Height)).ToList()) : null));
        }
        overlay_.SetBlocks(blocks, view.Width, view.Height);
        pageContent_.Show(view, keepScroll);
        int words = page.Blocks.SelectMany(b => b.Paragraphs).SelectMany(p => p.Lines).Sum(l => l.Words.Count);
        pageInfo_.Text = $"Page {view.Index + 1}: {words} words, confidence {page.MeanConfidence:0}%, " +
                         $"{view.Blocks.OfType<Document.Picture>().Count()} pictures, {view.Blocks.OfType<Document.Table>().Count()} tables";
    }

    // A frame for the overlay: the kind, the box and the outline (null for the box).
    private static OcrBlock Frame(Tesseract.CCStruct.PolyBlockType type, Document.Rect r, IReadOnlyList<OcrPoint>? outline) =>
        new(type, new OcrRect(r.Left, r.Top, r.Width, r.Height), outline, default, default, default, 0, Array.Empty<OcrParagraph>());

    private static Document.Rect Union(Document.Rect a, Document.Rect b) =>
        Document.Rect.FromEdges(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Left + a.Width, b.Left + b.Width),
                                Math.Max(a.Top + a.Height, b.Top + b.Height));

    // The paragraphs in reading order grouped into regions: a paragraph joins the region before it when it is below it in the
    // same column (overlapping it by most of the narrower width) with no more than one and a half lines between them.
    // Headings stand alone.
    private static List<List<Document.Paragraph>> TextRegions(List<Document.Paragraph> paragraphs)
    {
        var regions = new List<List<Document.Paragraph>>();
        foreach (Document.Paragraph p in paragraphs)
        {
            List<Document.Paragraph>? last = regions.Count > 0 ? regions[^1] : null;
            if (last != null && p.Style.HeadingLevel == 0 && last[^1].Style.HeadingLevel == 0)
            {
                Document.Rect r = last.Select(x => x.Bounds).Aggregate(Union);
                int line = LineHeight(p);
                int overlap = Math.Min(r.Left + r.Width, p.Bounds.Left + p.Bounds.Width) - Math.Max(r.Left, p.Bounds.Left);
                int gap = p.Bounds.Top - (r.Top + r.Height);
                if (overlap >= 0.7 * Math.Min(r.Width, p.Bounds.Width) && gap >= -line && gap <= 1.5 * line)
                {
                    last.Add(p);
                    continue;
                }
            }
            regions.Add(new List<Document.Paragraph> { p });
        }
        return regions;
    }

    private static int LineHeight(Document.Paragraph p)
    {
        var heights = (p.Lines ?? Array.Empty<Document.Rect>()).Select(l => l.Height).OrderBy(h => h).ToList();
        return heights.Count > 0 ? heights[heights.Count / 2] : Math.Max(1, p.Bounds.Height);
    }

    private static void SaveScreenshot(TopLevel window, string path)
    {
        var size = new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height);
        using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        bitmap.Render(window);
        bitmap.Save(path, new PngBitmapEncoderOptions());
    }

    // ---------------------------------------------------------------- languages and settings

    // ---------------------------------------------------------------- the server (browser head)

    // The pages sent to the server at the same time: one waits in its queue while another is recognized.
    private const int ServerRequests = 3;

    // The server to recognize on, or null to recognize here. The browser always recognizes on the server of the site: its
    // .NET has one thread, which the recognition would keep from the views for many seconds a page.
    private IRemoteOcr? Server => settings_.UseServer || OperatingSystem.IsBrowser() ? App.RemoteOcr : null;

    // The site recognizes with the fast models: about three times faster on its small server, a little less accurate.
    // The desktop apps follow the settings.
    private bool UseBestModels => settings_.UseBestModels && !OperatingSystem.IsBrowser();

    // The SHA-256 of the file of the book, or null when it cannot be read.
    private static async Task<string?> HashOrNullAsync(string path)
    {
        try
        {
            return App.HashFile != null ? await App.HashFile(path) : await RemoteOcrClient.HashAsync(path, CancellationToken.None);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"No server book: {e.Message}");
            return null;
        }
    }

    // A book that the server has (the same file was opened before): its recognized pages come back, and when the server is
    // still at work a run follows it, as if it had been started here.
    private async Task FollowServerBookAsync(BookSession book, IRemoteOcr server)
    {
        // The hash of a big file takes a few seconds in the browser: the status says what the pause is.
        const string Looking = "Looking for this book on the server...";
        string before = status_.Text ?? "";
        status_.Text = Looking;
        string? id = book.ServerId == null ? null : await book.ServerId;
        ServerBook? known = null;
        try
        {
            known = id == null ? null : await server.GetBookAsync(id, CancellationToken.None);
        }
        catch (HttpRequestException)
        {
        }
        finally
        {
            // Unless something else (a run) has said more since.
            if (status_.Text == Looking)
            {
                status_.Text = before;
            }
        }
        if (id != null && known != null)
        {
            App.RememberBook?.Invoke(id, Path.GetFileName(book.FilePath!));
        }
        if (id == null || known == null || book_ != book || recognizeCancel_ != null || (known.Done.Count == 0 && !known.Running && known.Errors.Count == 0))
        {
            return;
        }
        await RecognizeAllAsync(attach: known);
    }

    // The book on the server: the file goes there once, the server recognizes it to the end (also when this page is closed),
    // and this page fetches the recognized pages as they come. Stop stops the server too.
    // named: the server is told which pages to do (todo, recognized again when they are done); otherwise it does all the pages
    // that are not done.
    private async Task RecognizeServerBookAsync(IRemoteOcr server, BookSession book, string id, ServerBook? attach,
                                                IReadOnlyList<int> todo, bool named, bool withPdf,
                                                IReadOnlyList<string>? candidates, Action<PageOutcome> onOutcome, CancellationToken token)
    {
        ServerBook state;
        if (attach != null)
        {
            state = attach;
            status_.Text = "Getting the pages from the server...";
        }
        else
        {
            // The thumbnails wait until the book is there: the pictures of a big scan take the one thread of the browser for
            // seconds, and the upload would wait for them.
            book.Recognizing = true;
            try
            {
                if (await server.GetBookAsync(id, token) == null)
                {
                    await server.AddBookAsync(id, book.FilePath!, (sent, size) =>
                    {
                        status_.Text = $"Sending the book: {sent / 1048576.0:0} of {size / 1048576.0:0} MB";
                        progress_.Value = 100.0 * sent / Math.Max(1, size);
                    }, token);
                    progress_.Value = 0;
                }
            }
            finally
            {
                book.Recognizing = false;
            }
            status_.Text = candidates != null ? "Detecting the language on the server..." : "Recognizing on the server...";
            var request = new ServerRecognition
            {
                Languages = languages_, Candidates = candidates?.ToList(), Best = UseBestModels, Pdf = withPdf,
                Pages = named ? todo.ToList() : null,
            };
            state = await server.RecognizeBookAsync(id, request, token);
            status_.Text = "Recognizing on the server...";
        }
        // The languages of the server (detected there, or of the pages it has): pages of other languages here are not valid.
        if (languages_ != state.Languages)
        {
            languages_ = state.Languages;
            UpdateLanguageText();
        }
        if (book.ResultLanguages != state.Languages)
        {
            book.Results.Clear();
            foreach (PageItem item in book.Items)
            {
                item.Status = "";
            }
            book.ResultLanguages = state.Languages;
        }
        App.RememberBook?.Invoke(id, Path.GetFileName(book.FilePath!));
        var wanted = new HashSet<int>(todo);
        var reported = new HashSet<int>();
        try
        {
            while (true)
            {
                List<int> fresh = state.Done.Where(p => wanted.Contains(p) && !reported.Contains(p)).ToList();
                // A page is some 60 KB, but about a megabyte with its searchable PDF.
                int batch = withPdf ? 4 : 50;
                for (int i = 0; i < fresh.Count; i += batch)
                {
                    List<int> part = fresh.Skip(i).Take(batch).ToList();
                    foreach ((int index, OcrPage page) in await server.BookPagesAsync(id, part, token))
                    {
                        if (reported.Add(index))
                        {
                            onOutcome(new PageOutcome(index, page, null));
                        }
                    }
                }
                foreach ((int index, string error) in state.Errors)
                {
                    if (wanted.Contains(index) && reported.Add(index))
                    {
                        onOutcome(new PageOutcome(index, null, error));
                    }
                }
                if (!state.Running && state.Done.Where(wanted.Contains).All(reported.Contains))
                {
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(2), token);
                // A phone may lose the network for a while; the server goes on meanwhile.
                ServerBook? next = null;
                while (next == null)
                {
                    try
                    {
                        next = await server.GetBookAsync(id, token) ?? throw new InvalidOperationException("The server does not have the book any more.");
                    }
                    catch (HttpRequestException)
                    {
                        status_.Text = "The server does not answer; trying again...";
                        await Task.Delay(TimeSpan.FromSeconds(5), token);
                    }
                }
                state = next;
            }
        }
        catch (OperationCanceledException)
        {
            try
            {
                await server.StopBookAsync(id);
            }
            catch (HttpRequestException)
            {
                // The server stops by itself when the pages are done.
            }
            throw;
        }
    }

    // Recognizes the shown page, or all pages, again, with the current languages.
    private async Task RecognizeAgainAsync(bool all)
    {
        BookSession? book = book_;
        if (book == null || recognizeCancel_ != null || (!all && shownPage_ < 0))
        {
            return;
        }
        List<int> pages = all ? book.Items.Select(i => i.Index).ToList() : new List<int> { shownPage_ };
        foreach (int index in pages)
        {
            book.Results.TryRemove(index, out _);
            book.Items[index].Status = "";
            book.Items[index].Error = null;
        }
        if (shownPage_ >= 0 && pages.Contains(shownPage_))
        {
            ShowPage(shownPage_);
        }
        await RecognizeAllAsync(only: pages);
    }

    // The pages go to the server as greyscale JPEG; the recognized pages come back like the ones of the engines here.
    private static Task RecognizeOnServerAsync(IRemoteOcr server, BookSession book, IReadOnlyList<int> pages,
                                               IReadOnlyList<string> languages, bool best, bool withPdf,
                                               Action<PageOutcome> onOutcome, CancellationToken token)
    {
        return Parallel.ForEachAsync(pages, new ParallelOptions { MaxDegreeOfParallelism = ServerRequests, CancellationToken = token },
                                     async (index, ct) =>
        {
            var watch = Stopwatch.StartNew();
            try
            {
                byte[] image = await Task.Run(() => RemoteOcrClient.Encode(book.Source.GetPage(index)), ct);
                OcrPage page = await server.RecognizeAsync(image, languages, best, withPdf, ct);
                onOutcome(new PageOutcome(index, page, null, watch.Elapsed));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                onOutcome(new PageOutcome(index, null, $"{e.GetType().Name}: {e.Message}", watch.Elapsed));
            }
        });
    }

    private IReadOnlyList<string> InstalledLanguages()
    {
        string? folder = settings_.ResolveModelFolder();
        return folder == null ? Array.Empty<string>() : ModelFolder.Languages(folder);
    }

    private async Task ChooseLanguagesAsync()
    {
        if (await ShowDialogAsync(new LanguagesDialog(settings_, InstalledLanguages(), DetectedText())) is true)
        {
            languages_ = "";
        }
        FillLanguageBox();
        UpdateLanguageText();
        StartDetection();
    }

    private async Task ShowSettingsAsync()
    {
        await ShowDialogAsync(new SettingsDialog(settings_));
        UpdateHint();
        FillLanguageBox();
        UpdateLanguageText();
        UpdateButtons();
        StartDetection();
    }

    // What the language box holds: Autoselect, a choice by hand, or the way to the list of all languages.
    private sealed record LanguageChoice(bool Auto, IReadOnlyList<string> Codes, bool More = false);

    // Set while the box is filled from code, so that its selection events are not taken for the user's choice.
    private bool fillingLanguages_;

    // The most single languages listed in the box before the rest are left to More languages.
    private const int MaxSingleLanguages = 12;

    // Fills the language box: Autoselect with the languages it picks from, the recent choices, the installed languages when
    // there are not too many of them, and More languages. The current choice is selected.
    private void FillLanguageBox()
    {
        IReadOnlyList<string> installed = InstalledLanguages();
        var choices = new List<LanguageChoice>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(IReadOnlyList<string> codes)
        {
            if (codes.Count > 0 && codes.All(installed.Contains) && seen.Add(string.Join("+", codes)))
            {
                choices.Add(new LanguageChoice(false, codes));
            }
        }
        if (!settings_.AutoLanguage)
        {
            Add(settings_.ManualLanguages);
        }
        foreach (string recent in settings_.RecentLanguages)
        {
            Add(recent.Split('+'));
        }
        if (installed.Count <= MaxSingleLanguages)
        {
            foreach (string code in installed.OrderBy(LanguageNames.Of, StringComparer.CurrentCultureIgnoreCase))
            {
                Add(new[] { code });
            }
        }

        IReadOnlyList<string> among = settings_.AutoCandidates(installed);
        string autoText = "Autoselect: " + (among.Count <= MaxSingleLanguages ? LanguageNames.Of(among) : "all installed languages");
        fillingLanguages_ = true;
        try
        {
            languageBox_.Items.Clear();
            languageBox_.Items.Add(LanguageItem(autoText, new LanguageChoice(true, among)));
            languageBox_.Items.Add(new ComboBoxItem { Content = new Separator(), IsEnabled = false });
            ComboBoxItem? selected = null;
            foreach (LanguageChoice choice in choices)
            {
                ComboBoxItem item = LanguageItem(LanguageNames.Of(choice.Codes), choice);
                if (!settings_.AutoLanguage && selected == null && choice.Codes.SequenceEqual(settings_.ManualLanguages))
                {
                    selected = item;
                }
                languageBox_.Items.Add(item);
            }
            languageBox_.Items.Add(new ComboBoxItem { Content = new Separator(), IsEnabled = false });
            languageBox_.Items.Add(LanguageItem("More languages...", new LanguageChoice(false, Array.Empty<string>(), More: true)));
            languageBox_.SelectedItem = selected ?? languageBox_.Items[0];
        }
        finally
        {
            fillingLanguages_ = false;
        }
    }

    private ComboBoxItem LanguageItem(string text, LanguageChoice choice)
    {
        // The content is a TextBlock: a plain string would treat "_" as an access key mark.
        // A long list of languages is cut at the end with an ellipsis, not at the start: the box shows the item as wide as
        // the item wants unless its width is limited (210 fits the box of 250 with its arrow, 110 the box of 150 on a phone).
        var item = new ComboBoxItem { Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = compact_ ? 110 : 210 }, Tag = choice };
        ToolTip.SetTip(item, text);
        return item;
    }

    private void OnLanguageBoxChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (fillingLanguages_ || languageBox_.SelectedItem is not ComboBoxItem { Tag: LanguageChoice choice })
        {
            return;
        }
        if (choice.More)
        {
            // The box is filled again after the window, with the choice made there or the one before it.
            Dispatcher.UIThread.Post(async () => await ChooseLanguagesAsync());
            return;
        }
        if (choice.Auto)
        {
            settings_.AutoLanguage = true;
        }
        else
        {
            settings_.ChooseManual(choice.Codes);
        }
        settings_.Save();
        languages_ = "";
        UpdateLanguageText();
        StartDetection();
        // The recent choices are put in order once the drop-down is closed.
        Dispatcher.UIThread.Post(FillLanguageBox, DispatcherPriority.Background);
    }

    // The languages found for the book by Autoselect, by name; empty before they are known.
    private string DetectedText()
    {
        return languages_.Length == 0 ? "" : LanguageNames.Of(languages_.Split('+'));
    }

    private void UpdateLanguageText()
    {
        languageText_.Text = settings_.AutoLanguage && languages_.Length > 0 ? "detected: " + DetectedText() : "";
    }

    // Recognition without the models: explains where to get them and leads to Settings. The folder of the models if the
    // user chose one there, otherwise null.
    private async Task<string?> AskForModelsAsync()
    {
        const string title = "Recognition models missing";
        string text = "The app comes with the English and Russian models in the tessdata folder next to the program, " +
                      "but that folder is empty or gone. Install the app again, or download .traineddata files from " +
                      $"{TessdataFastUrl} and choose their folder in Settings.";
        if (options_.Batch)
        {
            await ShowErrorAsync(title, text);
            return null;
        }
        while (true)
        {
            switch (await MessageDialog.Choose(this, title, text, "Open Settings", "Download Page", "Cancel"))
            {
                case 0:
                    await ShowSettingsAsync();
                    return settings_.ResolveModelFolder();
                case 1:
                    OpenUrl(TessdataFastUrl);
                    break;
                default:
                    return null;
            }
        }
    }

    // The text on the empty page view: where to get the models, or what to open. A shown page has no hint over it.
    private void UpdateHint()
    {
        if (book_ != null)
        {
            return;
        }
        if (settings_.ResolveModelFolder() == null)
        {
            hint_.Text = "The recognition models are missing: the tessdata folder next to the program is empty or gone.\n" +
                         "Install the app again, or choose a folder with .traineddata files in Settings.";
        }
        else
        {
            hint_.Text = "Open a PDF, a DjVu file, a folder of page images or some image files\n(or drop them here).";
        }
    }

    private void UpdateButtons()
    {
        bool busy = recognizeCancel_ != null;
        bool hasBook = book_ != null;
        recognizeButton_.IsEnabled = hasBook;
        recognizeButton_.IsVisible = !busy;
        openButton_.IsEnabled = !busy;
        openFolderButton_.IsEnabled = !busy;
        settingsButton_.IsEnabled = !busy;
        languageBox_.IsEnabled = !busy;
        exportButton_.IsEnabled = hasBook && !busy;
        cancelButton_.IsVisible = busy;
        UpdateMenu(hasBook, busy);
        UpdateAction();
    }

    // ---------------------------------------------------------------- recognition

    // withPdf: every page must also carry its searchable PDF (the pages that were recognized without it are done again).
    // Returns true when all the pages were processed, false when the user cancelled or something failed.
    // only: these pages and no others (Recognize Again). attach: the book is being recognized on the server already (opened
    // again in the browser); the run follows it with the languages of the server.
    private async Task<bool> RecognizeAllAsync(bool withPdf = false, IReadOnlyList<int>? only = null, ServerBook? attach = null)
    {
        BookSession? book = book_;
        string? folder = settings_.ResolveModelFolder();
        if (book == null)
        {
            return false;
        }
        if (folder == null)
        {
            folder = await AskForModelsAsync();
            if (folder == null)
            {
                return false;
            }
        }
        IReadOnlyList<string> installed = ModelFolder.Languages(folder);
        List<string> manual = settings_.ManualLanguages.Where(installed.Contains).ToList();
        if (attach == null && !settings_.AutoLanguage && manual.Count == 0)
        {
            await ShowErrorAsync("Languages", "None of the chosen languages is installed. Choose the language of the book, or Autoselect.");
            return false;
        }

        recognizeCancel_ = new CancellationTokenSource();
        DispatcherTimer? shadeTimer = null;
        CancellationToken token = recognizeCancel_.Token;
        UpdateButtons();
        progress_.Value = 0;
        var clock = Stopwatch.StartNew();
        try
        {
            // A book of one file in the browser is recognized on the server of the site, which also detects its languages.
            IRemoteOcr? remote = Server;
            string? serverId = remote != null && book.ServerId != null ? await book.ServerId : null;
            IReadOnlyList<string>? serverCandidates = null;

            // 1. The languages: those of the book on the server, the ticked ones as they are, or detected among them (here, or
            // on the server from the file of the book).
            if (attach != null)
            {
                languages_ = attach.Languages;
            }
            else if (settings_.AutoLanguage && serverId != null)
            {
                languages_ = "";
                serverCandidates = settings_.AutoCandidates(installed);
            }
            else if (settings_.AutoLanguage)
            {
                status_.Text = "Detecting the language...";
                IReadOnlyList<string> candidates = settings_.AutoCandidates(installed);
                var detect = Stopwatch.StartNew();
                var detected = await DetectedLanguagesAsync(book, folder, candidates, token);
                Log($"language: {detect.Elapsed.TotalSeconds:0.000} s");
                languages_ = string.Join("+", detected.Languages);
            }
            else
            {
                languages_ = string.Join("+", manual);
            }
            UpdateLanguageText();

            // Results made with other languages are not valid (the server tells its languages later).
            if (languages_.Length > 0 && book.ResultLanguages != languages_)
            {
                book.Results.Clear();
                foreach (PageItem item in book.Items)
                {
                    item.Status = "";
                }
                book.ResultLanguages = languages_;
            }
            List<int> todo = (only ?? book.Items.Select(i => i.Index).ToList())
                                     .Where(i => !book.Results.TryGetValue(i, out OcrPage? done) || (withPdf && done.Pdf == null)).ToList();
            if (todo.Count == 0)
            {
                status_.Text = "All pages are recognized.";
                return true;
            }

            // 2. The engines: here, or on the server of the site (browser head).
            int done = 0;
            int total = todo.Count;
            pageErrors_ = 0;
            var pageTimes = new ConcurrentDictionary<int, TimeSpan>();
            var run = Stopwatch.StartNew();
            // The pages of the run are dark until they are done (see ThumbnailShade).
            foreach (int index in todo)
            {
                book.Items[index].Remaining = 1;
                book.Items[index].Running = false;
            }
            void OnOutcome(PageOutcome outcome)
            {
                // The result is stored here, on the worker thread, not in the posted UI update: when the run is over the results
                // must all be there, while the posted updates may still be in the queue of the UI thread.
                if (outcome.Page != null)
                {
                    book.Results[outcome.Index] = PageResults.WithoutSymbols(outcome.Page);
                }
                pageTimes[outcome.Index] = outcome.Elapsed;
                if (outcome.Page == null)
                {
                    Interlocked.Increment(ref pageErrors_);
                    Console.Error.WriteLine($"Page {outcome.Index + 1}: {outcome.Error}");
                }
                int count = Interlocked.Increment(ref done);
                Dispatcher.UIThread.Post(() => PageDone(book, outcome, count, total, clock.Elapsed));
            }

            App.KeepAwake?.Invoke(true);
            if (remote == null && OperatingSystem.IsBrowser())
            {
                throw new InvalidOperationException("The recognition server of the site does not answer. Try again later.");
            }
            // The thumbnails of the browser wait meanwhile when the recognition reads every page here (and makes them anyway).
            book.Recognizing = serverId == null;
            int threads;
            if (remote != null && serverId != null)
            {
                threads = 0;
                // The pages that are not done are the server's business; asked pages (again, or for the PDF) are named.
                await RecognizeServerBookAsync(remote, book, serverId, attach, todo, only != null || withPdf, withPdf, serverCandidates,
                                               OnOutcome, token);
            }
            else if (remote != null)
            {
                threads = ServerRequests;
                status_.Text = $"Recognizing {total} pages on the server...";
                await RecognizeOnServerAsync(remote, book, todo, languages_.Split('+'), UseBestModels, withPdf, OnOutcome, token);
            }
            else
            {
                status_.Text = $"Loading the models ({languages_})...";
                string[] codes = languages_.Split('+');
                var load = Stopwatch.StartNew();
                OcrModel model = await Task.Run(() => OcrModel.Load(folder, codes), token);
                Log($"models ({languages_}): {load.Elapsed.TotalSeconds:0.000} s");
                // The searchable PDF of a page is about a megabyte, so it is asked for only when the PDF export needs it.
                // The enhanced mode: pages above 300 ppi are read at 300, on a clean background.
                var options = OcrOptions.Enhanced with { Outputs = withPdf ? OcrOutputs.Text | OcrOutputs.Pdf : OcrOutputs.Text };
                int pageThreads = settings_.Threads;
                using var pool = new OcrEnginePool(model, options, pageThreads);
                threads = pool.MaxDegreeOfParallelism;

                // 3. The pages, many at the same time.
                status_.Text = $"Recognizing {total} pages on {pool.MaxDegreeOfParallelism} threads...";
                // The progress of the engine comes for every percent of every page. The workers only write it down, and a timer
                // moves the shades four times a second: drawing the window for each report would take time from the recognition.
                var progress = new PageProgress(book.Items.Count);
                shadeTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background,
                                                 (_, _) => MoveShades(book, progress));
                shadeTimer.Start();
                await Recognizer.RunAsync(book.Source, todo, pool, OnOutcome, token, progress.Report, model);
            }
            // After the updates of the pages that are still in the queue of the UI thread.
            string summary = done == total ? $"Done: {total} pages in {clock.Elapsed.TotalSeconds:0.0} s."
                                           : $"{book.Results.Count} of {book.Items.Count} pages are recognized.";
            Dispatcher.UIThread.Post(() => status_.Text = summary, DispatcherPriority.Background);
            Log($"recognition: {run.Elapsed.TotalSeconds:0.000} s, {total} pages, {threads} threads");
            foreach ((int index, TimeSpan time) in pageTimes.OrderBy(p => p.Key))
            {
                Log($"page {index + 1}: {time.TotalSeconds:0.000} s");
            }
            return true;
        }
        catch (OperationCanceledException)
        {
            status_.Text = $"Cancelled. {book.Results.Count} of {book.Items.Count} pages are recognized.";
            return false;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            status_.Text = "";
            await ShowErrorAsync("Recognition failed", e.Message);
            return false;
        }
        finally
        {
            book.Recognizing = false;
            App.KeepAwake?.Invoke(false);
            shadeTimer?.Stop();
            recognizeCancel_?.Dispose();
            recognizeCancel_ = null;
            // The pages that were not done (cancel, error) lose their shade after the queued updates of the run.
            Dispatcher.UIThread.Post(() => ClearShades(book), DispatcherPriority.Background);
            UpdateButtons();
        }
    }

    // The language detector of the Document library, on the first pages of the book.
    // On the UI thread: the shades of the pages that are being recognized follow their progress.
    private static void MoveShades(BookSession book, PageProgress progress)
    {
        long now = Environment.TickCount64;
        for (int i = 0; i < book.Items.Count; i++)
        {
            PageItem item = book.Items[i];
            double done = progress.Done(i, now);
            if (done < 0 || item.Remaining <= 0)
            {
                continue;
            }
            // The shade only goes down, and never away before the page is done: the last part goes with PageDone.
            double remaining = Math.Clamp(1 - done, 0.02, item.Remaining);
            if (!item.Running || remaining != item.Remaining)
            {
                item.Running = true;
                item.Remaining = remaining;
            }
        }
    }

    /// <summary>
    /// The progress of the pages of a run, written by the workers and read by the UI. The engine reports progress only
    /// while it reads the words (0 to 70, then 100 at the end); before that, the page is read, cleaned and its layout is
    /// found, which is about half of the time. So the first half of the shade goes by the clock (the time that this part
    /// took on the pages before, on a curve that slows down instead of stopping), the second half by the engine.
    /// </summary>
    private sealed class PageProgress(int pages)
    {
        private const double WordsEnd = 70;
        private const long DefaultPrepare = 3000;

        private readonly int[] percent_ = new int[pages];
        private readonly long[] start_ = new long[pages];
        private readonly long[] words_ = new long[pages];

        // From a worker: the page started (0) or the engine reached a percent.
        public void Report(int index, int percent)
        {
            long now = Environment.TickCount64;
            if (percent == 0 && Volatile.Read(ref start_[index]) == 0)
            {
                Volatile.Write(ref start_[index], now);
            }
            else if (percent > 0 && Volatile.Read(ref words_[index]) == 0)
            {
                Volatile.Write(ref words_[index], now);
            }
            Volatile.Write(ref percent_[index], percent);
        }

        // The part of the page that is done, 0 to 1; -1 when the page has not started.
        public double Done(int index, long now)
        {
            long start = Volatile.Read(ref start_[index]);
            if (start == 0)
            {
                return -1;
            }
            int percent = Volatile.Read(ref percent_[index]);
            if (percent > 0)
            {
                return 0.5 + 0.5 * Math.Min(1, percent / WordsEnd);
            }
            // The mean time from the start to the words, on the pages that got there.
            long sum = 0;
            int count = 0;
            for (int i = 0; i < start_.Length; i++)
            {
                long words = Volatile.Read(ref words_[i]);
                if (words != 0)
                {
                    sum += words - Volatile.Read(ref start_[i]);
                    count++;
                }
            }
            double prepare = count > 0 ? (double)sum / count : DefaultPrepare;
            // At the mean time the clock part is at 0.43 of its half; it comes near 0.5 but never reaches it.
            return 0.5 * (1 - Math.Exp(-(now - start) / (prepare / 2)));
        }
    }

    private static void ClearShades(BookSession book)
    {
        foreach (PageItem item in book.Items)
        {
            item.Remaining = 0;
            item.Running = false;
        }
    }

    // On the UI thread: one page is ready.
    private void PageDone(BookSession book, PageOutcome outcome, int done, int total, TimeSpan elapsed)
    {
        if (book != book_)
        {
            return;
        }
        PageItem item = book.Items[outcome.Index];
        item.Remaining = 0;
        item.Running = false;
        item.Error = outcome.Page == null ? outcome.Error : null;
        if (outcome.Page != null)
        {
            item.Status = $"{outcome.Page.MeanConfidence:0}%";
            item.StatusBrush = Brushes.SeaGreen;
            if (outcome.Index == shownPage_)
            {
                PageBitmap? page = images_?.TryGet(outcome.Index);
                ShowResult(outcome.Index, page?.ImageWidth ?? 0, page?.ImageHeight ?? 0);
            }
        }
        else
        {
            item.Status = "error";
            item.StatusBrush = Brushes.IndianRed;
            if (outcome.Index == shownPage_)
            {
                pageInfo_.Text = $"Page {outcome.Index + 1}: the recognition failed: {outcome.Error}";
            }
        }
        progress_.Value = 100.0 * done / total;
        // The status bar of a phone is narrow: the short form keeps the number of pages and the time out of the ellipsis.
        status_.Text = compact_
            ? $"{done}/{total} \u00b7 {Clock(elapsed)}"
            : $"Recognized {done} of {total} pages, {Clock(elapsed)}";
    }

    // The time as m:ss, or h:mm:ss from an hour on.
    private static string Clock(TimeSpan time)
    {
        return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
    }

    // ---------------------------------------------------------------- export

    private async Task ExportAsync(ExportFormat format)
    {
        BookSession? book = book_;
        if (book == null)
        {
            return;
        }
        if (book.Results.Count < book.Items.Count)
        {
            await ShowErrorAsync("Export", $"{book.Items.Count - book.Results.Count} pages are not recognized yet. " +
                                                    "Press \"Recognize all\" first.");
            return;
        }
        string ext = BookExporter.Extension(format);
        // The title goes into the book itself; left as the name of the file, the first heading of the book is used.
        if (bookTitle_ == defaultTitle_)
        {
            // Not given yet: the title found in the pages, if any.
            List<OcrPage> results = book.Results.OrderBy(r => r.Key).Select(r => r.Value).ToList();
            bookTitle_ = await Task.Run(() => TitleFinder.Find(results)) ?? defaultTitle_;
        }
        string suggested = bookTitle_;
        string? asked = await MessageDialog.AskText(this, "Export", "Title of the book", suggested);
        if (asked == null)
        {
            return;
        }
        string title = string.IsNullOrWhiteSpace(asked) ? defaultTitle_ : asked.Trim();
        var file = await Storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export",
            SuggestedFileName = SafeFileName(title) + ext,
            DefaultExtension = ext.TrimStart('.'),
            FileTypeChoices = [new FilePickerFileType(ext.TrimStart('.').ToUpperInvariant()) { Patterns = ["*" + ext] }],
        });
        if (file != null)
        {
            string path = LocalFiles.TargetPath(file);
            // A book of the server of the site is built there: it has the pages and the file, and cuts the pictures many
            // times faster than the one thread of the browser.
            string? serverId = Server != null && book.ServerId != null ? await book.ServerId : null;
            // The title as suggested (found in the pages) lets the server give the files it made when the recognition ended.
            bool keptTitle = title == defaultTitle_ || title == suggested;
            bool saved = serverId != null ? await SaveBookOnServerAsync(Server!, serverId, format, path, title, keptTitle)
                                          : await SaveBookAsync(book, format, path, title);
            if (saved)
            {
                await LocalFiles.DeliverAsync(file, path);
            }
        }
    }

    private async Task<bool> SaveBookOnServerAsync(IRemoteOcr server, string id, ExportFormat format, string path, string title,
                                                   bool keptTitle)
    {
        status_.Text = "Building the book on the server...";
        exportButton_.IsEnabled = false;
        try
        {
            var request = new ServerExport { Format = format, Title = title, PreferFoundTitle = keptTitle };
            ServerExportState state = await server.StartExportAsync(id, request, CancellationToken.None);
            int failures = 0;
            while (!state.Ready && state.Error == null)
            {
                status_.Text = compact_ ? $"Building on the server: {state.Done}/{state.Total}"
                                        : $"Building the book on the server: {state.Done} of {state.Total} pages";
                progress_.Value = 100.0 * state.Done / Math.Max(1, state.Total);
                await Task.Delay(TimeSpan.FromSeconds(1));
                try
                {
                    state = await server.ExportStateAsync(id, CancellationToken.None);
                    failures = 0;
                }
                catch (HttpRequestException) when (++failures < 15)
                {
                    // A busy server may miss an answer; the export goes on there.
                    await Task.Delay(TimeSpan.FromSeconds(2));
                }
            }
            if (state.Error != null)
            {
                throw new InvalidOperationException(state.Error);
            }
            status_.Text = "Downloading the book...";
            await server.DownloadExportAsync(id, path, CancellationToken.None);
            bookTitle_ = state.Title;
            status_.Text = $"Saved {Path.GetFileName(path)} ({state.Total} pages).";
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or IOException)
        {
            status_.Text = "";
            await ShowErrorAsync("Export failed", e.Message);
            return false;
        }
        finally
        {
            progress_.Value = 0;
            UpdateButtons();
        }
    }

    // The searchable PDF: the page images with the recognized text under them, all pages in one file. Pages that are not
    // recognized yet, or were recognized without the PDF, are recognized now.
    private async Task ExportPdfAsync()
    {
        BookSession? book = book_;
        if (book == null)
        {
            return;
        }
        var file = await Storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export",
            SuggestedFileName = SafeFileName(bookTitle_) + ".pdf",
            DefaultExtension = "pdf",
            FileTypeChoices = [new FilePickerFileType("PDF") { Patterns = ["*.pdf"] }],
        });
        if (file != null)
        {
            string path = LocalFiles.TargetPath(file);
            if (await SavePdfAsync(book, path))
            {
                await LocalFiles.DeliverAsync(file, path);
            }
        }
    }

    private async Task<bool> SavePdfAsync(BookSession book, string path)
    {
        if (!await RecognizeAllAsync(withPdf: true) || pageErrors_ > 0)
        {
            return false;
        }
        exportButton_.IsEnabled = false;
        try
        {
            status_.Text = "Writing the PDF...";
            int count = book.Items.Count;
            await Task.Run(() =>
            {
                var pdfs = new List<byte[]>();
                for (int i = 0; i < count; i++)
                {
                    pdfs.Add(book.Results[i].Pdf ?? throw new InvalidOperationException($"Page {i + 1} has no PDF."));
                }
                SearchablePdf.Save(pdfs, path);
            });
            // The PDF pages are big; they are not kept after the export.
            foreach (int index in book.Results.Keys.ToList())
            {
                book.Results[index] = book.Results[index] with { Pdf = null };
            }
            status_.Text = $"Saved {path} ({count} pages).";
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            status_.Text = "";
            await ShowErrorAsync("Export failed", e.Message);
            return false;
        }
        finally
        {
            UpdateButtons();
        }
    }

    // Builds the book from the recognized pages (headings, reflow, pictures, tables) and writes it.
    private async Task<bool> SaveBookAsync(BookSession book, ExportFormat format, string path, string title)
    {
        status_.Text = "Building the book...";
        exportButton_.IsEnabled = false;
        try
        {
            string[] codes = languages_.Length > 0 ? languages_.Split('+') : Array.Empty<string>();
            Book built = await Task.Run(() =>
            {
                var pages = new List<BuilderPage>();
                for (int i = 0; i < book.Items.Count; i++)
                {
                    int index = i;
                    pages.Add(new BuilderPage(book.Results[index], () => book.Source.GetPage(index)));
                }
                Book result = BookBuilder.Build(pages, new BuilderOptions { FallbackTitle = title, Languages = codes },
                                                (done, total) => Dispatcher.UIThread.Post(() =>
                                                {
                                                    status_.Text = $"Building the book: {done} of {total} pages";
                                                    progress_.Value = 100.0 * done / Math.Max(1, total);
                                                }));
                // The title that the user gave wins; the title of the builder (found in the pages, or the first heading) is used when it is still the
                // name of the file.
                string finalTitle = title != defaultTitle_ ? title : result.Title;
                result = result with { Title = finalTitle };
                BookExporter.Save(result, format, path);
                return result;
            });
            bookTitle_ = built.Title;
            status_.Text = $"Saved {path} ({built.Sections.Count} sections, {built.Pages.Count} pages).";
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            status_.Text = "";
            await ShowErrorAsync("Export failed", e.Message);
            return false;
        }
        finally
        {
            progress_.Value = 0;
            UpdateButtons();
        }
    }

    private static string SafeFileName(string name)
    {
        char[] bad = Path.GetInvalidFileNameChars();
        string clean = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        return clean.Length == 0 ? "book" : clean;
    }

    /// <summary>Stops the work in the background and frees the book; the window calls it when it is closed.</summary>
    public void Shutdown()
    {
        recognizeCancel_?.Cancel();
        CancelDetection();
        images_?.Dispose();
        book_?.Dispose();
    }
}
