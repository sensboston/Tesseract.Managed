// Port of Tesseract 5.5.5 src/textord/tovars.h and tovars.cpp: the global parameters of the word
// spacing and pitch stages of textord.
//
// Upstream they are file-scope parameters (BOOL_VAR, INT_VAR and double_VAR) read by topitch, tospace,
// wordseg and the other stages; here they are created by LstmParams (CCUtil/Params.cs) in the
// native registration order and this class holds them by name, like the Textord and EdgBlob classes.

using Tesseract.CCUtil;

namespace Tesseract.Textord;

/// <summary>The parameters of tovars.cpp.</summary>
internal sealed class Tovars
{
    internal readonly BoolParam textord_show_initial_words;
    internal readonly BoolParam textord_blocksall_fixed;
    internal readonly BoolParam textord_blocksall_prop;
    internal readonly BoolParam textord_pitch_scalebigwords;
    internal readonly IntParam textord_dotmatrix_gap;
    internal readonly IntParam textord_debug_block;
    internal readonly IntParam textord_pitch_range;
    internal readonly IntParam textord_words_veto_power;
    internal readonly DoubleParam textord_wordstats_smooth_factor;
    internal readonly DoubleParam textord_words_maxspace;
    internal readonly DoubleParam textord_words_default_maxspace;
    internal readonly DoubleParam textord_words_default_minspace;
    internal readonly DoubleParam textord_words_min_minspace;
    internal readonly DoubleParam textord_words_default_nonspace;
    internal readonly DoubleParam textord_words_initial_lower;
    internal readonly DoubleParam textord_words_initial_upper;
    internal readonly DoubleParam textord_words_minlarge;
    internal readonly DoubleParam textord_words_pitchsd_threshold;
    internal readonly DoubleParam textord_words_def_fixed;
    internal readonly DoubleParam textord_words_def_prop;
    internal readonly DoubleParam textord_pitch_rowsimilarity;
    internal readonly DoubleParam words_initial_lower;
    internal readonly DoubleParam words_initial_upper;
    internal readonly DoubleParam words_default_prop_nonspace;
    internal readonly DoubleParam words_default_fixed_space;
    internal readonly DoubleParam words_default_fixed_limit;
    internal readonly DoubleParam textord_words_definite_spread;
    internal readonly DoubleParam textord_spacesize_ratioprop;
    internal readonly DoubleParam textord_fpiqr_ratio;
    internal readonly DoubleParam textord_max_pitch_iqr;

    // tovars.cpp: the *_VAR declarations, found in the registry of the engine by name.
    internal Tovars(ParamsVectors globalParams)
    {
        textord_show_initial_words = ParamsLookup.FindBool(globalParams, "textord_show_initial_words");
        textord_blocksall_fixed = ParamsLookup.FindBool(globalParams, "textord_blocksall_fixed");
        textord_blocksall_prop = ParamsLookup.FindBool(globalParams, "textord_blocksall_prop");
        textord_pitch_scalebigwords = ParamsLookup.FindBool(globalParams, "textord_pitch_scalebigwords");
        textord_dotmatrix_gap = ParamsLookup.FindInt(globalParams, "textord_dotmatrix_gap");
        textord_debug_block = ParamsLookup.FindInt(globalParams, "textord_debug_block");
        textord_pitch_range = ParamsLookup.FindInt(globalParams, "textord_pitch_range");
        textord_words_veto_power = ParamsLookup.FindInt(globalParams, "textord_words_veto_power");
        textord_wordstats_smooth_factor = ParamsLookup.FindDouble(globalParams, "textord_wordstats_smooth_factor");
        textord_words_maxspace = ParamsLookup.FindDouble(globalParams, "textord_words_maxspace");
        textord_words_default_maxspace = ParamsLookup.FindDouble(globalParams, "textord_words_default_maxspace");
        textord_words_default_minspace = ParamsLookup.FindDouble(globalParams, "textord_words_default_minspace");
        textord_words_min_minspace = ParamsLookup.FindDouble(globalParams, "textord_words_min_minspace");
        textord_words_default_nonspace = ParamsLookup.FindDouble(globalParams, "textord_words_default_nonspace");
        textord_words_initial_lower = ParamsLookup.FindDouble(globalParams, "textord_words_initial_lower");
        textord_words_initial_upper = ParamsLookup.FindDouble(globalParams, "textord_words_initial_upper");
        textord_words_minlarge = ParamsLookup.FindDouble(globalParams, "textord_words_minlarge");
        textord_words_pitchsd_threshold = ParamsLookup.FindDouble(globalParams, "textord_words_pitchsd_threshold");
        textord_words_def_fixed = ParamsLookup.FindDouble(globalParams, "textord_words_def_fixed");
        textord_words_def_prop = ParamsLookup.FindDouble(globalParams, "textord_words_def_prop");
        textord_pitch_rowsimilarity = ParamsLookup.FindDouble(globalParams, "textord_pitch_rowsimilarity");
        words_initial_lower = ParamsLookup.FindDouble(globalParams, "words_initial_lower");
        words_initial_upper = ParamsLookup.FindDouble(globalParams, "words_initial_upper");
        words_default_prop_nonspace = ParamsLookup.FindDouble(globalParams, "words_default_prop_nonspace");
        words_default_fixed_space = ParamsLookup.FindDouble(globalParams, "words_default_fixed_space");
        words_default_fixed_limit = ParamsLookup.FindDouble(globalParams, "words_default_fixed_limit");
        textord_words_definite_spread = ParamsLookup.FindDouble(globalParams, "textord_words_definite_spread");
        textord_spacesize_ratioprop = ParamsLookup.FindDouble(globalParams, "textord_spacesize_ratioprop");
        textord_fpiqr_ratio = ParamsLookup.FindDouble(globalParams, "textord_fpiqr_ratio");
        textord_max_pitch_iqr = ParamsLookup.FindDouble(globalParams, "textord_max_pitch_iqr");
    }
}
