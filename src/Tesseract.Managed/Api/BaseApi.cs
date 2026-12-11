// Port of Tesseract 5.5.5 src/api/baseapi.cpp and include/tesseract/baseapi.h, TessBaseAPI as TessBaseApi.
// M2.12 contains the LSTM recognition subset; M5.1 adds remaining supported public API members.
//
// Ported: Version, SetInputName, SetOutputName, SetVariable, SetDebugVariable, variable getters, Init (datapath form),
// InitForAnalysePage, language accessors, config readers, PrintVariables, SetPageSegMode, GetPageSegMode, SetImage,
// SetInputImage, input metadata accessors, SetSourceResolution, SetRectangle, GetThresholdedImage, TesseractRect,
// AnalyseLayout, component and box/UNLV output, GetTextDirection, GetGradient, TextLength, Recognize,
// GetIterator, GetMutableIterator, GetLTRIterator, GetUTF8Text, GetTSVText, hOCR / ALTO / PAGE / WordStr / LSTM box
// renderers, MeanTextConf, AllWordConfidences, Clear, End, IsValidWord, IsValidCharacter, dictionary accessors,
// SetDictFunc, SetProbabilityInContextFunc, set_min_orientation_margin, ClearPersistentCache, ProcessPages, and
// internal members InternalSetImage, Threshold, FindLines and ClearResults.
//
// Not ported, and why:
// - ProcessPages does not support URL or stdin streaming because the managed API has no CURL or native FILE stream
//   interface. Its filesystem image, TIFF and file-list paths are ported.
// - GetBlockTextOrientations returns rotations already present in the block list (set by AutoPageSeg, M4.12).
// - PrintFontsTable is under #ifndef DISABLED_LEGACY_ENGINE. DetectOrientationScript, DetectOS, GetOsdText,
//   AdaptToWordStr and ClearAdaptiveClassifier are legacy-engine-only. ScrollView output is omitted.
// - Init from a memory buffer or with a FileReader is not ported. RecognizeMultiColumn (textord_auto_columns) throws
//   NotImplementedException: it belongs to the multi-column recognition of Recognize (a separate feature, off by default), not to the layout analysis of AutoPageSeg.
// - The alpha-channel removal of PNG input in SetImage(Pix) is not available because Leptonica.Managed Pix has no
//   input format. Managed objects are collected; End and Dispose free the upstream-owned state.
//
// Notes on fidelity:
// - Text results are UTF-8: GetUTF8TextBytes and GetTSVTextBytes correspond to the upstream char pointers.
// - AllWordConfidences omits upstream's terminating -1.
// - Iterator members are internal because their signatures use internal engine types.
// - Init with another datapath, language or engine mode forgets the image and results.

using System;
using System.Collections.Generic;
using System.Text;
using Leptonica;
using Tesseract.CCMain;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>;
using TessEngine = Tesseract.CCMain.Tesseract;

namespace Tesseract;

/// <summary>
/// The Tesseract API (baseapi.h: TessBaseAPI), the subset of M2.12: recognition of one image with the LSTM engine and
/// the text, TSV and layout renderers. Not thread safe: one instance per thread.
/// </summary>
public sealed partial class TessBaseApi : IDisposable
{
    // baseapi.cpp: kMinRectSize is not used here. The credible resolutions of baseapi.cpp (Threshold).
    private const int kMinCredibleResolution = 70;
    private const int kMaxCredibleResolution = 2400;

    private TessEngine? tesseract_;
    private ImageThresholder? thresholder_;
    private BLOCK_LIST? block_list_;
    private PAGE_RES? page_res_;
    private List<ParagraphModel>? paragraph_models_;
    private string input_file_ = string.Empty;
    private string output_file_ = string.Empty;
    private string datapath_ = string.Empty;
    private string language_ = string.Empty;
    private OcrEngineMode last_oem_requested_ = OcrEngineMode.OEM_DEFAULT;
    private bool recognition_done_;

    // baseapi.h: rect_left_, rect_top_, rect_width_, rect_height_, image_width_, image_height_ (set by Threshold).
    internal int rect_left_;
    internal int rect_top_;
    internal int rect_width_;
    internal int rect_height_;
    internal int image_width_;
    internal int image_height_;

    // A seam for the tests: when set, FindLines calls it instead of Tesseract::SegmentPage (the tests use it for
    // the page layout stages that are not ported yet). Always null in the library.
    internal Func<TessBaseApi, int>? SegmentPageHook;

    /// <summary>Makes an API object that has no engine and no image (TessBaseAPI::TessBaseAPI).</summary>
    public TessBaseApi()
    {
    }

    // The engine, the thresholder and the results, for the tests.
    internal TessEngine? Tess => tesseract_;

    internal string InputName => input_file_;

    internal ImageThresholder? Thresholder => thresholder_;

    internal BLOCK_LIST? BlockList => block_list_;

    internal PAGE_RES? PageRes => page_res_;

    /// <summary>The version of Tesseract that this port follows (baseapi.cpp: TessBaseAPI::Version).</summary>
    /// <returns>The version string, for example "5.5.5".</returns>
    public static string Version()
    {
        return UpstreamInfo.Version;
    }

    /// <summary>Sets the name of the input file. Needed only for training and loading a UNLV zone file.</summary>
    /// <param name="name">The name; null for none.</param>
    public void SetInputName(string? name)
    {
        input_file_ = name ?? string.Empty;
    }

    /// <summary>Sets the name of the output files. Needed only for debugging.</summary>
    /// <param name="name">The name; null for none.</param>
    public void SetOutputName(string? name)
    {
        output_file_ = name ?? string.Empty;
    }

    // baseapi.cpp: TessBaseAPI::SetVariable creates the engine when there is none.
    private TessEngine EnsureEngine()
    {
        if (tesseract_ == null)
        {
            tesseract_ = new TessEngine(new LstmParams());
        }
        return tesseract_;
    }

    /// <summary>Sets a parameter (not an init-only one) by name (baseapi.cpp: TessBaseAPI::SetVariable).</summary>
    /// <param name="name">The name of the parameter.</param>
    /// <param name="value">The new value as text.</param>
    /// <returns>True if the parameter exists and the value was set.</returns>
    public bool SetVariable(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        return EnsureEngine().Params.SetVariable(name, value);
    }

    /// <summary>Gets the value of an integer parameter (baseapi.cpp: TessBaseAPI::GetIntVariable).</summary>
    /// <param name="name">The name of the parameter.</param>
    /// <param name="value">The value, or 0 if there is no such parameter.</param>
    /// <returns>True if the parameter exists.</returns>
    public bool GetIntVariable(string name, out int value)
    {
        if (tesseract_ == null)
        {
            value = 0;
            return false;
        }
        return tesseract_.Params.GetIntVariable(name, out value);
    }

    /// <summary>Gets the value of a boolean parameter (baseapi.cpp: TessBaseAPI::GetBoolVariable).</summary>
    /// <param name="name">The name of the parameter.</param>
    /// <param name="value">The value, or false if there is no such parameter.</param>
    /// <returns>True if the parameter exists.</returns>
    public bool GetBoolVariable(string name, out bool value)
    {
        if (tesseract_ == null)
        {
            value = false;
            return false;
        }
        return tesseract_.Params.GetBoolVariable(name, out value);
    }

    /// <summary>Gets the value of a double parameter (baseapi.cpp: TessBaseAPI::GetDoubleVariable).</summary>
    /// <param name="name">The name of the parameter.</param>
    /// <param name="value">The value, or 0 if there is no such parameter.</param>
    /// <returns>True if the parameter exists.</returns>
    public bool GetDoubleVariable(string name, out double value)
    {
        if (tesseract_ == null)
        {
            value = 0.0;
            return false;
        }
        return tesseract_.Params.GetDoubleVariable(name, out value);
    }

    /// <summary>Gets the value of a string parameter (baseapi.cpp: TessBaseAPI::GetStringVariable).</summary>
    /// <param name="name">The name of the parameter.</param>
    /// <returns>The value, or null if there is no such parameter.</returns>
    public string? GetStringVariable(string name)
    {
        return tesseract_?.Params.GetStringVariable(name);
    }

    /// <summary>Gets the value of a parameter of any type as text (baseapi.cpp: TessBaseAPI::GetVariableAsString).</summary>
    /// <param name="name">The name of the parameter.</param>
    /// <param name="value">The value as text, or an empty string if there is no such parameter.</param>
    /// <returns>True if the parameter exists.</returns>
    public bool GetVariableAsString(string name, out string value)
    {
        if (tesseract_ == null)
        {
            value = string.Empty;
            return false;
        }
        return tesseract_.Params.GetVariableAsString(name, out value);
    }

    /// <summary>
    /// Starts the engine for one or more languages (baseapi.cpp: TessBaseAPI::Init, the form with a data path). Calling
    /// it again with the same data path, language and engine mode keeps the loaded engine.
    /// </summary>
    /// <param name="datapath">The directory that has the traineddata files (the tessdata directory).</param>
    /// <param name="language">The language, for example "eng" or "eng+deu".</param>
    /// <param name="oem">The engine mode; the LSTM engine runs for every mode of this build.</param>
    /// <param name="configs">Config files to read, or null.</param>
    /// <param name="variables">Parameters to set after the config files, in order, or null.</param>
    /// <param name="setOnlyNonDebugParams">If true, parameters with "debug" in the name are not set.</param>
    /// <returns>0 on success and -1 on failure.</returns>
    public int Init(string? datapath, string? language, OcrEngineMode oem = OcrEngineMode.OEM_DEFAULT,
                    IReadOnlyList<string>? configs = null,
                    IEnumerable<KeyValuePair<string, string>>? variables = null,
                    bool setOnlyNonDebugParams = false)
    {
        language ??= string.Empty;
        datapath ??= string.Empty;
        List<string>? varsVec = null;
        List<string>? varsValues = null;
        if (variables != null)
        {
            varsVec = new List<string>();
            varsValues = new List<string>();
            foreach (KeyValuePair<string, string> variable in variables)
            {
                varsVec.Add(variable.Key);
                varsValues.Add(variable.Value);
            }
        }
        // If the datapath, OcrEngineMode or the language have changed - start again.
        // Note that the language_ field stores the last requested language that was initialized successfully, while
        // tesseract_.lang stores the language actually used.
        if (tesseract_ != null &&
            (datapath_.Length == 0 || language_.Length == 0 || datapath_ != datapath ||
             last_oem_requested_ != oem || (language_ != language && tesseract_.lang != language)))
        {
            // The image and the results refer to the engine that goes away.
            thresholder_ = null;
            page_res_ = null;
            block_list_ = null;
            recognition_done_ = false;
            tesseract_.Dispose();
            tesseract_ = null;
        }
        if (tesseract_ == null)
        {
            tesseract_ = new TessEngine(new LstmParams());
            // One code path: load a model for these arguments, then initialize the engine from it.
            if (tesseract_.init_tesseract(datapath, output_file_, language, oem, configs, varsVec, varsValues,
                                          setOnlyNonDebugParams) != 0)
            {
                return -1;
            }
        }

        // Update datapath and language requested for the last valid initialization.
        datapath_ = datapath;
        if (datapath_.Length == 0 && tesseract_.datadir.Length != 0)
        {
            datapath_ = tesseract_.datadir;
        }
        language_ = language;
        last_oem_requested_ = oem;
        return 0;
    }

    /// <summary>
    /// Starts the engine on a loaded model (the form of Init for engines that share a model). The model is not changed:
    /// the parameters of the traineddata config are copied into this engine, then the config files, then the variables are
    /// applied to the engine only, so SetVariable on one engine never reaches another engine that uses the same model.
    /// The kernels were chosen when the model was loaded; a variable dotproduct changes the text of the parameter only.
    /// A language that the engine asks for (through tessedit_load_sublangs, a config file or a variable) and the model
    /// does not have is reported as "Failed loading language". Calling it again replaces the engine and forgets the
    /// image and the results.
    /// </summary>
    /// <param name="model">The model; it can be used by any number of engines on any number of threads.</param>
    /// <param name="configs">Config files to read after the config of the traineddata, or null.</param>
    /// <param name="variables">Parameters to set after the config files, in order, or null.</param>
    /// <param name="setOnlyNonDebugParams">If true, parameters with "debug" in the name are not set.</param>
    /// <returns>0 on success and -1 on failure.</returns>
    public int Init(TessModel model, IReadOnlyList<string>? configs = null,
                    IEnumerable<KeyValuePair<string, string>>? variables = null, bool setOnlyNonDebugParams = false)
    {
        ArgumentNullException.ThrowIfNull(model);
        List<string>? varsVec = null;
        List<string>? varsValues = null;
        if (variables != null)
        {
            varsVec = new List<string>();
            varsValues = new List<string>();
            foreach (KeyValuePair<string, string> variable in variables)
            {
                varsVec.Add(variable.Key);
                varsValues.Add(variable.Value);
            }
        }
        // The image and the results refer to the engine that goes away.
        thresholder_ = null;
        page_res_ = null;
        block_list_ = null;
        recognition_done_ = false;
        tesseract_?.Dispose();
        tesseract_ = new TessEngine(new LstmParams());
        if (tesseract_.init_tesseract(model, output_file_, configs, varsVec, varsValues, setOnlyNonDebugParams) != 0)
        {
            return -1;
        }
        datapath_ = model.DataDir;
        language_ = model.Language;
        last_oem_requested_ = model.Oem;
        return 0;
    }

    /// <summary>
    /// Makes the engine without loading a language, for the page layout analysis only (baseapi.cpp:
    /// TessBaseAPI::InitForAnalysePage). Calls that attempt recognition fail.
    /// </summary>
    public void InitForAnalysePage()
    {
        EnsureEngine();
    }

    /// <summary>
    /// Sets the page segmentation mode (baseapi.cpp: TessBaseAPI::SetPageSegMode). The mode is stored as the integer
    /// parameter tessedit_pageseg_mode, so it can also be changed by SetVariable.
    /// </summary>
    /// <param name="mode">The mode.</param>
    public void SetPageSegMode(PageSegMode mode)
    {
        EnsureEngine().tessedit_pageseg_mode.SetValue((int)mode);
    }

    /// <summary>Gets the page segmentation mode (baseapi.cpp: TessBaseAPI::GetPageSegMode).</summary>
    /// <returns>The mode; PSM_SINGLE_BLOCK if there is no engine yet.</returns>
    public PageSegMode GetPageSegMode()
    {
        if (tesseract_ == null)
        {
            return PageSegMode.PSM_SINGLE_BLOCK;
        }
        return (PageSegMode)tesseract_.tessedit_pageseg_mode.Value;
    }

    /// <summary>
    /// Gives the image to recognize as raw bytes (baseapi.cpp: TessBaseAPI::SetImage). The image is copied. Grey (1
    /// byte per pixel), color (3 or 4 bytes per pixel) and binary (bytesPerPixel 0, one bit per pixel, the first pixel
    /// in the high bit, a set bit is white) images are accepted. Clears the results and sets the rectangle to the
    /// whole image.
    /// </summary>
    /// <param name="imageData">The pixels.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="bytesPerPixel">The bytes per pixel; 0 for a binary image.</param>
    /// <param name="bytesPerLine">The bytes per line.</param>
    public void SetImage(byte[] imageData, int width, int height, int bytesPerPixel, int bytesPerLine)
    {
        if (InternalSetImage())
        {
            thresholder_!.SetImage(imageData, width, height, bytesPerPixel, bytesPerLine);
            SetInputImage(thresholder_.GetPixRect());
        }
    }

    /// <summary>
    /// Gives the image to recognize as a Pix (baseapi.cpp: TessBaseAPI::SetImage). The image is copied. Clears the
    /// results and sets the rectangle to the whole image.
    /// </summary>
    /// <param name="pix">The image.</param>
    public void SetImage(Pix pix)
    {
        ArgumentNullException.ThrowIfNull(pix);
        if (InternalSetImage())
        {
            thresholder_!.SetImage(pix);
            SetInputImage(thresholder_.GetPixRect());
        }
    }

    // Not in upstream: recognition works on reduced (the caller's image reduced by factor), and the results are given in the
    // coordinates of original, which is also the input image (the image of a searchable PDF). OcrOptions.WorkingResolution.
    // With recognizeReduced the line images are taken from reduced too (OcrOptions.CleanBackground), else as upstream
    // (BestPix: the input image when it has the size of the thresholded one, else the grey image).
    internal void SetImageReduced(Pix original, Pix reduced, int factor, bool recognizeReduced = false)
    {
        SetImage(reduced);
        if (thresholder_ != null && tesseract_ != null)
        {
            thresholder_.SetReduction(factor);
            SetInputImage(original);
            if (recognizeReduced)
            {
                tesseract_.set_pix_recognition(reduced);
            }
        }
    }

    /// <summary>Sets the resolution of the image in pixels per inch (baseapi.cpp: TessBaseAPI::SetSourceResolution).</summary>
    /// <param name="ppi">The resolution. Call after SetImage.</param>
    public void SetSourceResolution(int ppi)
    {
        if (thresholder_ != null)
        {
            thresholder_.SetSourceYResolution(ppi);
        }
        else
        {
            TessLog.TPrintf("Please call SetImage before SetSourceResolution.\n");
        }
    }

    /// <summary>
    /// Restricts recognition to a rectangle of the image (baseapi.cpp: TessBaseAPI::SetRectangle). The rectangle is
    /// clipped to the image. Clears the results.
    /// </summary>
    /// <param name="left">The left edge.</param>
    /// <param name="top">The top edge.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    public void SetRectangle(int left, int top, int width, int height)
    {
        if (thresholder_ == null)
        {
            return;
        }
        thresholder_.SetRectangle(left, top, width, height);
        ClearResults();
    }

    /// <summary>Gets a copy of the internal thresholded image (baseapi.cpp: TessBaseAPI::GetThresholdedImage).</summary>
    /// <returns>The binary image of the rectangle, or null if there is no image.</returns>
    public Pix? GetThresholdedImage()
    {
        if (tesseract_ == null || thresholder_ == null)
        {
            return null;
        }
        if (tesseract_.pix_binary() == null)
        {
            if (!Threshold(out Pix? binary))
            {
                return null;
            }
            tesseract_.ClearPixBinary();
            tesseract_.pix_binary_ = new Image(binary);
        }
        return tesseract_.pix_binary()!.Clone().Pix;
    }

    /// <summary>Gets the scale factor of the thresholded image (baseapi.cpp: GetThresholdedImageScaleFactor).</summary>
    /// <returns>The factor, or 0 if there is no image.</returns>
    public int GetThresholdedImageScaleFactor()
    {
        if (thresholder_ == null)
        {
            return 0;
        }
        return thresholder_.GetScaleFactor();
    }

    /// <summary>
    /// Recognizes the image (baseapi.cpp: TessBaseAPI::Recognize). Runs the page layout analysis in the page
    /// segmentation mode and the recognition.
    /// </summary>
    /// <returns>0 on success and -1 on failure.</returns>
    public int Recognize()
    {
        return Recognize(null);
    }

    /// <summary>Mirrors TessBaseAPI::Recognize.</summary>
    public int Recognize(ETEXT_DESC? monitor)
    {
        if (tesseract_ == null)
        {
            return -1;
        }
        // Training line recognition needs no model.
        if (!tesseract_.tessedit_train_line_recognizer.Value &&
            tesseract_.unicharset.size() <= (int)SpecialUnicharCodes.SPECIAL_UNICHAR_CODES_COUNT)
        {
            // Only the special unichars are present, so no language data was loaded.
            TessLog.TPrintf("Error: Recognize called without a loaded language. Pass a language to Init.\n");
            return -1;
        }
        tesseract_.set_auto_columns_used(0);
        // Automatic multi-column (newspaper) support, for the modes that look for columns themselves.
        tesseract_.Params.GetBoolVariable("textord_auto_columns", out bool autoColumns);
        tesseract_.Params.GetBoolVariable("interactive_display_mode", out bool interactiveDisplayMode);
        bool by_columns = autoColumns &&
                          PageSegModes.PSM_COL_FIND_ENABLED((PageSegMode)tesseract_.tessedit_pageseg_mode.Value) &&
                          !tesseract_.tessedit_train_line_recognizer.Value &&
                          !interactiveDisplayMode;
        if (by_columns)
        {
            throw new NotImplementedException("TessBaseApi.Recognize: RecognizeMultiColumn (textord_auto_columns) is not ported (M4).");
        }
        if (FindLines() != 0)
        {
            return -1;
        }
        page_res_ = null;
        recognition_done_ = true;
        if (block_list_!.Empty())
        {
            page_res_ = new PAGE_RES(false, block_list_, tesseract_.prev_word_best_choice_);
            return 0; // Empty page.
        }

        tesseract_.SetBlackAndWhitelist();
        page_res_ = new PAGE_RES(tesseract_.AnyLSTMLang(), block_list_, tesseract_.prev_word_best_choice_);

        if (tesseract_.tessedit_train_line_recognizer.Value)
        {
            throw new NotImplementedException("TessBaseApi.Recognize: TrainLineRecognizer is not ported (training).");
        }

        int result = 0;
        if (interactiveDisplayMode)
        {
            // The graphics are disabled in this build: the page_res is not valid after an interactive session.
            page_res_ = null;
            return -1;
        }
        else
        {
            tesseract_.Params.GetBoolVariable("paragraph_text_based", out bool wait_for_text);
            if (!wait_for_text)
            {
                DetectParagraphs(false);
            }
            if (tesseract_.recog_all_words(page_res_, monitor, null, null, 0))
            {
                if (wait_for_text)
                {
                    DetectParagraphs(true);
                }
                if (unreliableLineConfidence_ > 0)
                {
                    DropUnreliableLines(page_res_, unreliableLineConfidence_, unreliableLineBlockLines_);
                }
                if (columnReadingOrder_)
                {
                    ColumnOrder.Apply(page_res_);
                }
            }
            else
            {
                result = -1;
            }
        }
        return result;
    }

    // Not in upstream (OcrOptions.DropUnreliableLines): after the recognition, the words of a line whose confidence (as
    // ResultIterator.Confidence gives it for the line) is below minConfidence are deleted, unless the line is in a block
    // of flowing text that has at least keepBlockLines lines with words. 0 turns it off.
    private int unreliableLineConfidence_;
    private int unreliableLineBlockLines_;

    // Not in upstream (OcrOptions.ColumnReadingOrder): after the recognition the text blocks of a page of two columns are
    // put in the order of reading (CCMain/ColumnOrder.cs).
    private bool columnReadingOrder_;

    internal void SetColumnReadingOrder(bool on) => columnReadingOrder_ = on;

    private static bool IsOnlyBars(WERD_CHOICE? choice)
    {
        if (choice == null || choice.length() == 0)
        {
            return false;
        }
        byte[] text = choice.unichar_string();
        return text.Length > 0 && Array.TrueForAll(text, b => b == (byte)'|');
    }

    internal void SetUnreliableLineFilter(int minConfidence, int keepBlockLines)
    {
        unreliableLineConfidence_ = minConfidence;
        unreliableLineBlockLines_ = keepBlockLines;
    }

    private static void DropUnreliableLines(PAGE_RES pageRes, int minConfidence, int keepBlockLines)
    {
        var it = new PAGE_RES_IT(pageRes);
        // A word that is only vertical bars is a rule of a table (or the edge of a picture) read as text.
        it.restart_page();
        while (it.word() != null)
        {
            if (IsOnlyBars(it.word()!.best_choice))
            {
                it.DeleteCurrentWord();
            }
            it.forward();
        }
        var rowCertainty = new Dictionary<ROW_RES, (float Sum, int Count)>();
        var blockRows = new Dictionary<BLOCK_RES, int>();
        for (it.restart_page(); it.word() != null; it.forward())
        {
            ROW_RES row = it.row()!;
            if (!rowCertainty.TryGetValue(row, out (float Sum, int Count) c))
            {
                c = (0f, 0);
                BLOCK_RES block = it.block()!;
                blockRows[block] = blockRows.GetValueOrDefault(block) + 1;
            }
            WERD_CHOICE? best = it.word()!.best_choice;
            rowCertainty[row] = best == null ? c : (c.Sum + best.certainty(), c.Count + 1);
        }
        var drop = new HashSet<ROW_RES>();
        for (it.restart_page(); it.word() != null; it.forward())
        {
            ROW_RES row = it.row()!;
            if (drop.Contains(row))
            {
                continue;
            }
            BLOCK_RES block = it.block()!;
            POLY_BLOCK? poly = block.block!.pdblk.poly_block();
            bool flowing = poly == null || poly.isA() == PolyBlockType.PT_FLOWING_TEXT;
            if (flowing && blockRows[block] >= keepBlockLines)
            {
                continue;
            }
            (float sum, int count) = rowCertainty[row];
            float confidence = count == 0 ? 0f : Math.Clamp(100 + 5 * sum / count, 0f, 100f);
            if (confidence < minConfidence)
            {
                drop.Add(row);
            }
        }
        if (drop.Count == 0)
        {
            return;
        }
        it.restart_page();
        while (it.word() != null)
        {
            if (drop.Contains(it.row()!))
            {
                it.DeleteCurrentWord();
            }
            it.forward();
        }
    }

    /// <summary>Mirrors TessBaseAPI::SetInputImage. Takes the input image of the engine.</summary>
    public void SetInputImage(Pix? pix)
    {
        tesseract_!.set_pix_original(pix == null ? null : new Image(pix));
    }

    // baseapi.cpp: TessBaseAPI::GetLTRIterator.
    internal LTRResultIterator? GetLTRIterator()
    {
        if (tesseract_ == null || page_res_ == null)
        {
            return null;
        }
        return WithReduction(new LTRResultIterator(page_res_, tesseract_, thresholder_!.GetScaleFactor(),
                                     thresholder_.GetScaledYResolution(), rect_left_, rect_top_, rect_width_,
                                     rect_height_));
    }

    // A length in the image that recognition saw, in the caller's image (OcrOptions.WorkingResolution); unchanged when the
    // image was not reduced.
    internal int OutputLength(int value)
    {
        return value * (thresholder_?.Reduction ?? 1);
    }

    // Gives an iterator for the caller the reduction of the image (OcrOptions.WorkingResolution), so that its coordinates
    // are those of the caller's image. Not in upstream; 1 (no change) unless the facade reduced the image.
    private T WithReduction<T>(T iterator) where T : PageIterator
    {
        iterator.reduction_ = thresholder_?.Reduction ?? 1;
        return iterator;
    }

    /// <summary>Mirrors TessBaseAPI::GetIterator. A reading-order iterator to the results of Recognize.</summary>
    public ResultIterator? GetIterator()
    {
        if (tesseract_ == null || page_res_ == null)
        {
            return null;
        }
        return ResultIterator.StartOfParagraph(WithReduction(new LTRResultIterator(
            page_res_, tesseract_, thresholder_!.GetScaleFactor(), thresholder_.GetScaledYResolution(), rect_left_,
            rect_top_, rect_width_, rect_height_)));
    }

    /// <summary>Mirrors TessBaseAPI::GetMutableIterator.</summary>
    public MutableIterator? GetMutableIterator()
    {
        MutableIterator? iterator = NewMutableIterator();
        return iterator == null ? null : WithReduction(iterator);
    }

    // The mutable iterator in the coordinates of the image that recognition saw (paragraph detection measures with it).
    private MutableIterator? NewMutableIterator()
    {
        if (tesseract_ == null || page_res_ == null)
        {
            return null;
        }
        return new MutableIterator(page_res_, tesseract_, thresholder_!.GetScaleFactor(),
                                   thresholder_.GetScaledYResolution(), rect_left_, rect_top_, rect_width_,
                                   rect_height_);
    }

    // baseapi.cpp: TessBaseAPI::DetectParagraphs.
    private void DetectParagraphs(bool after_text_recognition)
    {
        if (tesseract_ == null)
        {
            return;
        }
        tesseract_.Params.GetIntVariable("paragraph_debug_level", out int debug_level);
        paragraph_models_ ??= new List<ParagraphModel>();
        MutableIterator? result_iterator = NewMutableIterator();
        if (result_iterator == null)
        {
            return;
        }
        do
        {
            var models = new List<ParagraphModel>();
            Paragraphs.DetectParagraphs(debug_level, after_text_recognition, result_iterator, models);
            paragraph_models_.AddRange(models);
        } while (result_iterator.Next(PageIteratorLevel.RIL_BLOCK));
    }

    /// <summary>
    /// Makes the text of the page as UTF-8 bytes (baseapi.cpp: TessBaseAPI::GetUTF8Text). Recognizes the image first
    /// if that was not done.
    /// </summary>
    /// <returns>The text, or null on failure.</returns>
    public byte[]? GetUTF8TextBytes()
    {
        if (tesseract_ == null || (!recognition_done_ && Recognize(null) < 0))
        {
            return null;
        }
        var text = new List<byte>();
        ResultIterator? it = GetIterator();
        if (it == null)
        {
            return null;
        }
        do
        {
            if (it.Empty(PageIteratorLevel.RIL_PARA))
            {
                continue;
            }
            PolyBlockType block_type = it.BlockType();
            switch (block_type)
            {
                case PolyBlockType.PT_FLOWING_IMAGE:
                case PolyBlockType.PT_HEADING_IMAGE:
                case PolyBlockType.PT_PULLOUT_IMAGE:
                case PolyBlockType.PT_HORZ_LINE:
                case PolyBlockType.PT_VERT_LINE:
                    // Ignore images and lines for text output.
                    continue;
                case PolyBlockType.PT_NOISE:
                    TessLog.TPrintf("TODO: Please report image which triggers the noise case.\n");
                    PageIterator.AssertHost(false, "false");
                    break;
                default:
                    break;
            }

            byte[]? para_text = it.GetUTF8Text(PageIteratorLevel.RIL_PARA);
            if (para_text != null)
            {
                text.AddRange(para_text);
            }
        }
        while (it.Next(PageIteratorLevel.RIL_PARA));
        return text.ToArray();
    }

    /// <summary>Makes the text of the page (baseapi.cpp: TessBaseAPI::GetUTF8Text). Recognizes first if needed.</summary>
    /// <returns>The text, or null on failure.</returns>
    public string? GetUTF8Text()
    {
        byte[]? text = GetUTF8TextBytes();
        return text == null ? null : Encoding.UTF8.GetString(text);
    }

    // baseapi.cpp: AddBoxToTSV.
    private static void AddBoxToTSV(PageIterator it, PageIteratorLevel level, List<byte> text)
    {
        it.BoundingBox(level, out int left, out int top, out int right, out int bottom);
        AppendAscii(text, "\t" + StdToString(left));
        AppendAscii(text, "\t" + StdToString(top));
        AppendAscii(text, "\t" + StdToString(right - left));
        AppendAscii(text, "\t" + StdToString(bottom - top));
    }

    private static string StdToString(int value)
    {
        return value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void AppendAscii(List<byte> text, string s)
    {
        foreach (char c in s)
        {
            text.Add((byte)c);
        }
    }

    /// <summary>
    /// Makes the TSV text of the page as UTF-8 bytes (baseapi.cpp: TessBaseAPI::GetTSVText). Recognizes the image
    /// first if that was not done.
    /// </summary>
    /// <param name="pageNumber">The page number, 0-based; it appears in the output 1-based.</param>
    /// <returns>The text, or null on failure.</returns>
    public byte[]? GetTSVTextBytes(int pageNumber)
    {
        if (tesseract_ == null || ((page_res_ == null || !recognition_done_) && Recognize(null) < 0))
        {
            return null;
        }

        int page_id = pageNumber + 1; // we use 1-based page numbers.

        int page_num = page_id;
        int block_num = 0;
        int par_num = 0;
        int line_num = 0;
        int word_num = 0;

        var tsv_str = new List<byte>();
        AppendAscii(tsv_str, "1\t" + StdToString(page_num)); // level 1 - page
        AppendAscii(tsv_str, "\t" + StdToString(block_num));
        AppendAscii(tsv_str, "\t" + StdToString(par_num));
        AppendAscii(tsv_str, "\t" + StdToString(line_num));
        AppendAscii(tsv_str, "\t" + StdToString(word_num));
        AppendAscii(tsv_str, "\t" + StdToString(OutputLength(rect_left_)));
        AppendAscii(tsv_str, "\t" + StdToString(OutputLength(rect_top_)));
        AppendAscii(tsv_str, "\t" + StdToString(OutputLength(rect_width_)));
        AppendAscii(tsv_str, "\t" + StdToString(OutputLength(rect_height_)));
        AppendAscii(tsv_str, "\t-1\t\n");

        ResultIterator? res_it = GetIterator();
        if (res_it == null)
        {
            return null;
        }
        while (!res_it.Empty(PageIteratorLevel.RIL_BLOCK))
        {
            if (res_it.Empty(PageIteratorLevel.RIL_WORD))
            {
                res_it.Next(PageIteratorLevel.RIL_WORD);
                continue;
            }

            // Add rows for any new block/paragraph/textline.
            if (res_it.IsAtBeginningOf(PageIteratorLevel.RIL_BLOCK))
            {
                block_num++;
                par_num = 0;
                line_num = 0;
                word_num = 0;
                AppendAscii(tsv_str, "2\t" + StdToString(page_num)); // level 2 - block
                AppendAscii(tsv_str, "\t" + StdToString(block_num));
                AppendAscii(tsv_str, "\t" + StdToString(par_num));
                AppendAscii(tsv_str, "\t" + StdToString(line_num));
                AppendAscii(tsv_str, "\t" + StdToString(word_num));
                AddBoxToTSV(res_it, PageIteratorLevel.RIL_BLOCK, tsv_str);
                AppendAscii(tsv_str, "\t-1\t\n"); // end of row for block
            }
            if (res_it.IsAtBeginningOf(PageIteratorLevel.RIL_PARA))
            {
                par_num++;
                line_num = 0;
                word_num = 0;
                AppendAscii(tsv_str, "3\t" + StdToString(page_num)); // level 3 - paragraph
                AppendAscii(tsv_str, "\t" + StdToString(block_num));
                AppendAscii(tsv_str, "\t" + StdToString(par_num));
                AppendAscii(tsv_str, "\t" + StdToString(line_num));
                AppendAscii(tsv_str, "\t" + StdToString(word_num));
                AddBoxToTSV(res_it, PageIteratorLevel.RIL_PARA, tsv_str);
                AppendAscii(tsv_str, "\t-1\t\n"); // end of row for para
            }
            if (res_it.IsAtBeginningOf(PageIteratorLevel.RIL_TEXTLINE))
            {
                line_num++;
                word_num = 0;
                AppendAscii(tsv_str, "4\t" + StdToString(page_num)); // level 4 - line
                AppendAscii(tsv_str, "\t" + StdToString(block_num));
                AppendAscii(tsv_str, "\t" + StdToString(par_num));
                AppendAscii(tsv_str, "\t" + StdToString(line_num));
                AppendAscii(tsv_str, "\t" + StdToString(word_num));
                AddBoxToTSV(res_it, PageIteratorLevel.RIL_TEXTLINE, tsv_str);
                AppendAscii(tsv_str, "\t-1\t\n"); // end of row for line
            }

            // Now, process the word...
            res_it.BoundingBox(PageIteratorLevel.RIL_WORD, out int left, out int top, out int right, out int bottom);
            word_num++;
            AppendAscii(tsv_str, "5\t" + StdToString(page_num)); // level 5 - word
            AppendAscii(tsv_str, "\t" + StdToString(block_num));
            AppendAscii(tsv_str, "\t" + StdToString(par_num));
            AppendAscii(tsv_str, "\t" + StdToString(line_num));
            AppendAscii(tsv_str, "\t" + StdToString(word_num));
            AppendAscii(tsv_str, "\t" + StdToString(left));
            AppendAscii(tsv_str, "\t" + StdToString(top));
            AppendAscii(tsv_str, "\t" + StdToString(right - left));
            AppendAscii(tsv_str, "\t" + StdToString(bottom - top));
            AppendAscii(tsv_str, "\t" + StdString.Float(res_it.Confidence(PageIteratorLevel.RIL_WORD)));
            AppendAscii(tsv_str, "\t");

            do
            {
                byte[]? symbol = res_it.GetUTF8Text(PageIteratorLevel.RIL_SYMBOL);
                if (symbol != null)
                {
                    tsv_str.AddRange(symbol);
                }
                res_it.Next(PageIteratorLevel.RIL_SYMBOL);
            }
            while (!res_it.Empty(PageIteratorLevel.RIL_BLOCK) && !res_it.IsAtBeginningOf(PageIteratorLevel.RIL_WORD));
            AppendAscii(tsv_str, "\n"); // end of row
        }

        return tsv_str.ToArray();
    }

    /// <summary>Makes the TSV text of the page (baseapi.cpp: TessBaseAPI::GetTSVText). Recognizes first if needed.</summary>
    /// <param name="pageNumber">The page number, 0-based; it appears in the output 1-based.</param>
    /// <returns>The text, or null on failure.</returns>
    public string? GetTSVText(int pageNumber)
    {
        byte[]? text = GetTSVTextBytes(pageNumber);
        return text == null ? null : Encoding.UTF8.GetString(text);
    }

    /// <summary>Returns the average word confidence of the page (baseapi.cpp: TessBaseAPI::MeanTextConf).</summary>
    /// <returns>The mean of the confidences of the words, 0 if there are none or recognition failed.</returns>
    public int MeanTextConf()
    {
        int[]? conf = AllWordConfidences();
        if (conf == null)
        {
            return 0;
        }
        int sum = 0;
        int pt = 0;
        while (pt < conf.Length && conf[pt] >= 0)
        {
            sum += conf[pt++];
        }
        if (pt != 0)
        {
            sum /= pt;
        }
        return sum;
    }

    /// <summary>
    /// Returns the confidences of all words, 0 to 100 (baseapi.cpp: TessBaseAPI::AllWordConfidences). Upstream ends
    /// the array with -1; this array has exactly one entry per word.
    /// </summary>
    /// <returns>The confidences, or null on failure.</returns>
    public int[]? AllWordConfidences()
    {
        if (tesseract_ == null || (!recognition_done_ && Recognize(null) < 0))
        {
            return null;
        }
        var conf = new List<int>();
        var res_it = new PAGE_RES_IT(page_res_!);
        for (res_it.restart_page(); res_it.word() != null; res_it.forward())
        {
            WERD_RES word = res_it.word()!;
            WERD_CHOICE choice = word.best_choice!;
            int w_conf = (int)(100 + 5 * choice.certainty());
            // This is the eq for converting Tesseract confidence to 1..100
            if (w_conf < 0)
            {
                w_conf = 0;
            }
            if (w_conf > 100)
            {
                w_conf = 100;
            }
            conf.Add(w_conf);
        }
        return conf.ToArray();
    }

    /// <summary>
    /// Frees the recognition results and the stored image data, but keeps the loaded engine (baseapi.cpp:
    /// TessBaseAPI::Clear). Call SetImage before the next recognition.
    /// </summary>
    public void Clear()
    {
        thresholder_?.Clear();
        ClearResults();
        if (tesseract_ != null)
        {
            SetInputImage(null);
        }
    }

    /// <summary>Closes down the engine and frees everything (baseapi.cpp: TessBaseAPI::End). Init may be called again.</summary>
    public void End()
    {
        Clear();
        thresholder_ = null;
        page_res_ = null;
        block_list_ = null;
        tesseract_?.Dispose();
        tesseract_ = null;
        input_file_ = string.Empty;
        output_file_ = string.Empty;
        datapath_ = string.Empty;
        language_ = string.Empty;
    }

    /// <summary>Calls End.</summary>
    public void Dispose()
    {
        End();
    }

    /// <summary>Checks whether a word is valid according to the language model (baseapi.cpp: TessBaseAPI::IsValidWord).</summary>
    /// <param name="word">The word.</param>
    /// <returns>0 if the word is invalid, non-zero if it is valid.</returns>
    public int IsValidWord(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        if (tesseract_ == null)
        {
            throw new InvalidOperationException("Call Init before IsValidWord.");
        }
        return tesseract_.getDict().valid_word(Encoding.UTF8.GetBytes(word));
    }

    // baseapi.cpp: TessBaseAPI::InternalSetImage. Common code for setting the image.
    internal bool InternalSetImage()
    {
        if (tesseract_ == null)
        {
            TessLog.TPrintf("Please call Init before attempting to set an image.\n");
            return false;
        }
        thresholder_ ??= new ImageThresholder(tesseract_.Params);
        ClearResults();
        return true;
    }

    // baseapi.cpp: TessBaseAPI::Threshold.
    // Runs the thresholder to make the thresholded image. The usual use is to give the image to
    // Tesseract::pix_binary_.
    internal bool Threshold(out Pix? pix)
    {
        pix = null;
        thresholder_!.GetImageSizes(out rect_left_, out rect_top_, out rect_width_, out rect_height_,
                                    out image_width_, out image_height_);
        if (rect_width_ <= 0 || rect_height_ <= 0)
        {
            TessLog.TPrintf("Error: The rectangle to recognize is empty or outside of the image.\n");
            return false;
        }
        // Zero resolution messes up the algorithms, so make sure it is credible.
        GetIntVariable("user_defined_dpi", out int user_dpi);
        int y_res = thresholder_.GetScaledYResolution();
        if (user_dpi != 0 && (user_dpi < kMinCredibleResolution || user_dpi > kMaxCredibleResolution))
        {
            TessLog.TPrintf("Warning: User defined image dpi is outside of expected range (" +
                            StdToString(kMinCredibleResolution) + " - " + StdToString(kMaxCredibleResolution) +
                            ")!\n");
        }
        // Always use user defined dpi
        if (user_dpi != 0)
        {
            thresholder_.SetSourceYResolution(user_dpi);
        }
        else if (y_res < kMinCredibleResolution || y_res > kMaxCredibleResolution)
        {
            if (y_res != 0)
            {
                // Show warning only if a resolution was given.
                TessLog.TPrintf("Warning: Invalid resolution " + StdToString(y_res) + " dpi. Using " +
                                StdToString(kMinCredibleResolution) + " instead.\n");
            }
            thresholder_.SetSourceYResolution(kMinCredibleResolution);
        }

        GetIntVariable("thresholding_method", out int method);
        var thresholding_method = (ThresholdMethod)method;
        if (thresholding_method == ThresholdMethod.Otsu)
        {
            if (!thresholder_.ThresholdToPix(out Pix? pix_binary, ThresholdMethod.Otsu))
            {
                return false;
            }
            pix = pix_binary;

            if (!thresholder_.IsBinary())
            {
                tesseract_!.set_pix_thresholds(new Image(thresholder_.GetPixRectThresholds()));
                tesseract_.set_pix_grey(new Image(thresholder_.GetPixRectGrey()));
            }
            else
            {
                tesseract_!.set_pix_thresholds(null);
                tesseract_.set_pix_grey(null);
            }
        }
        else
        {
            // ImageThresholder::Threshold(api, method).
            if (!thresholder_.ThresholdToPix(out Pix? pix_binary, out Pix? pix_thresholds, thresholding_method))
            {
                return false;
            }
            pix = pix_binary;
            Pix? pix_grey = thresholder_.IsBinary() ? null : thresholder_.GetPixRectGrey();

            tesseract_!.set_pix_thresholds(pix_thresholds == null ? null : new Image(pix_thresholds));
            tesseract_.set_pix_grey(pix_grey == null ? null : new Image(pix_grey));
        }

        // Set the internal resolution that is used for layout parameters from the estimated resolution, rather than
        // the image resolution, which may be fabricated, but we will use the image resolution, if there is one, to
        // report output point sizes.
        int scaled_estimated = thresholder_.GetScaledEstimatedResolution();
        int estimated_res = Math.Clamp(scaled_estimated, kMinCredibleResolution, kMaxCredibleResolution);
        if (estimated_res != scaled_estimated)
        {
            TessLog.TPrintf("Estimated internal resolution " + StdToString(scaled_estimated) +
                            " out of range! Corrected to " + StdToString(estimated_res) + ".\n");
        }
        tesseract_.set_source_resolution(estimated_res);
        return true;
    }

    // baseapi.cpp: TessBaseAPI::FindLines. Find lines from the image making the BLOCK_LIST.
    internal int FindLines()
    {
        if (thresholder_ == null || thresholder_.IsEmpty())
        {
            TessLog.TPrintf("Please call SetImage before attempting recognition.\n");
            return -1;
        }
        if (recognition_done_)
        {
            ClearResults();
        }
        if (!block_list_!.Empty())
        {
            return 0;
        }
        if (tesseract_ == null)
        {
            tesseract_ = new TessEngine(new LstmParams());
        }
        if (tesseract_.pix_binary() == null)
        {
            if (!Threshold(out Pix? binary))
            {
                return -1;
            }
            tesseract_.ClearPixBinary();
            tesseract_.pix_binary_ = new Image(binary);
        }

        tesseract_.PrepareForPageseg();

        // The equation detector and the OSD engine belong to the legacy engine and are not part of this build.
        int segmented = SegmentPageHook != null
                            ? SegmentPageHook(this)
                            : tesseract_.SegmentPage(input_file_, block_list_, null, null);
        if (segmented < 0)
        {
            return -1;
        }

        // If Devanagari is being recognized, we use different images for page seg and for OCR.
        tesseract_.PrepareForTessOCR(block_list_);
        return 0;
    }

    // baseapi.cpp: TessBaseAPI::ClearResults. Delete the pageres and clear the block list ready for a new page.
    internal void ClearResults()
    {
        tesseract_?.Clear();
        page_res_ = null;
        paragraph_models_ = null;
        recognition_done_ = false;
        if (block_list_ == null)
        {
            block_list_ = new BLOCK_LIST();
        }
        else
        {
            block_list_.Clear();
        }
    }
}
