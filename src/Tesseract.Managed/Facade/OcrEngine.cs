// The .NET facade (layer 2, M5.6 step B): one engine. No counterpart in upstream; it wraps one TessBaseApi.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Leptonica;
using Tesseract.CCMain;
using Tesseract.CCUtil;

namespace Tesseract;

/// <summary>
/// One recognition engine over an <see cref="OcrModel"/>. It wraps one <see cref="TessBaseApi"/> and is single threaded
/// like upstream: a second call while a call runs throws <see cref="InvalidOperationException"/>. For several threads use an
/// <see cref="OcrEnginePool"/>, or make one engine per thread over the same model.
/// </summary>
/// <remarks>
/// The async methods run the work on the thread pool (Task.Run); they do not use asynchronous I/O. The token is checked
/// between words of the recognition and the progress is the progress of the recognition (0 to 100). A cancelled call throws
/// <see cref="OperationCanceledException"/>. The engine holds no native resources; Dispose clears the state of the
/// <see cref="TessBaseApi"/>.
/// </remarks>
public sealed class OcrEngine : IDisposable
{
    private readonly TessBaseApi api_;
    private readonly OcrOptions options_;
    private readonly OcrLimits limits_;
    private int busy_;
    private bool disposed_;

    /// <summary>Makes an engine on a model.</summary>
    /// <param name="model">The model; any number of engines can use it.</param>
    /// <param name="options">The options; null for the defaults.</param>
    /// <exception cref="OcrException">The engine could not be started (for example an unknown variable).</exception>
    /// <exception cref="ArgumentException">A value of <see cref="OcrOptions.Limits"/> is not a limit (zero, negative).</exception>
    public OcrEngine(OcrModel model, OcrOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        options_ = options ?? new OcrOptions();
        ArgumentNullException.ThrowIfNull(options_.Limits, nameof(options));
        limits_ = options_.Limits;
        limits_.Validate();
        var variables = new List<KeyValuePair<string, string>>();
        foreach (KeyValuePair<string, string> variable in options_.Variables)
        {
            variables.Add(variable);
        }
        if (options_.SymbolChoices && !options_.Variables.ContainsKey("lstm_choice_mode"))
        {
            variables.Add(new KeyValuePair<string, string>("lstm_choice_mode", "2"));
        }
        if (options_.DropUnreliableLines && !options_.Variables.ContainsKey("textord_noise_rejrows"))
        {
            variables.Add(new KeyValuePair<string, string>("textord_noise_rejrows", "0"));
        }
        api_ = new TessBaseApi();
        int started;
        try
        {
            started = api_.Init(model.Model, null, variables);
        }
        catch (TessErrorException exception)
        {
            // upstream: ASSERT_HOST (a value of a variable that the code does not accept) aborts the process.
            api_.Dispose();
            throw new OcrException("The engine could not be started: " + exception.Message, exception);
        }
        if (started != 0)
        {
            api_.Dispose();
            throw new OcrException("The engine could not be started on the model (see the diagnostics of the engine).");
        }
        if (!options_.Variables.ContainsKey("tessedit_pageseg_mode"))
        {
            api_.SetPageSegMode(options_.PageSegMode);
        }
        if (options_.DropUnreliableLines)
        {
            api_.SetUnreliableLineFilter(UnreliableLineConfidence, UnreliableLineBlockLines);
        }
        if (options_.ColumnReadingOrder)
        {
            api_.SetColumnReadingOrder(true);
        }
    }

    // OcrOptions.DropUnreliableLines: the confidence below which a line is dropped, and the number of lines of a block of
    // flowing text whose lines are kept whatever their confidence. Chosen on the quality corpus (35 to 45 and 3 to 5 gave
    // the same error rates within 0.05%).
    private const int UnreliableLineConfidence = 40;
    private const int UnreliableLineBlockLines = 3;

    /// <summary>Recognizes an image.</summary>
    /// <param name="image">The image.</param>
    /// <returns>The page.</returns>
    public OcrPage Recognize(Pix image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return RunSync(api => SetPix(api, image), RecognizeWork(null, CancellationToken.None));
    }

    /// <summary>Recognizes an image file (any format of Leptonica.Managed; the first page of a TIFF).</summary>
    /// <param name="path">The path.</param>
    /// <returns>The page.</returns>
    /// <exception cref="OcrException">The file is not an image.</exception>
    /// <exception cref="OcrLimitExceededException">A limit of <see cref="OcrOptions.Limits"/> is exceeded.</exception>
    public OcrPage Recognize(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return RunSync(api => SetImageReducing(api, ReadFile(path)), RecognizeWork(null, CancellationToken.None));
    }

    /// <summary>Recognizes an encoded image (PNG, JPEG, TIFF and the other formats of Leptonica.Managed).</summary>
    /// <param name="encodedImage">The stream; it is read to the end.</param>
    /// <returns>The page.</returns>
    /// <exception cref="OcrException">The data is not an image.</exception>
    public OcrPage Recognize(Stream encodedImage)
    {
        ArgumentNullException.ThrowIfNull(encodedImage);
        return RunSync(api => SetImageReducing(api, ReadStream(encodedImage)), RecognizeWork(null, CancellationToken.None));
    }

    /// <summary>Recognizes raw pixels (TessBaseApi.SetImage with bytes).</summary>
    /// <param name="pixels">The pixels; they are copied.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="bytesPerPixel">1 for grey, 3 or 4 for color, 0 for a binary image with one bit per pixel.</param>
    /// <param name="stride">The bytes per line.</param>
    /// <returns>The page.</returns>
    public OcrPage Recognize(ReadOnlySpan<byte> pixels, int width, int height, int bytesPerPixel, int stride)
    {
        byte[] copy = CopyPixels(pixels, height, stride);
        return RunSync(api => SetRaw(api, copy, width, height, bytesPerPixel, stride),
                       RecognizeWork(null, CancellationToken.None));
    }

    /// <summary>Recognizes raw pixels of a known resolution.</summary>
    /// <param name="pixels">The pixels; they are copied.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="bytesPerPixel">1 for grey, 3 or 4 for color, 0 for a binary image with one bit per pixel (1 is white).</param>
    /// <param name="stride">The bytes per line.</param>
    /// <param name="resolution">
    /// The resolution of the pixels in pixels per inch, more than 0. With it the pixels are recognized as a Pix of that
    /// resolution would be: <see cref="OcrOptions.WorkingResolution"/> and <see cref="OcrOptions.CleanBackground"/> apply.
    /// Without it (the overload without this parameter) Tesseract takes raw pixels for 70 ppi.
    /// </param>
    /// <returns>The page.</returns>
    public OcrPage Recognize(ReadOnlySpan<byte> pixels, int width, int height, int bytesPerPixel, int stride, int resolution)
    {
        CheckResolution(resolution);
        byte[] copy = CopyPixels(pixels, height, stride);
        return RunSync(api => SetRaw(api, copy, width, height, bytesPerPixel, stride, resolution),
                       RecognizeWork(null, CancellationToken.None));
    }

    /// <summary>Recognizes an image on the thread pool.</summary>
    /// <param name="image">The image.</param>
    /// <param name="progress">Receives the progress, 0 to 100, on the thread of the recognition; null for none.</param>
    /// <param name="cancellationToken">Cancels the recognition; the task then throws <see cref="OperationCanceledException"/>.</param>
    /// <returns>The page.</returns>
    public Task<OcrPage> RecognizeAsync(Pix image, IProgress<int>? progress = null,
                                        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        return RunAsync(api => SetPix(api, image), RecognizeWork(progress, cancellationToken), cancellationToken);
    }

    /// <summary>Recognizes an image file on the thread pool (the file is read there too).</summary>
    /// <param name="path">The path.</param>
    /// <param name="progress">Receives the progress, 0 to 100; null for none.</param>
    /// <param name="cancellationToken">Cancels the recognition.</param>
    /// <returns>The page.</returns>
    public Task<OcrPage> RecognizeAsync(string path, IProgress<int>? progress = null,
                                        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        return RunAsync(api => SetImageReducing(api, ReadFile(path)), RecognizeWork(progress, cancellationToken),
                        cancellationToken);
    }

    /// <summary>Recognizes an encoded image on the thread pool (the stream is read there too).</summary>
    /// <param name="encodedImage">The stream; it is read to the end.</param>
    /// <param name="progress">Receives the progress, 0 to 100; null for none.</param>
    /// <param name="cancellationToken">Cancels the recognition.</param>
    /// <returns>The page.</returns>
    public Task<OcrPage> RecognizeAsync(Stream encodedImage, IProgress<int>? progress = null,
                                        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(encodedImage);
        return RunAsync(api => SetImageReducing(api, ReadStream(encodedImage)), RecognizeWork(progress, cancellationToken),
                        cancellationToken);
    }

    /// <summary>Recognizes raw pixels on the thread pool.</summary>
    /// <param name="pixels">The pixels; they are copied before the call returns.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="bytesPerPixel">1 for grey, 3 or 4 for color, 0 for a binary image with one bit per pixel.</param>
    /// <param name="stride">The bytes per line.</param>
    /// <param name="progress">Receives the progress, 0 to 100; null for none.</param>
    /// <param name="cancellationToken">Cancels the recognition.</param>
    /// <returns>The page.</returns>
    public Task<OcrPage> RecognizeAsync(ReadOnlyMemory<byte> pixels, int width, int height, int bytesPerPixel, int stride,
                                        IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        byte[] copy = CopyPixels(pixels.Span, height, stride);
        return RunAsync(api => SetRaw(api, copy, width, height, bytesPerPixel, stride),
                        RecognizeWork(progress, cancellationToken), cancellationToken);
    }

    /// <summary>Recognizes raw pixels of a known resolution on the thread pool.</summary>
    /// <param name="pixels">The pixels; they are copied before the call returns.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="bytesPerPixel">1 for grey, 3 or 4 for color, 0 for a binary image with one bit per pixel (1 is white).</param>
    /// <param name="stride">The bytes per line.</param>
    /// <param name="resolution">
    /// The resolution of the pixels in pixels per inch, more than 0. With it the pixels are recognized as a Pix of that
    /// resolution would be: <see cref="OcrOptions.WorkingResolution"/> and <see cref="OcrOptions.CleanBackground"/> apply.
    /// Without it (the overload without this parameter) Tesseract takes raw pixels for 70 ppi.
    /// </param>
    /// <param name="progress">Receives the progress, 0 to 100; null for none.</param>
    /// <param name="cancellationToken">Cancels the recognition.</param>
    /// <returns>The page.</returns>
    public Task<OcrPage> RecognizeAsync(ReadOnlyMemory<byte> pixels, int width, int height, int bytesPerPixel, int stride,
                                        int resolution, IProgress<int>? progress = null,
                                        CancellationToken cancellationToken = default)
    {
        CheckResolution(resolution);
        byte[] copy = CopyPixels(pixels.Span, height, stride);
        return RunAsync(api => SetRaw(api, copy, width, height, bytesPerPixel, stride, resolution),
                        RecognizeWork(progress, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Analyzes the layout of an image without recognizing the words (TessBaseApi.AnalyseLayout): the blocks, paragraphs
    /// and lines with their boxes, types, polygons, orientation and baselines, in the coordinates of the image, much faster
    /// than <see cref="Recognize(Pix)"/>.
    /// </summary>
    /// <remarks>
    /// The page has the blocks and lines that <see cref="Recognize(Pix)"/> finds with the same options, but its
    /// <see cref="OcrPage.Text"/> is empty, its lines have no words, an empty text and confidence 0, its mean confidence is
    /// 0 and it has no outputs (<see cref="OcrOptions.Outputs"/> is not used). <see cref="OcrOptions.Region"/>,
    /// <see cref="OcrOptions.SourceResolution"/>, <see cref="OcrOptions.WorkingResolution"/>,
    /// <see cref="OcrOptions.CleanBackground"/> and <see cref="OcrOptions.ColumnReadingOrder"/> apply as in a recognition.
    /// Some parts of the result depend on the recognition and can differ from those of <see cref="Recognize(Pix)"/>: the
    /// paragraphs (by default Tesseract finds them again from the recognized text, here they come from the layout), the
    /// lines that <see cref="OcrOptions.DropUnreliableLines"/> drops after the recognition (they are kept here), and the
    /// boxes of lines, paragraphs and blocks where the recognition drops or changes the words they are made of.
    /// <see cref="OcrLimits.PageTimeout"/> does not apply: the layout analysis has no deadline.
    /// </remarks>
    /// <param name="image">The image.</param>
    /// <returns>The page without words.</returns>
    /// <exception cref="OcrException">The layout analysis failed.</exception>
    public OcrPage Analyze(Pix image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return RunSync(api => SetPix(api, image), AnalyzeWork);
    }

    /// <summary>Analyzes the layout of an image file without recognizing the words; see <see cref="Analyze(Pix)"/>.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The page without words.</returns>
    /// <exception cref="OcrException">The file is not an image, or the layout analysis failed.</exception>
    /// <exception cref="OcrLimitExceededException">A limit of <see cref="OcrOptions.Limits"/> is exceeded.</exception>
    public OcrPage Analyze(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return RunSync(api => SetImageReducing(api, ReadFile(path)), AnalyzeWork);
    }

    /// <summary>Analyzes the layout of an encoded image without recognizing the words; see <see cref="Analyze(Pix)"/>.</summary>
    /// <param name="encodedImage">The stream; it is read to the end.</param>
    /// <returns>The page without words.</returns>
    /// <exception cref="OcrException">The data is not an image, or the layout analysis failed.</exception>
    public OcrPage Analyze(Stream encodedImage)
    {
        ArgumentNullException.ThrowIfNull(encodedImage);
        return RunSync(api => SetImageReducing(api, ReadStream(encodedImage)), AnalyzeWork);
    }

    /// <summary>Analyzes the layout of raw pixels without recognizing the words; see <see cref="Analyze(Pix)"/>.</summary>
    /// <param name="pixels">The pixels; they are copied.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="bytesPerPixel">1 for grey, 3 or 4 for color, 0 for a binary image with one bit per pixel.</param>
    /// <param name="stride">The bytes per line.</param>
    /// <returns>The page without words.</returns>
    public OcrPage Analyze(ReadOnlySpan<byte> pixels, int width, int height, int bytesPerPixel, int stride)
    {
        byte[] copy = CopyPixels(pixels, height, stride);
        return RunSync(api => SetRaw(api, copy, width, height, bytesPerPixel, stride), AnalyzeWork);
    }

    /// <summary>Analyzes the layout of raw pixels of a known resolution; see <see cref="Analyze(Pix)"/>.</summary>
    /// <param name="pixels">The pixels; they are copied.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="bytesPerPixel">1 for grey, 3 or 4 for color, 0 for a binary image with one bit per pixel (1 is white).</param>
    /// <param name="stride">The bytes per line.</param>
    /// <param name="resolution">
    /// The resolution of the pixels in pixels per inch, more than 0. With it the pixels are recognized as a Pix of that
    /// resolution would be: <see cref="OcrOptions.WorkingResolution"/> and <see cref="OcrOptions.CleanBackground"/> apply.
    /// Without it (the overload without this parameter) Tesseract takes raw pixels for 70 ppi.
    /// </param>
    /// <returns>The page without words.</returns>
    public OcrPage Analyze(ReadOnlySpan<byte> pixels, int width, int height, int bytesPerPixel, int stride, int resolution)
    {
        CheckResolution(resolution);
        byte[] copy = CopyPixels(pixels, height, stride);
        return RunSync(api => SetRaw(api, copy, width, height, bytesPerPixel, stride, resolution), AnalyzeWork);
    }

    /// <summary>Analyzes the layout of an image on the thread pool; see <see cref="Analyze(Pix)"/>.</summary>
    /// <param name="image">The image.</param>
    /// <param name="cancellationToken">
    /// Cancels the call before the layout analysis starts or after it ends (the analysis itself is not interrupted); the task
    /// then throws <see cref="OperationCanceledException"/>.
    /// </param>
    /// <returns>The page without words.</returns>
    public Task<OcrPage> AnalyzeAsync(Pix image, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        return RunAsync(api => SetPix(api, image), AnalyzeWorkUntil(cancellationToken), cancellationToken);
    }

    /// <summary>Analyzes the layout of an image file on the thread pool (the file is read there too).</summary>
    /// <param name="path">The path.</param>
    /// <param name="cancellationToken">Cancels the call before the layout analysis starts or after it ends.</param>
    /// <returns>The page without words.</returns>
    public Task<OcrPage> AnalyzeAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        return RunAsync(api => SetImageReducing(api, ReadFile(path)), AnalyzeWorkUntil(cancellationToken),
                        cancellationToken);
    }

    /// <summary>Analyzes the layout of an encoded image on the thread pool (the stream is read there too).</summary>
    /// <param name="encodedImage">The stream; it is read to the end.</param>
    /// <param name="cancellationToken">Cancels the call before the layout analysis starts or after it ends.</param>
    /// <returns>The page without words.</returns>
    public Task<OcrPage> AnalyzeAsync(Stream encodedImage, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(encodedImage);
        return RunAsync(api => SetImageReducing(api, ReadStream(encodedImage)), AnalyzeWorkUntil(cancellationToken),
                        cancellationToken);
    }

    /// <summary>Analyzes the layout of raw pixels on the thread pool.</summary>
    /// <param name="pixels">The pixels; they are copied before the call returns.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="bytesPerPixel">1 for grey, 3 or 4 for color, 0 for a binary image with one bit per pixel.</param>
    /// <param name="stride">The bytes per line.</param>
    /// <param name="cancellationToken">Cancels the call before the layout analysis starts or after it ends.</param>
    /// <returns>The page without words.</returns>
    public Task<OcrPage> AnalyzeAsync(ReadOnlyMemory<byte> pixels, int width, int height, int bytesPerPixel, int stride,
                                      CancellationToken cancellationToken = default)
    {
        byte[] copy = CopyPixels(pixels.Span, height, stride);
        return RunAsync(api => SetRaw(api, copy, width, height, bytesPerPixel, stride), AnalyzeWorkUntil(cancellationToken),
                        cancellationToken);
    }

    /// <summary>Analyzes the layout of raw pixels of a known resolution on the thread pool.</summary>
    /// <param name="pixels">The pixels; they are copied before the call returns.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="bytesPerPixel">1 for grey, 3 or 4 for color, 0 for a binary image with one bit per pixel (1 is white).</param>
    /// <param name="stride">The bytes per line.</param>
    /// <param name="resolution">
    /// The resolution of the pixels in pixels per inch, more than 0. With it the pixels are recognized as a Pix of that
    /// resolution would be: <see cref="OcrOptions.WorkingResolution"/> and <see cref="OcrOptions.CleanBackground"/> apply.
    /// Without it (the overload without this parameter) Tesseract takes raw pixels for 70 ppi.
    /// </param>
    /// <param name="cancellationToken">Cancels the call before the layout analysis starts or after it ends.</param>
    /// <returns>The page without words.</returns>
    public Task<OcrPage> AnalyzeAsync(ReadOnlyMemory<byte> pixels, int width, int height, int bytesPerPixel, int stride,
                                      int resolution, CancellationToken cancellationToken = default)
    {
        CheckResolution(resolution);
        byte[] copy = CopyPixels(pixels.Span, height, stride);
        return RunAsync(api => SetRaw(api, copy, width, height, bytesPerPixel, stride, resolution),
                        AnalyzeWorkUntil(cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Recognizes the pages of an image file one by one, for example a multi-page TIFF. The work is done by
    /// TessBaseApi.ProcessPages on the thread pool and every page is given to the caller as soon as it is ready. The engine
    /// is busy until the enumeration ends. <see cref="OcrOptions.Region"/> and <see cref="OcrOptions.SourceResolution"/> are
    /// not applied (ProcessPages sets the image of every page itself); the token is checked between pages.
    /// </summary>
    /// <param name="multiPageTiff">The path of the file.</param>
    /// <param name="cancellationToken">Stops the enumeration after the page that is being recognized.</param>
    /// <returns>The pages in the order of the file.</returns>
    /// <exception cref="OcrException">The file cannot be read as an image or a page fails.</exception>
    /// <exception cref="OcrLimitExceededException">
    /// The file has more than <see cref="OcrLimits.MaxPages"/> pages (or lines, for a list of files), a page is larger than
    /// the image limits, or a page takes longer than <see cref="OcrLimits.PageTimeout"/>. The pages and their sizes are
    /// checked before the first page is recognized.
    /// </exception>
    public async IAsyncEnumerable<OcrPage> RecognizePagesAsync(
        string multiPageTiff, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(multiPageTiff);
        Enter();
        try
        {
            CheckPages(multiPageTiff);
        }
        catch
        {
            Exit();
            throw;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task? worker = null;
        try
        {
            var channel = Channel.CreateBounded<OcrPage>(1);
            CancellationToken token = linked.Token;
            worker = Task.Run(() =>
            {
                try
                {
                    using var collector = new PageCollector(options_, channel.Writer, token);
                    int timeout = limits_.PageTimeoutMilliseconds;
                    if (!api_.ProcessPages(multiPageTiff, null, timeout, collector))
                    {
                        token.ThrowIfCancellationRequested();
                        // ProcessPages gives no reason: a failure after the time of one page is the deadline.
                        if (timeout > 0 && collector.PageMilliseconds >= timeout)
                        {
                            throw new OcrLimitExceededException(OcrLimit.PageTimeout, collector.PageMilliseconds, timeout);
                        }
                        throw new OcrException("The pages of " + multiPageTiff + " could not be recognized.");
                    }
                    channel.Writer.TryComplete();
                }
                catch (TessErrorException exception)
                {
                    // upstream: ASSERT_HOST aborts the process.
                    channel.Writer.TryComplete(new OcrException("The recognition failed: " + exception.Message, exception));
                }
                catch (NotImplementedException exception)
                {
                    channel.Writer.TryComplete(new OcrException("The variables ask for a mode that this engine does not have: " + exception.Message, exception));
                }
                catch (Exception exception)
                {
                    channel.Writer.TryComplete(exception);
                }
            });
            await foreach (OcrPage page in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return page;
            }
        }
        finally
        {
            linked.Cancel();
            if (worker != null)
            {
                await worker.ConfigureAwait(false);
            }
            api_.Clear();
            Exit();
        }
    }

    /// <summary>
    /// Clears the state of the engine. Later calls throw <see cref="ObjectDisposedException"/>. If a call is still running,
    /// its own end clears the state; the engine holds managed memory only, so nothing leaks.
    /// </summary>
    public void Dispose()
    {
        disposed_ = true;
        if (Interlocked.CompareExchange(ref busy_, 1, 0) == 0)
        {
            api_.Dispose();
        }
    }

    // The renderer that ProcessPages calls for every page; it makes the OcrPage and hands it on.
    private sealed class PageCollector : TessResultRenderer
    {
        private readonly OcrOptions options_;
        private readonly ChannelWriter<OcrPage> writer_;
        private readonly CancellationToken token_;
        private long pageStarted_ = Stopwatch.GetTimestamp();

        // The time since the last page was handed on (or since the start): what the page that failed has used.
        internal long PageMilliseconds => (long)Stopwatch.GetElapsedTime(pageStarted_).TotalMilliseconds;

        internal PageCollector(OcrOptions options, ChannelWriter<OcrPage> writer, CancellationToken token)
            : base("txt")
        {
            options_ = options;
            writer_ = writer;
            token_ = token;
        }

        protected override bool AddImageHandler(TessBaseApi api)
        {
            token_.ThrowIfCancellationRequested();
            OcrPage page = OcrPageBuilder.Build(api, options_, ImageNum);
            writer_.WriteAsync(page, token_).AsTask().GetAwaiter().GetResult();
            pageStarted_ = Stopwatch.GetTimestamp();
            return true;
        }
    }

    private static byte[] CopyPixels(ReadOnlySpan<byte> pixels, int height, int stride)
    {
        if (height <= 0 || stride <= 0 || pixels.Length < (long)height * stride)
        {
            throw new ArgumentException("The pixels are smaller than height * stride.", nameof(pixels));
        }
        return pixels.ToArray();
    }

    private void SetPix(TessBaseApi api, Pix image)
    {
        limits_.CheckImage(image.Width, image.Height);
        SetImageReducing(api, image);
    }

    // SetImage, or with OcrOptions.WorkingResolution an image reduced by an integer factor (no reduction with
    // OcrOptions.Region). The results stay in the coordinates of the given image.
    private void SetImageReducing(TessBaseApi api, Pix image)
    {
        int factor = ReductionFactor(image);
        if (factor < 2 && !options_.CleanBackground)
        {
            api.SetImage(image);
            return;
        }
        Pix reduced = factor < 2 ? image : Reduce(image, factor);
        if (options_.CleanBackground)
        {
            reduced = CleanBackground(reduced);
        }
        api.SetImageReduced(image, reduced, factor, options_.CleanBackground);
    }

    // The largest dark speck (width and height, in pixels at 300 ppi) that CleanBackground drops, and the margin kept around
    // the ink. 4 also dropped the periods of a 300 ppi book; 2 drops the dust of old paper and keeps them.
    private const int SpeckSize = 2;
    private const int InkMargin = 1;

    // OcrOptions.CleanBackground: a grey page whose background is plain white. The page is binarized with one Otsu
    // threshold; the dark components no wider and no taller than a speck are dropped; every pixel outside what is left
    // (grown by InkMargin, so that the grey edges of the letters stay) becomes white. Halftone pictures stay as they are:
    // cleaned, a picture turns into dots that the layout takes for text.
    internal static Pix CleanBackground(Pix image)
    {
        int resolution = image.YRes > 0 ? image.YRes : 300;
        int speck = Math.Max(1, (int)Math.Ceiling(SpeckSize * resolution / 300.0 - 0.01));
        Pix grey = image.Depth == 8 && image.Colormap == null ? Pix.Copy(null, image) : image.ConvertTo8(false);
        grey.OtsuAdaptiveThreshold(grey.Width, grey.Height, 0, 0, 0.1f, out _, out Pix binary);
        Pix kept = binary.SelectBySize(speck, speck, 8, L.L_SELECT_IF_EITHER, L.L_SELECT_IF_GT, out _);
        Pix ink = Pix.DilateBrick(null, kept, 2 * InkMargin + 1, 2 * InkMargin + 1);
        Pix background = Pix.Invert(null, ink);
        if (binary.Width >= 100 && binary.Height >= 100)
        {
            Pix halftone = binary.GenerateHalftoneMask(out bool found, null);
            if (found)
            {
                Pix.Subtract(background, background, Pix.DilateBrick(null, halftone, 21, 21));
            }
        }
        grey.SetMasked(background, 255);
        grey.XRes = image.XRes;
        grey.YRes = image.YRes;
        return grey;
    }

    private int ReductionFactor(Pix image)
    {
        if (options_.WorkingResolution is not int target || target <= 0 || options_.Region != null)
        {
            return 1;
        }
        int resolution = options_.SourceResolution ?? Math.Max(image.XRes, image.YRes);
        if (resolution <= 0)
        {
            return 1;
        }
        // The factor closest to the target, then smaller until the result is at least 80% of the target.
        int factor = (int)Math.Round((double)resolution / target, MidpointRounding.AwayFromZero);
        while (factor > 1 && resolution < 0.8 * target * factor)
        {
            factor--;
        }
        return Math.Max(1, factor);
    }

    // The image reduced by factor: grey and color by area averaging, binary to grey (the network reads grey).
    private static Pix Reduce(Pix image, int factor)
    {
        float scale = 1f / factor;
        Pix source = image;
        if (image.Colormap != null)
        {
            source = image.RemoveColormap(L.REMOVE_CMAP_BASED_ON_SRC);
        }
        Pix reduced = source.Depth switch
        {
            1 => source.ScaleToGray(scale),
            8 or 32 => factor == 2 ? source.ScaleAreaMap2() : source.ScaleAreaMap(scale, scale),
            _ => source.Scale(scale, scale),
        };
        reduced.XRes = Math.Max(1, image.XRes / factor);
        reduced.YRes = Math.Max(1, image.YRes / factor);
        return reduced;
    }

    private void SetRaw(TessBaseApi api, byte[] pixels, int width, int height, int bytesPerPixel, int stride)
    {
        limits_.CheckImage(width, height);
        api.SetImage(pixels, width, height, bytesPerPixel, stride);
    }

    // Raw pixels of a known resolution: the image Tesseract would make of them, with that resolution, set as a Pix is.
    private void SetRaw(TessBaseApi api, byte[] pixels, int width, int height, int bytesPerPixel, int stride, int resolution)
    {
        limits_.CheckImage(width, height);
        Pix image = ImageThresholder.PixFromRaw(pixels, width, height, bytesPerPixel, stride);
        image.XRes = resolution;
        image.YRes = resolution;
        SetImageReducing(api, image);
    }

    internal static void CheckResolution(int resolution) =>
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(resolution);

    // The size of an image in the header of an encoded image or a file, checked before the image is decoded. A header that
    // cannot be read is not an error here: the decoder reports it.
    private void CheckHeader(string? path, ReadOnlySpan<byte> data)
    {
        int width;
        int height;
        try
        {
            if (path != null)
            {
                Pix.ReadHeader(path, out _, out width, out height, out _, out _, out _);
            }
            else
            {
                Pix.ReadHeaderMem(data, out _, out width, out height, out _, out _, out _);
            }
        }
        catch (Exception exception) when (IsDecoderError(exception))
        {
            return;
        }
        limits_.CheckImage(width, height);
    }

    // The errors of the decoders of Leptonica.Managed for data that is not an image (see DecodeGuard).
    private static bool IsDecoderError(Exception exception)
    {
        return DecodeGuard.IsFailure(exception);
    }

    private Pix ReadFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new FileNotFoundException("The image file does not exist.", path);
        }
        limits_.CheckBytes(OcrLimit.InputBytes, info.Length, Math.Min(limits_.MaxInputBytes, OcrLimits.MaxArrayBytes));
        CheckHeader(path, default);
        Pix pix;
        try
        {
            pix = Pix.Read(path);
        }
        catch (Exception exception) when (IsDecoderError(exception))
        {
            throw new OcrException("The file is not an image that can be read: " + path, exception);
        }
        limits_.CheckImage(pix.Width, pix.Height);
        return pix;
    }

    private Pix ReadStream(Stream stream)
    {
        long allowed = Math.Min(limits_.MaxInputBytes, OcrLimits.MaxArrayBytes);
        using var copy = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (copy.Length + count > allowed)
            {
                throw new OcrLimitExceededException(OcrLimit.InputBytes, copy.Length + count, allowed);
            }
            copy.Write(buffer, 0, count);
        }
        ReadOnlySpan<byte> data = copy.GetBuffer().AsSpan(0, (int)copy.Length);
        CheckHeader(null, data);
        Pix pix;
        try
        {
            pix = Pix.ReadMem(data);
        }
        catch (Exception exception) when (IsDecoderError(exception))
        {
            throw new OcrException("The data is not an image that can be read.", exception);
        }
        limits_.CheckImage(pix.Width, pix.Height);
        return pix;
    }

    // The pages of a file for ProcessPages (a TIFF, an image or a list of image files), checked against the limits before
    // any page is decoded: the number of pages and the size of every image.
    private static IEnumerable<string> ReadLinesOrNothing(string path)
    {
        try
        {
            return File.ReadAllLines(path);
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    private void CheckPages(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            return;
        }
        limits_.CheckBytes(OcrLimit.InputBytes, info.Length, Math.Min(limits_.MaxInputBytes, OcrLimits.MaxArrayBytes));
        int count;
        using (FileStream stream = File.OpenRead(path))
        {
            if (DecodeGuard.Try(() => Pix.FileFormatIsTiff(stream), false))
            {
                count = 0;
                int found = 0;
                DecodeGuard.Try(() =>
                {
                    Pix.TiffGetCount(stream, out found);
                    return true;
                }, false);
                count = found;
                limits_.CheckBytes(OcrLimit.Pages, count, limits_.MaxPages);
                for (int n = 0; n < count; n++)
                {
                    int width;
                    int height;
                    try
                    {
                        Pix.ReadHeaderTiff(path, n, out width, out height, out _, out _, out _, out _, out _);
                    }
                    catch (Exception exception) when (IsDecoderError(exception))
                    {
                        return;
                    }
                    limits_.CheckImage(width, height);
                }
                return;
            }
        }
        try
        {
            Pix.ReadHeader(path, out _, out int imageWidth, out int imageHeight, out _, out _, out _);
            limits_.CheckImage(imageWidth, imageHeight);
            return;
        }
        catch (Exception exception) when (IsDecoderError(exception))
        {
            // Not an image: the file is a list of image files, one per line.
        }
        int listed = 0;
        foreach (string line in ReadLinesOrNothing(path))
        {
            string name = line.Trim();
            if (name.Length == 0)
            {
                continue;
            }
            listed++;
            limits_.CheckBytes(OcrLimit.Pages, listed, limits_.MaxPages);
            if (File.Exists(name))
            {
                CheckHeader(name, default);
            }
        }
    }

    // The guard against concurrent use: one call at a time.
    private void Enter()
    {
        ObjectDisposedException.ThrowIf(disposed_, this);
        if (Interlocked.CompareExchange(ref busy_, 1, 0) != 0)
        {
            throw new InvalidOperationException("An OcrEngine runs one recognition at a time; use an OcrEnginePool for several.");
        }
    }

    private void Exit()
    {
        Volatile.Write(ref busy_, 0);
    }

    // What a call does with the image once it is set: a recognition or the layout analysis alone.
    private delegate OcrPage PageWork();

    private OcrPage RunSync(Action<TessBaseApi> setImage, PageWork work)
    {
        Enter();
        try
        {
            return Execute(setImage, work, CancellationToken.None);
        }
        finally
        {
            Exit();
        }
    }

    private Task<OcrPage> RunAsync(Action<TessBaseApi> setImage, PageWork work, CancellationToken token)
    {
        try
        {
            Enter();
        }
        catch (Exception exception)
        {
            return Task.FromException<OcrPage>(exception);
        }
        if (token.IsCancellationRequested)
        {
            Exit();
            return Task.FromCanceled<OcrPage>(token);
        }
        return Task.Run(() =>
        {
            try
            {
                return Execute(setImage, work, token);
            }
            finally
            {
                Exit();
            }
        });
    }

    // One call on one image: the image and the options that come with it are set, the work is done and the state is
    // cleared.
    private OcrPage Execute(Action<TessBaseApi> setImage, PageWork work, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            setImage(api_);
            if (options_.SourceResolution is int resolution)
            {
                api_.SetSourceResolution(resolution);
            }
            if (options_.Region is OcrRect region)
            {
                api_.SetRectangle(region.Left, region.Top, region.Width, region.Height);
            }
            return work();
        }
        catch (TessErrorException exception)
        {
            // upstream: ASSERT_HOST (an inconsistency, for example a value of a variable that the code does not accept)
            // aborts the process.
            throw new OcrException("The recognition failed: " + exception.Message, exception);
        }
        catch (NotImplementedException exception)
        {
            // A variable asks for what is not ported (the training mode, multi-column recognition of textord_auto_columns).
            throw new OcrException("The variables ask for a mode that this engine does not have: " + exception.Message, exception);
        }
        finally
        {
            api_.Clear();
        }
    }

    // The layout analysis of the image that is set, without recognition.
    private OcrPage AnalyzeWork()
    {
        if (api_.AnalyseLayoutForFacade(out PageIterator? layout) != 0)
        {
            throw new OcrException("The layout analysis failed.");
        }
        return OcrPageBuilder.BuildLayout(api_, layout);
    }

    // AnalyzeWork with the token checked after the analysis: the analysis has no monitor to stop it.
    private PageWork AnalyzeWorkUntil(CancellationToken token)
    {
        return () =>
        {
            OcrPage page = AnalyzeWork();
            token.ThrowIfCancellationRequested();
            return page;
        };
    }

    private PageWork RecognizeWork(IProgress<int>? progress, CancellationToken token)
    {
        return () => RecognizeImage(progress, token);
    }

    // The recognition of the image that is set, with the monitor for the token and the progress.
    private OcrPage RecognizeImage(IProgress<int>? progress, CancellationToken token)
    {
        ETEXT_DESC? monitor = null;
        int lastProgress = -1;
        int timeout = limits_.PageTimeoutMilliseconds;
        long started = Stopwatch.GetTimestamp();
        if (progress != null || token.CanBeCanceled || timeout > 0)
        {
            monitor = new ETEXT_DESC();
            if (timeout > 0)
            {
                // The deadline of upstream: checked before every word, the rest of the words are given up.
                monitor.set_deadline_msecs(timeout);
            }
            if (token.CanBeCanceled)
            {
                monitor.cancel = (_, _) => token.IsCancellationRequested;
            }
            if (progress != null)
            {
                monitor.progress_callback = (value, _, _, _, _) =>
                {
                    if (value != lastProgress)
                    {
                        lastProgress = value;
                        progress.Report(value);
                    }
                    return true;
                };
            }
        }
        int result = api_.Recognize(monitor);
        token.ThrowIfCancellationRequested();
        if (result < 0)
        {
            if (timeout > 0 && monitor != null && monitor.deadline_exceeded())
            {
                throw new OcrLimitExceededException(OcrLimit.PageTimeout,
                                                    (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, timeout);
            }
            throw new OcrException("Recognition failed.");
        }
        if (progress != null && lastProgress != 100)
        {
            progress.Report(100);
        }
        return OcrPageBuilder.Build(api_, options_, 0);
    }
}
