// Port of Tesseract 5.5.5 src/ccmain/tessedit.cpp (Tesseract::read_config_file, init_tesseract_lang_data,
// ParseLanguageString, init_tesseract, init_tesseract_internal, end_tesseract) and of CCUtil::main_setup
// (ccutil/ccutil.cpp), for the LSTM build (DISABLED_LEGACY_ENGINE): the engine mode is always
// OEM_LSTM_ONLY, the config and the parameters are replayed into the parameters of the engine, the LSTM
// recognizer and its dictionary are attached to the model, and the sub-languages are taken from
// tessedit_load_sublangs and from the + syntax of the language string.
//
// Differences from upstream, all for the shared model (TessModel):
// - Upstream reads the traineddata inside init_tesseract_lang_data. Here the traineddata is read once by TessModel.Load
//   (the network, the dawgs, the bytes of the config component, the kernels), and this class takes them from the
//   model: the config of the language is replayed into the parameters of this engine first, then the config files, then
//   the variables, as upstream does. Nothing the engine does changes the model.
// - A language that the engine asks for and the model does not have is reported as "Failed loading language", as
//   upstream reports a language whose traineddata cannot be read.
//
// Not ported, and why:
// - The branches under #ifndef DISABLED_LEGACY_ENGINE: the engine mode from the availability of the
//   components and from the oem argument (the oem argument is accepted and has no effect, as upstream
//   in this build), the legacy unicharset and the unichar ambiguities, the ParamsModel of the language
//   model, the params model of the sub-languages, CollectFonts, AssignIds and SetupUniversalFontIds.
// - CCUtil::main_setup on Windows: the lookup of a tessdata directory next to the executable, and the
//   compiled-in TESSDATA_PREFIX: this port has no installed layout. Without argv0 and without a
//   TESSDATA_PREFIX the data directory is "./", as upstream does when TESSDATA_PREFIX was not compiled in.
//
// Notes on fidelity:
// - Parameters are written to and read from the registry of the engine (LstmParams): the global part is
//   shared by the Tesseract objects of the sub-languages (LstmParams(LstmParams)), as the *_VAR parameters
//   of upstream are shared in the process.
// - Messages that upstream prints with tprintf go to TessLog.TPrintf.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Tesseract.Arch;
using Tesseract.CCUtil;
using Tesseract.Lstm;

namespace Tesseract.CCMain;

internal sealed partial class Tesseract
{
    // tessdatamanager.h: kTrainedDataSuffix.
    internal const string kTrainedDataSuffix = "traineddata";

    // ccutil.cpp: CCUtil::main_setup, the part that finds the data directory.
    // argv0 is the path to the directory with language files and config files; an actual value is used if not empty,
    // otherwise TESSDATA_PREFIX is used if it exists, else the current directory. The result ends with a separator.
    internal static string ComputeDataDir(string argv0, bool warn = true)
    {
        string datadir = string.Empty;
        string? tessdata_prefix = Environment.GetEnvironmentVariable("TESSDATA_PREFIX");

        // Ignore TESSDATA_PREFIX if there is no matching filesystem entry.
        if (tessdata_prefix != null && !(File.Exists(tessdata_prefix) || Directory.Exists(tessdata_prefix)))
        {
            if (warn)
            {
                TessLog.TPrintf("Warning: TESSDATA_PREFIX " + tessdata_prefix + " does not exist, ignore it\n");
            }
            tessdata_prefix = null;
        }

        if (argv0.Length != 0)
        {
            // Use tessdata prefix from the command line.
            datadir = argv0;
        }
        else if (!string.IsNullOrEmpty(tessdata_prefix))
        {
            // Use tessdata prefix from the environment.
            datadir = tessdata_prefix;
        }

        // datadir may still be empty:
        if (datadir.Length == 0)
        {
            datadir = "./";
        }

        // check for missing directory separator
        char lastchar = datadir[datadir.Length - 1];
        if (lastchar != '/' && lastchar != '\\')
        {
            datadir += '/';
        }
        return datadir;
    }

    // ccutil.cpp: CCUtil::main_setup. Set location of tessdata and name of image.
    internal void main_setup(string argv0, string basename)
    {
        imagebasename = basename; // name of image
        datadir = ComputeDataDir(argv0);
    }

    // tessedit.cpp: Tesseract::read_config_file.
    // Read a "config" file containing a set of variable, value pairs. Searches the standard places:
    // tessdata/configs, tessdata/tessconfigs and also accepts a relative or absolute path name.
    internal void read_config_file(string filename, SetParamConstraint constraint)
    {
        string path = datadir;
        path += "configs/";
        path += filename;
        if (File.Exists(path))
        {
            // fopen succeeded.
        }
        else
        {
            path = datadir;
            path += "tessconfigs/";
            path += filename;
            if (File.Exists(path))
            {
                // fopen succeeded.
            }
            else
            {
                path = filename;
            }
        }
        ParamUtils.ReadParamsFile(path, constraint, Params.GlobalParams, Params.MemberParams);
    }


    // tessedit.cpp: Tesseract::init_tesseract_lang_data.
    // Returns false if the model has no data for the language. Replays the config of the language, the config files and
    // the variables into the parameters of this engine, then makes the LSTM recognizer of this engine on the model data
    // of the language.
    // This function sets tessedit_oem_mode to OEM_LSTM_ONLY (the legacy engine is not in this build).
    internal bool init_tesseract_lang_data(TessModel model, string language, OcrEngineMode oem,
                                           IReadOnlyList<string>? configs, IReadOnlyList<string>? vars_vec,
                                           IReadOnlyList<string>? vars_values, bool set_only_non_debug_params)
    {
        // Set the language data path prefix
        lang = language.Length != 0 ? language : "eng";
        language_data_path_prefix = datadir;
        language_data_path_prefix += lang;
        language_data_path_prefix += ".";
        dict_.Lang = lang;
        dict_.LanguageDataPathPrefix = language_data_path_prefix;

        TessModel.LanguageData? data = model.FindLanguage(lang);
        if (data == null)
        {
            return false;
        }
        // DISABLED_LEGACY_ENGINE: the engine mode is OEM_LSTM_ONLY.
        tessedit_ocr_engine_mode.SetValue((int)OcrEngineMode.OEM_LSTM_ONLY);

        // If a language specific config file (lang.config) exists, load it in.
        if (data.LangConfig.Length != 0)
        {
            TFile fp = new TFile();
            if (fp.Open(data.LangConfig))
            {
                ParamUtils.ReadParamsFromFp(SetParamConstraint.None, fp, Params.GlobalParams, Params.MemberParams);
            }
        }

        SetParamConstraint set_params_constraint =
            set_only_non_debug_params ? SetParamConstraint.NonDebugOnly : SetParamConstraint.None;
        // Load tesseract variables from config files. This is done after loading
        // language-specific variables from [lang].traineddata file, so that custom
        // config files can override values in [lang].traineddata file.
        if (configs != null)
        {
            for (int i = 0; i < configs.Count; ++i)
            {
                read_config_file(configs[i], set_params_constraint);
            }
        }

        // Set params specified in vars_vec (done after setting params from config
        // files, so that params in vars_vec can override those from files).
        if (vars_vec != null && vars_values != null)
        {
            for (int i = 0; i < vars_vec.Count; ++i)
            {
                if (!ParamUtils.SetParam(vars_vec[i], vars_values[i], set_params_constraint, Params.GlobalParams,
                                         Params.MemberParams))
                {
                    TessLog.TPrintf("Warning: The parameter '" + vars_vec[i] + "' was not found.\n");
                }
            }
        }

        // The kernels were chosen when the model was loaded (upstream: SIMDDetect::Update, process wide). The value of
        // dotproduct names the method in use; setting it here, in the engine or later, selects nothing.
        Params.SetDotProductMethod(model.Kernels.Method);

        if (!tessedit_write_params_to_file.Empty())
        {
            try
            {
                string dumped = ParamUtils.PrintParamsToString(Params.GlobalParams, Params.MemberParams);
                File.WriteAllBytes(tessedit_write_params_to_file.CStr(), Encoding.UTF8.GetBytes(dumped));
            }
            catch (IOException)
            {
                TessLog.TPrintf("Failed to open " + tessedit_write_params_to_file.CStr() + " for writing params.\n");
            }
            catch (UnauthorizedAccessException)
            {
                TessLog.TPrintf("Failed to open " + tessedit_write_params_to_file.CStr() + " for writing params.\n");
            }
        }

        // If we are only loading the config file (and so not planning on doing any
        // recognition) then there's nothing else do here.
        if (tessedit_init_config_only)
        {
            return true;
        }

        // The various OcrEngineMode settings (see tesseract/publictypes.h) determine
        // which engine-specific data files need to be loaded. If LSTM_ONLY is
        // requested, the base Tesseract files are *Not* required.
        // The model data is shared; the recognizer (scratch space, beam search, dictionary state) is this engine's.
        lstm_recognizer_ = new LSTMRecognizer();
        lstm_recognizer_.AttachModel(data.Model, Params.MemberParams, lstm_use_matrix ? language : string.Empty);

        // Load the unicharset
        // Avoid requiring a unicharset when we aren't running base tesseract.
        unicharset.CopyFrom(lstm_recognizer_.GetUnicharset());
        if (unicharset.size() > UNICHARSET.MaxNumClasses)
        {
            TessLog.TPrintf("Error: Size of unicharset is greater than MAX_NUM_CLASSES\n");
            return false;
        }
        right_to_left_ = unicharset.major_right_to_left();
        return true;
    }

    // tessedit.cpp: IsStrInList.
    // Helper returns true if the given string is in the vector of strings.
    internal static bool IsStrInList(string str, List<string> str_list)
    {
        foreach (string i in str_list)
        {
            if (i == str)
            {
                return true;
            }
        }
        return false;
    }


    // tessedit.cpp: Tesseract::ParseLanguageString.
    // Parse a string of the form [~]<lang>[+[~]<lang>]*. Langs with no prefix get appended to to_load,
    // provided they are not in there already. Langs with ~ prefix get appended to not_to_load, provided
    // they are not in there already.
    internal void ParseLanguageString(string lang_str, List<string> to_load, List<string> not_to_load)
    {
        ParseLanguageString(lang, lang_str, to_load, not_to_load);
    }

    // The same with the language of the engine (upstream: the member lang) as an argument, for TessModel.Load.
    internal static void ParseLanguageString(string primary_lang, string lang_str, List<string> to_load, List<string> not_to_load)
    {
        string remains = lang_str;
        // Look whether the model file uses a prefix which must be applied to
        // included model files as well.
        string prefix = string.Empty;
        int found = primary_lang.LastIndexOf('/');
        if (found >= 0)
        {
            // A prefix was found.
            prefix = primary_lang.Substring(0, found + 1);
        }

        while (remains.Length != 0)
        {
            // Find the start of the lang code and which vector to add to.
            int start = 0;
            while (start < remains.Length && remains[start] == '+')
            {
                ++start;
            }
            List<string> target = to_load;
            if (start < remains.Length && remains[start] == '~')
            {
                target = not_to_load;
                ++start;
            }
            // Find the index of the end of the lang code in string start.
            int end = remains.Length - start;
            int plus = remains.IndexOf('+', start);
            if (plus >= 0 && plus - start < end)
            {
                end = plus - start;
            }
            string lang_code = remains.Substring(start, end);
            string next = remains.Substring(start + end);
            remains = next;
            lang_code = prefix + lang_code;
            // Check whether lang_code is already in the target vector and add.
            if (!IsStrInList(lang_code, target))
            {
                target.Add(lang_code);
            }
        }
    }

    // tessedit.cpp: Tesseract::init_tesseract, with a data path. Loads a model of its own for the language string
    // (TessModel.LoadInternal) and initializes from it, so there is one code path. The kernels follow the value of
    // dotproduct that the config files and the variables give. Returns 0 on success and -1 when no language could be
    // loaded. The manager argument is not used (the model reads the traineddata).
    internal int init_tesseract(string arg0, string textbase, string language, OcrEngineMode oem,
                                IReadOnlyList<string>? configs, IReadOnlyList<string>? vars_vec,
                                IReadOnlyList<string>? vars_values, bool set_only_non_debug_params,
                                TessdataManager? mgr = null)
    {
        TessModel model;
        try
        {
            model = TessModel.LoadForInit(arg0, language, oem, configs, vars_vec, vars_values, set_only_non_debug_params);
        }
        catch (InvalidOperationException)
        {
            return -1; // The messages are printed by the loader.
        }
        return init_tesseract(model, textbase, configs, vars_vec, vars_values, set_only_non_debug_params);
    }

    // tessedit.cpp: Tesseract::init_tesseract.
    // Initialize for potentially a set of languages defined by the language string of the model and recursively any
    // additional languages required by any language traineddata file (via tessedit_load_sublangs in its
    // config) that is loaded. See init_tesseract_internal for remaining args. Returns 0 on success and -1 when no
    // language could be loaded.
    internal int init_tesseract(TessModel model, string textbase, IReadOnlyList<string>? configs,
                                IReadOnlyList<string>? vars_vec, IReadOnlyList<string>? vars_values,
                                bool set_only_non_debug_params)
    {
        List<string> langs_to_load = new List<string>();
        List<string> langs_not_to_load = new List<string>();
        ParseLanguageString(model.Language, langs_to_load, langs_not_to_load);

        foreach (Tesseract old_lang in sub_langs_)
        {
            old_lang.Dispose();
        }
        // Set the basename, compute the data directory.
        imagebasename = textbase;
        datadir = model.DataDir;
        sub_langs_.Clear();

        // Find the first loadable lang and load into this.
        // Add any languages that this language requires
        bool loaded_primary = false;
        // Load the rest into sub_langs_.
        // WARNING: A range based for loop does not work here because langs_to_load
        // might be changed in the loop when a new submodel is found.
        for (int lang_index = 0; lang_index < langs_to_load.Count; ++lang_index)
        {
            string lang_to_load = langs_to_load[lang_index];
            if (!IsStrInList(lang_to_load, langs_not_to_load))
            {
                string lang_str = lang_to_load;
                Tesseract tess_to_init;
                if (!loaded_primary)
                {
                    tess_to_init = this;
                }
                else
                {
                    tess_to_init = new Tesseract(new LstmParams(Params));
                    tess_to_init.imagebasename = textbase;
                    tess_to_init.datadir = model.DataDir;
                }

                int result = tess_to_init.init_tesseract_internal(model, textbase, lang_str, model.Oem, configs, vars_vec,
                                                                  vars_values, set_only_non_debug_params);

                if (!loaded_primary)
                {
                    if (result < 0)
                    {
                        TessLog.TPrintf("Failed loading language '" + lang_str + "'\n");
                    }
                    else
                    {
                        ParseLanguageString(tess_to_init.tessedit_load_sublangs.CStr(), langs_to_load, langs_not_to_load);
                        loaded_primary = true;
                    }
                }
                else
                {
                    if (result < 0)
                    {
                        TessLog.TPrintf("Failed loading language '" + lang_str + "'\n");
                    }
                    else
                    {
                        sub_langs_.Add(tess_to_init);
                        // Add any languages that this language requires
                        ParseLanguageString(tess_to_init.tessedit_load_sublangs.CStr(), langs_to_load, langs_not_to_load);
                    }
                }
            }
        }
        if (!loaded_primary && langs_to_load.Count != 0)
        {
            TessLog.TPrintf("Tesseract couldn't load any languages!\n");
            return -1; // Couldn't load any language!
        }
        // The method that the kernels of the model use is the value of dotproduct (upstream: SIMDDetect::Update).
        Params.SetDotProductMethod(model.Kernels.Method);
        return 0;
    }

    // tessedit.cpp: Tesseract::init_tesseract_internal.
    // Common initialization for a single language. textbase is an optional output file basename (used
    // only for training), language is the language code to load, oem controls which engine(s) will
    // operate on the image, configs is the list of config filenames to load variables from (may be
    // null), vars_vec is an optional vector of variables to set and vars_values the corresponding values.
    // If set_only_non_debug_params is true, only params that do not contain "debug" in the name will be
    // set.
    internal int init_tesseract_internal(TessModel model, string textbase, string language, OcrEngineMode oem,
                                         IReadOnlyList<string>? configs, IReadOnlyList<string>? vars_vec,
                                         IReadOnlyList<string>? vars_values, bool set_only_non_debug_params)
    {
        if (!init_tesseract_lang_data(model, language, oem, configs, vars_vec, vars_values, set_only_non_debug_params))
        {
            return -1;
        }
        if (tessedit_init_config_only)
        {
            return 0;
        }
        // Only LSTM is used in this build, so the classifier's pre-trained templates and dictionary are not loaded.
        if (!program_editup(textbase, null, null))
        {
            return -1;
        }
        return 0; // Normal exit
    }

    // tessedit.cpp: Tesseract::end_tesseract.
    internal void end_tesseract()
    {
        end_recog();
    }
}
