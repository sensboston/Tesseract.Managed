// A loaded traineddata model that many TessBaseApi engines can use at the same time.
// Not part of upstream, where every TessBaseAPI reads its own copy of the traineddata.
//
// What a model holds is what is read from the traineddata and never changes afterwards: per language the LSTM network
// (the weights, shaped for the kernels chosen at load), the unicharset, the recoder, the dawgs of the dictionary, the
// bytes of the config component, and the kernels (the choice that upstream makes process wide in SIMDDetect::Update).
// Everything an engine writes while it works (parameters set by SetVariable, the beam search, the state of the
// dictionary, the scratch space) belongs to the engine; TessBaseApi.Init copies the parameters of the traineddata
// config into the engine and attaches the model data.
//
// Several languages ("eng+deu") and the sub-languages that the config of a language asks for (tessedit_load_sublangs) are
// loaded when the model is loaded; an engine that asks for a language the model does not have reports
// "Failed loading language" as upstream does for a language whose file cannot be read.

using System;
using System.Collections.Generic;
using System.IO;
using Tesseract.Arch;
using Tesseract.CCMain;
using Tesseract.CCUtil;
using Tesseract.Lstm;
using TessEngine = Tesseract.CCMain.Tesseract;

namespace Tesseract;

/// <summary>
/// One or more loaded .traineddata files, immutable and safe to share between threads. Load a model once and give it
/// to as many <see cref="TessBaseApi"/> objects as needed with <see cref="TessBaseApi.Init(TessModel, IReadOnlyList{string}?, IEnumerable{KeyValuePair{string, string}}?, bool)"/>;
/// recognition results are the same as when every engine loads its own copy, and the memory for the network and the
/// dictionary is used once.
/// </summary>
public sealed class TessModel
{
    internal sealed class LanguageData
    {
        internal LanguageData(LstmModelData model, byte[] langConfig)
        {
            Model = model;
            LangConfig = langConfig;
        }

        // The network, charsets and dawgs of the language.
        internal LstmModelData Model { get; }

        // The bytes of the config component of the traineddata (parameters to set), empty if there is none.
        internal byte[] LangConfig { get; }
    }

    private readonly Dictionary<string, LanguageData> languages_;

    private TessModel(string dataDir, string language, OcrEngineMode oem, KernelSet kernels,
                      Dictionary<string, LanguageData> languages)
    {
        DataDir = dataDir;
        Language = language;
        Oem = oem;
        Kernels = kernels;
        languages_ = languages;
    }

    /// <summary>The language string that the model was loaded for, for example "eng" or "eng+deu".</summary>
    public string Language { get; }

    // The data directory with a closing separator; where config files are looked up.
    internal string DataDir { get; }

    internal OcrEngineMode Oem { get; }

    // The float and int8 kernels that the weights are shaped for.
    internal KernelSet Kernels { get; }

    internal LanguageData? FindLanguage(string code)
    {
        return languages_.TryGetValue(code, out LanguageData? data) ? data : null;
    }

    /// <summary>
    /// Loads the traineddata of one or more languages from a directory. The language string has the form of
    /// <c>TessBaseApi.Init</c> ("eng", "eng+deu", "~xyz" to leave a language out); the languages that the config of a
    /// language names in tessedit_load_sublangs are loaded too. Languages whose file cannot be read are reported through
    /// the diagnostics and left out.
    /// </summary>
    /// <param name="datapath">The directory with the traineddata files; null or empty uses TESSDATA_PREFIX or the current directory.</param>
    /// <param name="language">The language string; null or empty loads no language.</param>
    /// <param name="oem">The engine mode; the LSTM engine runs for every mode of this build.</param>
    /// <param name="dotproduct">
    /// The kernels for the weights: "auto" (the default when null) picks the best ones of this machine, "generic" the
    /// plain sum, or a kernel name; this is the parameter dotproduct of upstream, fixed at load.
    /// </param>
    /// <returns>The model.</returns>
    /// <exception cref="InvalidOperationException">A language was asked for and none could be loaded.</exception>
    public static TessModel Load(string? datapath, string? language, OcrEngineMode oem = OcrEngineMode.OEM_LSTM_ONLY,
                                 string? dotproduct = null)
    {
        return LoadCore(TessEngine.ComputeDataDir(datapath ?? string.Empty), language ?? string.Empty, oem,
                        dotproduct, null);
    }

    // The facade load of a directory: a file of more than maxModelBytes is refused before it is read (the facade limit
    // OcrLimits.MaxModelBytes; upstream has no limit). The languages that a config names are checked too.
    internal static TessModel Load(string datapath, string language, long maxModelBytes)
    {
        return LoadCore(TessEngine.ComputeDataDir(datapath), language, OcrEngineMode.OEM_LSTM_ONLY, null, null, maxModelBytes);
    }

    /// <summary>Loads a single language from the bytes of a traineddata file.</summary>
    /// <param name="data">The content of the .traineddata file.</param>
    /// <param name="language">The language code that the data is for, for example "eng"; one language only.</param>
    /// <param name="oem">The engine mode; the LSTM engine runs for every mode of this build.</param>
    /// <param name="dotproduct">The kernels for the weights, see <see cref="Load(string?, string?, OcrEngineMode, string?)"/>.</param>
    /// <returns>The model. Languages that its config names in tessedit_load_sublangs are not available from memory.</returns>
    /// <exception cref="InvalidOperationException">The data is not a usable traineddata file.</exception>
    public static TessModel Load(byte[] data, string language = "eng", OcrEngineMode oem = OcrEngineMode.OEM_LSTM_ONLY,
                                 string? dotproduct = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(language);
        if (language.Length == 0 || language.Contains('+') || language.Contains('~'))
        {
            throw new ArgumentException("A traineddata file is for one language code.", nameof(language));
        }
        return LoadCore(TessEngine.ComputeDataDir(string.Empty), language, oem, dotproduct,
                        code =>
                        {
                            if (code != language)
                            {
                                return null;
                            }
                            var mgr = new TessdataManager();
                            return mgr.LoadMemBuffer(code + "." + TessEngine.kTrainedDataSuffix, data) ? mgr : null;
                        });
    }

    /// <summary>Loads a single language from a stream that holds a traineddata file.</summary>
    /// <param name="stream">The stream; it is read to the end.</param>
    /// <param name="language">The language code that the data is for, for example "eng"; one language only.</param>
    /// <param name="oem">The engine mode; the LSTM engine runs for every mode of this build.</param>
    /// <param name="dotproduct">The kernels for the weights, see <see cref="Load(string?, string?, OcrEngineMode, string?)"/>.</param>
    /// <returns>The model.</returns>
    /// <exception cref="InvalidOperationException">The data is not a usable traineddata file.</exception>
    public static TessModel Load(Stream stream, string language = "eng", OcrEngineMode oem = OcrEngineMode.OEM_LSTM_ONLY,
                                 string? dotproduct = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return Load(copy.ToArray(), language, oem, dotproduct);
    }

    // The load that TessBaseApi.Init(datapath, ...) does: the value of dotproduct is the one that the config files and
    // the variables of this Init give (replayed into a scratch parameter set in the order of upstream, so the last one
    // wins), because the kernels are fixed when the model is loaded. The traineddata config is not part of this: a
    // dotproduct in a lang.config is not looked at (none of the published models has one).
    internal static TessModel LoadForInit(string arg0, string language, OcrEngineMode oem,
                                          IReadOnlyList<string>? configs, IReadOnlyList<string>? varsVec,
                                          IReadOnlyList<string>? varsValues, bool setOnlyNonDebugParams)
    {
        string? dotproduct = null;
        if ((configs != null && configs.Count != 0) || (varsVec != null && varsVec.Count != 0))
        {
            Action<string>? saved = TessLog.Sink;
            TessLog.Sink = static _ => { };
            try
            {
                var scratch = new LstmParams();
                scratch.MainSetup(TessEngine.ComputeDataDir(arg0, false));
                SetParamConstraint constraint = setOnlyNonDebugParams ? SetParamConstraint.NonDebugOnly : SetParamConstraint.None;
                if (configs != null)
                {
                    foreach (string config in configs)
                    {
                        scratch.ReadConfigFile(config, constraint);
                    }
                }
                if (varsVec != null && varsValues != null)
                {
                    for (int i = 0; i < varsVec.Count; ++i)
                    {
                        ParamUtils.SetParam(varsVec[i], varsValues[i], constraint, scratch.GlobalParams, scratch.MemberParams);
                    }
                }
                dotproduct = scratch.DotProductValue;
            }
            finally
            {
                TessLog.Sink = saved;
            }
        }
        return LoadCore(TessEngine.ComputeDataDir(arg0), language, oem, dotproduct, null);
    }

    // open: returns the manager of a language code, or null if there is no data for it; null selects the files of the
    // data directory.
    private static TessModel LoadCore(string dataDir, string language, OcrEngineMode oem, string? dotproduct,
                                      Func<string, TessdataManager?>? open, long maxModelBytes = long.MaxValue)
    {
        KernelSet kernels = KernelSet.Select(dotproduct ?? "auto");
        var languages = new Dictionary<string, LanguageData>();
        var failed = new List<string>();
        var toLoad = new List<string>();
        var notToLoad = new List<string>();
        TessEngine.ParseLanguageString(string.Empty, language, toLoad, notToLoad);
        string primary = string.Empty;
        // As init_tesseract: the list grows while the config files name more languages.
        for (int index = 0; index < toLoad.Count; ++index)
        {
            string code = toLoad[index];
            if (TessEngine.IsStrInList(code, notToLoad))
            {
                continue;
            }
            LanguageData? data = LoadLanguage(dataDir, code, kernels, open, maxModelBytes);
            if (data == null)
            {
                failed.Add(code);
                continue;
            }
            languages[code] = data;
            if (primary.Length == 0)
            {
                primary = code;
            }
            TessEngine.ParseLanguageString(primary, SublangsOf(data), toLoad, notToLoad);
        }
        if (languages.Count == 0 && toLoad.Count != 0)
        {
            foreach (string code in failed)
            {
                TessLog.TPrintf("Failed loading language '" + code + "'\n");
            }
            TessLog.TPrintf("Tesseract couldn't load any languages!\n");
            throw new InvalidOperationException("Tesseract couldn't load any languages!");
        }
        return new TessModel(dataDir, language, oem, kernels, languages);
    }

    private static LanguageData? LoadLanguage(string dataDir, string code, KernelSet kernels, Func<string, TessdataManager?>? open,
                                              long maxModelBytes)
    {
        string path = dataDir + code + "." + TessEngine.kTrainedDataSuffix;
        TessdataManager? mgr;
        if (open != null)
        {
            mgr = open(code);
        }
        else
        {
            if (maxModelBytes != long.MaxValue)
            {
                var info = new System.IO.FileInfo(path);
                if (info.Exists && info.Length > maxModelBytes)
                {
                    throw new OcrLimitExceededException(OcrLimit.ModelBytes, info.Length, maxModelBytes);
                }
            }
            mgr = new TessdataManager();
            if (!mgr.Init(path))
            {
                mgr = null;
            }
        }
        if (mgr == null)
        {
            TessLog.TPrintf("Error opening data file " + path + "\n");
            TessLog.TPrintf("Please make sure the TESSDATA_PREFIX environment variable is set to your \"tessdata\" directory.\n");
            return null;
        }
        if (!mgr.IsComponentAvailable(TessdataType.TESSDATA_LSTM))
        {
            // The legacy engine is compiled out, so we cannot fall back to it.
            TessLog.TPrintf("Error: LSTM requested, but not present in " + path +
                            "; the legacy engine is disabled in this build, so there is no fallback.\n");
            return null;
        }
        var model = new LstmModelData();
        if (!model.Load(code, mgr, kernels))
        {
            TessLog.TPrintf("Error: Failed to load the LSTM model from " + path + "\n");
            return null;
        }
        return new LanguageData(model, mgr.GetComponentBytes(TessdataType.TESSDATA_LANG_CONFIG));
    }

    // The value of tessedit_load_sublangs that the config of a language gives.
    private static string SublangsOf(LanguageData data)
    {
        if (data.LangConfig.Length == 0)
        {
            return string.Empty;
        }
        var fp = new TFile();
        if (!fp.Open(data.LangConfig))
        {
            return string.Empty;
        }
        Action<string>? saved = TessLog.Sink;
        TessLog.Sink = static _ => { };
        try
        {
            var scratch = new LstmParams();
            ParamUtils.ReadParamsFromFp(SetParamConstraint.None, fp, scratch.GlobalParams, scratch.MemberParams);
            return scratch.LoadSublangsValue;
        }
        finally
        {
            TessLog.Sink = saved;
        }
    }
}
