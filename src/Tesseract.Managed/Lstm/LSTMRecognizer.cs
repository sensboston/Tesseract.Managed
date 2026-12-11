// Port of Tesseract 5.5.5 src/lstm/lstmrecognizer.h and src/lstm/lstmrecognizer.cpp
// (M1.5: the loading part. The recognizer loads the network graph, the unicharset and the
// recoder from a traineddata file. M1.8: recognition down to the network outputs and the
// decoding of labels to text).
//
// Ported: TrainingFlags, the default constructor, NumOutputs, NumInputs,
// training_iteration, sample_iteration, learning_rate, OutputLossType, SimpleTextOutput,
// IsIntMode, IntInput (with FirstWeightsAreFullyConnected), IsRecoding, IsTensorFlow,
// EnumerateLayers, GetLayer, GetLayerLearningRate, GetNetwork (the network string),
// GetAdamBeta, GetMomentum, GetUnicharset, GetRecoder, null_char, Load (without the
// dictionary), DeSerialize, LoadCharsets, LoadRecoder; M1.8: SetRandomSeed, scratch_space_,
// OutputStats, RecognizeLine (the overload that returns the inputs and the outputs, with the
// invert logic and the re-invert pass), RecognizeLine (the overload that returns words, up to
// the outputs), LabelsFromOutputs, LabelsViaSimpleText, DecodeLabels, DecodeLabel,
// DecodeSingleLabel.
//
// M2.6: LoadDictionary, GetDict, dict_ and search_ (RecodeBeamSearch), LabelsViaReEncode,
// and RecognizeLine(image_data, invert_threshold, debug, worst_dict_cert, line_box, words, ...)
// down to the beam search (RecognizeLineToBeam).
//
// Not ported:
// (M2.6 words: RecognizeLine(image_data, invert_threshold, debug, worst_dict_cert, line_box, words, ...)
// is complete: it calls ExtractBestPathAsWords and fills CTC_symbol_choices, segmented_timesteps and
// timesteps of the words in lstm_choice_mode.)
// - Dict::GlobalDawgCache: LoadDictionary gives the dictionary a private cache.
// - The debug block at the end of RecognizeLine (LabelsFromOutputs, DisplayForward,
//   DebugActivationPath): debug output only, GRAPHICS_DISABLED display and tprintf.
// - Training: the constructor with a language data path prefix (ccutil_ is reduced to the
//   unicharset), Serialize, SetIteration, ConvertToInt, ScaleLearningRate,
//   ScaleLayerLearningRate, SetLearningRate, SetLayerLearningRate.
// - DisplayForward, DisplayLSTMOutput, DebugActivationPath, DebugActivationRange and
//   debug_win_: GRAPHICS_DISABLED debug display.
using System;
using System.Collections.Generic;
using Leptonica;
using Tesseract.Arch;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using DictClass = Tesseract.Dict.Dict;

namespace Tesseract.Lstm;

/// <summary>lstmrecognizer.h: TrainingFlags. Enum indicating training mode control flags.</summary>
internal enum TrainingFlags
{
    TF_INT_MODE = 1,
    TF_COMPRESS_UNICHARSET = 64,
}

/// <summary>lstmrecognizer.h: LSTMRecognizer. Top-level line recognizer class for LSTM-based networks.</summary>
internal sealed class LSTMRecognizer
{
    // The part that is read from the traineddata and never changes (shared between the engines that use one model).
    private LstmModelData model_ = new LstmModelData();

    // === NOT SERIALIZED.
    // lstmrecognizer.h: randomizer_.
    private readonly TRand randomizer_ = new TRand();

    // lstmrecognizer.h: scratch_space_. Reusable scratch space for the forward pass.
    private readonly NetworkScratch scratch_space_ = new NetworkScratch();

    // lstmrecognizer.h: dict_. The dictionary used by the beam search (null without a dictionary).
    private DictClass? dict_;

    // The parameters that Dict registers (upstream: ccutil_.params()).
    private LstmParams? dictParams_;

    // lstmrecognizer.h: search_. The beam search, made on first use.
    private RecodeBeamSearch? search_;

    // lstmrecognizer.cpp: kDictRatio and kCertOffset, the arguments of the beam search of the
    // first RecognizeLine overload (M2.6).
    internal const double kDictRatio = 2.25;
    internal const double kCertOffset = -0.085;

    // lstmrecognizer.cpp: LSTMRecognizer::LSTMRecognizer().
    internal LSTMRecognizer()
    {
        scratch_space_.Randomizer = randomizer_;
    }

    // The loaded network, for the callers that walk the graph.
    internal Network GetNetworkObject() => model_.Network ?? throw new InvalidOperationException("No network is loaded.");

    // lstmrecognizer.h: NumOutputs().
    internal int NumOutputs() => GetNetworkObject().NumOutputs();

    // lstmrecognizer.h: training_iteration(). Return the training iterations.
    internal int TrainingIteration => model_.TrainingIteration;

    // lstmrecognizer.h: sample_iteration(). Return the sample iterations.
    internal int SampleIteration => model_.SampleIteration;

    // lstmrecognizer.h: learning_rate(). Return the learning rate.
    internal float LearningRate => model_.LearningRate;

    // lstmrecognizer.h: training_flags_, read access for the tests.
    internal int TrainingFlagsValue => model_.TrainingFlagsValue;

    // lstmrecognizer.h: OutputLossType().
    internal LossType OutputLossType()
    {
        if (model_.Network == null)
        {
            return LossType.LT_NONE;
        }
        StaticShape shape = new StaticShape();
        shape = model_.Network.OutputShape(shape);
        return shape.loss_type;
    }

    // lstmrecognizer.h: SimpleTextOutput().
    internal bool SimpleTextOutput() => OutputLossType() == LossType.LT_SOFTMAX;

    // lstmrecognizer.h: IsIntMode().
    internal bool IsIntMode() => (model_.TrainingFlagsValue & (int)TrainingFlags.TF_INT_MODE) != 0;

    // lstmrecognizer.cpp: FirstWeightsAreFullyConnected. Helper looks for the first layer
    // with weights below the given network. Returns 1 if it is a fully connected layer, 0
    // if it is something else and -1 if there is no layer with weights.
    private static int FirstWeightsAreFullyConnected(Network network)
    {
        switch (network.Type)
        {
            case NetworkType.NT_INPUT:
            case NetworkType.NT_CONVOLVE:
            case NetworkType.NT_MAXPOOL:
            case NetworkType.NT_RECONFIG:
                // These layers only copy or rearrange their input.
                return -1;
            case NetworkType.NT_SERIES:
                foreach (Network layer in ((Plumbing)network).Stack)
                {
                    int result = FirstWeightsAreFullyConnected(layer);
                    if (result >= 0)
                    {
                        return result;
                    }
                }
                return -1;
            case NetworkType.NT_LOGISTIC:
            case NetworkType.NT_POSCLIP:
            case NetworkType.NT_SYMCLIP:
            case NetworkType.NT_TANH:
            case NetworkType.NT_RELU:
            case NetworkType.NT_LINEAR:
            case NetworkType.NT_SOFTMAX:
            case NetworkType.NT_SOFTMAX_NO_CTC:
                return 1;
            default:
                return 0;
        }
    }

    // lstmrecognizer.cpp: LSTMRecognizer::IntInput. Returns true if the image has to be
    // converted to int8 for the network. The pixel values are scaled with estimates for
    // black and white, so many pixels are outside of the range [-1, 1], and the int8
    // conversion clips them. A model is trained with the unclipped float values, therefore
    // an int model reads the image as float, too, if its first layer with weights is a
    // fully connected layer, which can use a float input with int weights.
    internal bool IntInput()
    {
        return IsIntMode() && FirstWeightsAreFullyConnected(GetNetworkObject()) != 1;
    }

    // lstmrecognizer.h: IsRecoding(). True if recoder_ is active to re-encode text to a
    // smaller space.
    internal bool IsRecoding() => (model_.TrainingFlagsValue & (int)TrainingFlags.TF_COMPRESS_UNICHARSET) != 0;

    // lstmrecognizer.h: IsTensorFlow(). Returns true if the network is a TensorFlow network.
    internal bool IsTensorFlow() => GetNetworkObject().Type == NetworkType.NT_TENSORFLOW;

    // lstmrecognizer.h: EnumerateLayers(). Returns a vector of layer ids that can be passed
    // to other layer functions to access a specific layer.
    internal List<string> EnumerateLayers()
    {
        if (model_.Network == null || model_.Network.Type != NetworkType.NT_SERIES)
        {
            throw new TessErrorException("ASSERT_HOST(model_.Network != nullptr && model_.Network->type() == NT_SERIES) in LSTMRecognizer::EnumerateLayers");
        }
        Series series = (Series)model_.Network;
        List<string> layers = new List<string>();
        series.EnumerateLayers(null, layers);
        return layers;
    }

    // lstmrecognizer.h: GetLayer(). Returns a specific layer from its id (from
    // EnumerateLayers).
    internal Network? GetLayer(string id)
    {
        if (model_.Network == null || model_.Network.Type != NetworkType.NT_SERIES)
        {
            throw new TessErrorException("ASSERT_HOST(model_.Network != nullptr && model_.Network->type() == NT_SERIES) in LSTMRecognizer::GetLayer");
        }
        if (id.Length <= 1 || id[0] != ':')
        {
            throw new TessErrorException("ASSERT_HOST(id.length() > 1 && id[0] == ':') in LSTMRecognizer::GetLayer");
        }
        Series series = (Series)model_.Network;
        return series.GetLayer(id.Substring(1));
    }

    // lstmrecognizer.h: GetLayerLearningRate(). Returns the learning rate of the layer from
    // its id.
    internal float GetLayerLearningRate(string id)
    {
        if (model_.Network == null || model_.Network.Type != NetworkType.NT_SERIES)
        {
            throw new TessErrorException("ASSERT_HOST(model_.Network != nullptr && model_.Network->type() == NT_SERIES) in LSTMRecognizer::GetLayerLearningRate");
        }
        if (model_.Network.TestFlag(NetworkFlags.NF_LAYER_SPECIFIC_LR))
        {
            if (id.Length <= 1 || id[0] != ':')
            {
                throw new TessErrorException("ASSERT_HOST(id.length() > 1 && id[0] == ':') in LSTMRecognizer::GetLayerLearningRate");
            }
            Series series = (Series)model_.Network;
            return series.LayerLearningRate(id.Substring(1));
        }
        else
        {
            return model_.LearningRate;
        }
    }

    // lstmrecognizer.h: GetNetwork(). Return the network string.
    internal string GetNetwork() => model_.NetworkStr;

    // lstmrecognizer.h: GetAdamBeta(). Return the adam beta.
    internal float GetAdamBeta() => model_.AdamBeta;

    // lstmrecognizer.h: GetMomentum(). Return the momentum.
    internal float GetMomentum() => model_.Momentum;

    // lstmrecognizer.h: GetUnicharset(). Provides access to the UNICHARSET that this
    // classifier works with.
    internal UNICHARSET GetUnicharset() => model_.Unicharset;

    // lstmrecognizer.h: GetRecoder(). Provides access to the UnicharCompress that this
    // classifier works with.
    internal UnicharCompress GetRecoder() => model_.Recoder;

    // lstmrecognizer.h: NumInputs(). Accessors for textline image normalization.
    internal int NumInputs() => GetNetworkObject().NumInputs();

    // lstmrecognizer.h: null_char(). Return the null char index.
    internal int NullChar => model_.NullChar;

    // lstmrecognizer.cpp: LSTMRecognizer::Load. Loads a model from mgr, including the dictionary only if lang is not
    // empty. The model is read into a new LstmModelData that only this recognizer refers to; AttachModel does the same
    // for a model that other recognizers share.
    internal bool Load(ParamsVectors? params_, string lang, TessdataManager mgr, KernelSet? kernels = null)
    {
        LstmModelData data = new LstmModelData();
        if (!data.Load(lang, mgr, kernels))
        {
            return false;
        }
        AttachModel(data, params_, lang);
        return true;
    }

    // Uses a loaded model. The dictionary (if lang is not empty) is made on top of the shared dawgs, with the user words
    // and patterns that params_ names; the scratch space, the beam search and the Dict state belong to this recognizer.
    internal void AttachModel(LstmModelData data, ParamsVectors? params_, string lang)
    {
        model_ = data;
        dict_ = null;
        search_ = null;
        dictParams_ = null;
        attachParams_ = params_;
        attachLang_ = lang;
        if (lang.Length == 0)
        {
            return;
        }
        // Allow it to run without a dictionary.
        LoadDictionary(params_, lang);
    }

    // The arguments of AttachModel, kept for CloneForWorker.
    private ParamsVectors? attachParams_;
    private string attachLang_ = string.Empty;

    // The model that this recognizer refers to.
    internal LstmModelData ModelData => model_;

    // Not in upstream. Makes another recognizer over the same (shared, never written) model for a worker thread of the
    // parallel line recognition: its randomizer, scratch space, beam search and Dict state are its own, as for any engine
    // that shares a model (AttachModel). Must be called on the thread that owns this recognizer, because it reads the
    // parameters of the engine (user words and patterns).
    internal LSTMRecognizer CloneForWorker()
    {
        LSTMRecognizer clone = new LSTMRecognizer();
        clone.AttachModel(model_, attachParams_, attachLang_);
        return clone;
    }

    // Not in upstream. Releases the dictionary of a recognizer made by CloneForWorker.
    internal void DisposeClone()
    {
        dict_?.Dispose();
        dict_ = null;
        search_ = null;
    }

    // lstmrecognizer.h: GetDict(). Provides access to the Dict that this classifier works with.
    internal DictClass? GetDict() => dict_;

    // lstmrecognizer.cpp: LSTMRecognizer::LoadDictionary. Makes the dictionary of the language on top of the dawgs of the
    // model. The member parameters of Dict (user words and patterns files and the load flags) live in a LstmParams of the
    // recognizer, as upstream registers them in its ccutil_; params_ (may be null) is the set of parameters whose values
    // the four user_* parameters take (upstream dereferences it, so a caller there always passes one). The global dawg
    // cache of upstream is not ported: the dawgs are loaded once with the model.
    private bool LoadDictionary(ParamsVectors? params_, string lang)
    {
        dict_ = null;
        search_ = null;
        dictParams_ = new LstmParams();
        DictClass dict = new DictClass(model_.Unicharset, dictParams_.MemberParams, lang);
        if (params_ != null)
        {
            dict.user_words_file.ResetFrom(params_);
            dict.user_words_suffix.ResetFrom(params_);
            dict.user_patterns_file.ResetFrom(params_);
            dict.user_patterns_suffix.ResetFrom(params_);
        }
        if (model_.DictData != null)
        {
            dict.SetupFromShared(model_.DictData);
            if (dict.FinishLoad())
            {
                dict_ = dict;
                return true; // Success.
            }
        }
        TessLog.TPrintf("Failed to load any lstm-specific dictionaries for lang " + lang + "!!\n");
        dict.Dispose();
        return false;
    }

    // lstmrecognizer.cpp: LSTMRecognizer::DeSerialize. Reads from the given file. Returns false in case of error. If mgr
    // contains a unicharset and recoder, then they are taken from there, otherwise, they are part of the serialization in fp.
    internal bool DeSerialize(TessdataManager? mgr, TFile fp, KernelSet? kernels = null)
    {
        LstmModelData data = new LstmModelData();
        bool ok = data.DeSerialize(mgr, fp, kernels);
        model_ = data;
        return ok;
    }

    // lstmrecognizer.h: SetRandomSeed. Sets the random seed from the sample_iteration_.
    private void SetRandomSeed()
    {
        long seed = (long)model_.SampleIteration * 0x10000001L;
        randomizer_.set_seed(unchecked((ulong)seed));
        randomizer_.IntRand();
    }

    // lstmrecognizer.cpp: RecognizeLine, first overload. Recognizes the line image, contained
    // within image_data, returning the ratings matrix and matching box_word for each WERD_RES
    // in the output.
    internal void RecognizeLine(ImageData image_data, float invert_threshold, bool debug, double worst_dict_cert,
                                TBOX line_box, PointerVector<WERD_RES> words, int lstm_choice_mode,
                                int lstm_choice_amount)
    {
        if (!RecognizeLineToBeam(image_data, invert_threshold, debug, worst_dict_cert, lstm_choice_mode,
                                 out NetworkIO outputs, out float scale_factor))
        {
            return;
        }
        RecodeBeamSearch search = search_!;
        search.ExtractBestPathAsWords(line_box, scale_factor, debug, GetUnicharset(), words);
        if (lstm_choice_mode != 0)
        {
            search.extractSymbolChoices(GetUnicharset());
            for (int i = 0; i < lstm_choice_amount; ++i)
            {
                search.DecodeSecondaryBeams(outputs, kDictRatio, kCertOffset, worst_dict_cert, GetUnicharset());
                search.extractSymbolChoices(GetUnicharset());
            }
            search.segmentTimestepsByCharacters();
            uint char_it = 0;
            for (int i = 0; i < words.size(); ++i)
            {
                WERD_RES word = words[i]!;
                // The same segments as word.segmented_timesteps, in the type of the beam search.
                List<List<List<RecodeBeamSearch.Choice>>> word_segments = new List<List<List<RecodeBeamSearch.Choice>>>();
                for (int j = 0; j < word.end; ++j)
                {
                    if (char_it < search.ctc_choices.Count)
                    {
                        word.CTC_symbol_choices.Add(ToPairs(search.ctc_choices[(int)char_it]));
                    }
                    if (char_it < search.segmentedTimesteps.Count)
                    {
                        word.segmented_timesteps.Add(ToPairs(search.segmentedTimesteps[(int)char_it]));
                        word_segments.Add(search.segmentedTimesteps[(int)char_it]);
                    }
                    ++char_it;
                }
                word.timesteps = ToPairs(RecodeBeamSearch.combineSegmentedTimesteps(word_segments));
            }
            search.segmentedTimesteps.Clear();
            search.ctc_choices.Clear();
            search.excludedUnichars.Clear();
        }
    }

    // The vectors of pair<const char *, float> of WERD_RES hold the Choice entries of the beam search.
    private static List<(byte[] first, float second)> ToPairs(List<RecodeBeamSearch.Choice> choices)
    {
        List<(byte[] first, float second)> pairs = new List<(byte[] first, float second)>(choices.Count);
        foreach (RecodeBeamSearch.Choice choice in choices)
        {
            pairs.Add((choice.Character, choice.Value));
        }
        return pairs;
    }

    private static List<List<(byte[] first, float second)>> ToPairs(List<List<RecodeBeamSearch.Choice>> segment)
    {
        List<List<(byte[] first, float second)>> pairs = new List<List<(byte[] first, float second)>>(segment.Count);
        foreach (List<RecodeBeamSearch.Choice> timestep in segment)
        {
            pairs.Add(ToPairs(timestep));
        }
        return pairs;
    }

    // The part of the first RecognizeLine overload of upstream before ExtractBestPathAsWords: runs the
    // network on the line image and decodes the outputs with the beam search (search_ made on first use,
    // excludedUnichars cleared, Decode with kDictRatio, kCertOffset and worst_dict_cert). Returns false when
    // the network could not run (upstream returns without words). outputs and scale_factor are the results
    // of the second overload. The beam search stays in this recognizer: GetSearch() gives access to it, so a
    // caller can extract the best path.
    internal bool RecognizeLineToBeam(ImageData image_data, float invert_threshold, bool debug,
                                      double worst_dict_cert, int lstm_choice_mode, out NetworkIO outputs,
                                      out float scale_factor)
    {
        outputs = new NetworkIO();
        NetworkIO inputs = new NetworkIO();
        if (!RecognizeLine(image_data, invert_threshold, debug, false, false, out scale_factor, inputs, outputs))
        {
            return false;
        }
        DecodeOutputs(outputs, worst_dict_cert, lstm_choice_mode);
        return true;
    }

    // lstmrecognizer.cpp: the lines of RecognizeLine (first overload) that make search_ when it is null,
    // clear its excludedUnichars and decode the outputs with the dictionary ratio and certainty offset.
    internal RecodeBeamSearch DecodeOutputs(NetworkIO outputs, double worst_dict_cert, int lstm_choice_mode)
    {
        search_ ??= new RecodeBeamSearch(model_.Recoder, model_.NullChar, SimpleTextOutput(), dict_);
        search_.excludedUnichars.Clear();
        search_.Decode(outputs, kDictRatio, kCertOffset, worst_dict_cert, GetUnicharset(), lstm_choice_mode);
        return search_;
    }

    // The beam search of this recognizer (search_), null until the first decode.
    internal RecodeBeamSearch? GetSearch() => search_;

    // lstmrecognizer.cpp: LSTMRecognizer::OutputStats. Helper computes min and mean best
    // results in the output.
    internal void OutputStats(NetworkIO outputs, out float min_output, out float mean_output, out float sd)
    {
        const int kOutputScale = sbyte.MaxValue;
        STATS stats = new STATS(0, kOutputScale);
        for (int t = 0; t < outputs.Width(); ++t)
        {
            int best_label = outputs.BestLabel(t, out _);
            if (best_label != model_.NullChar)
            {
                float best_output = outputs.f(t)[best_label];
                stats.add((int)(kOutputScale * best_output), 1);
            }
        }
        // If the output is all nulls it could be that the photometric interpretation is wrong,
        // so make it look bad, so the other way can win, even if not great.
        if (stats.get_total() == 0)
        {
            min_output = 0.0f;
            mean_output = 0.0f;
            sd = 1.0f;
        }
        else
        {
            min_output = (float)stats.min_bucket() / kOutputScale;
            mean_output = (float)(stats.mean() / kOutputScale);
            sd = (float)(stats.sd() / kOutputScale);
        }
    }

    // lstmrecognizer.cpp: RecognizeLine, second overload. Recognizes the image_data, returning
    // the inputs and the outputs of the network and the scale factor from image to coords.
    internal bool RecognizeLine(ImageData image_data, float invert_threshold, bool debug, bool re_invert,
                                bool upside_down, out float scale_factor, NetworkIO inputs, NetworkIO outputs)
    {
        Network network = GetNetworkObject();
        // This ensures consistent recognition results.
        SetRandomSeed();
        int min_width = network.XScaleFactor();
        Pix? pix = Input.PrepareLSTMInputs(image_data, network, min_width, out scale_factor);
        if (pix == null)
        {
            TessLog.TPrintf("Line cannot be recognized!!\n");
            return false;
        }
        // Maximum width of image to train on.
        int kMaxImageWidth = 128 * pix.Height;
        if (network.IsTraining() && pix.Width > kMaxImageWidth)
        {
            TessLog.TPrintf("Image too large to learn!! Size = " + Network.I(pix.Width) + "x" +
                            Network.I(pix.Height) + "\n");
            return false;
        }
        if (upside_down)
        {
            Pix.Rotate180(pix, pix);
        }
        // Reduction factor from image to coords.
        scale_factor = min_width / scale_factor;
        inputs.int_mode = IntInput();
        SetRandomSeed();
        Input.PreparePixInput(network.InputShape(), pix, randomizer_, inputs);
        network.Forward(debug, inputs, null, scratch_space_, outputs);
        // Check for auto inversion.
        if (invert_threshold > 0.0f)
        {
            OutputStats(outputs, out float pos_min, out float pos_mean, out float pos_sd);
            if (pos_mean < invert_threshold)
            {
                // Run again inverted and see if it is any better.
                NetworkIO inv_inputs = new NetworkIO();
                NetworkIO inv_outputs = new NetworkIO();
                inv_inputs.int_mode = IntInput();
                SetRandomSeed();
                Pix.Invert(pix, pix);
                Input.PreparePixInput(network.InputShape(), pix, randomizer_, inv_inputs);
                network.Forward(debug, inv_inputs, null, scratch_space_, inv_outputs);
                OutputStats(inv_outputs, out float inv_min, out float inv_mean, out float inv_sd);
                if (inv_mean > pos_mean)
                {
                    // Inverted did better. Use inverted data.
                    if (debug)
                    {
                        TessLog.TPrintf("Inverting image: old min=" + pos_min + ", mean=" + pos_mean + ", sd=" + pos_sd +
                                        ", inv " + inv_min + "," + inv_mean + "," + inv_sd + "\n");
                    }
                    outputs.Assign(inv_outputs);
                    inputs.Assign(inv_inputs);
                }
                else if (re_invert)
                {
                    // Inverting was not an improvement, so undo and run again, so the outputs
                    // match the best forward result.
                    SetRandomSeed();
                    network.Forward(debug, inputs, null, scratch_space_, outputs);
                }
            }
        }
        return true;
    }

    // lstmrecognizer.cpp: LSTMRecognizer::DecodeLabels. Converts an array of labels to utf-8,
    // whether or not the labels are augmented with character boundaries. The result is the
    // byte string of upstream (std::string).
    internal byte[] DecodeLabels(List<int> labels)
    {
        List<byte> result = new List<byte>();
        int end = 1;
        for (int start = 0; start < labels.Count; start = end)
        {
            if (labels[start] == model_.NullChar)
            {
                end = start + 1;
            }
            else
            {
                result.AddRange(DecodeLabel(labels, start, out end, null));
            }
        }
        return result.ToArray();
    }

    // lstmrecognizer.cpp: LSTMRecognizer::LabelsFromOutputs. Converts the network output to a
    // sequence of labels. Outputs labels and start xcoords of each char, and each null_char_,
    // with an additional final xcoord for the end of the output. The conversion method is
    // determined by internal state.
    internal void LabelsFromOutputs(NetworkIO outputs, List<int> labels, List<int> xcoords)
    {
        if (SimpleTextOutput())
        {
            LabelsViaSimpleText(outputs, labels, xcoords);
        }
        else
        {
            LabelsViaReEncode(outputs, labels, xcoords);
        }
    }

    // lstmrecognizer.cpp: LSTMRecognizer::LabelsViaReEncode. As LabelsViaCTC except that this
    // function constructs the best path that contains only legal sequences of subcodes for
    // CJK.
    internal void LabelsViaReEncode(NetworkIO output, List<int> labels, List<int> xcoords)
    {
        search_ ??= new RecodeBeamSearch(model_.Recoder, model_.NullChar, SimpleTextOutput(), dict_);
        search_.Decode(output, 1.0, 0.0, RecodeBeamSearch.kMinCertainty, null);
        search_.ExtractBestPathAsLabels(labels, xcoords);
    }

    // lstmrecognizer.cpp: LSTMRecognizer::LabelsViaSimpleText. Converts the network output to
    // a sequence of labels, with scores, using the simple character model (each position is a
    // char, and the null_char_ is mainly intended for tail padding.)
    internal void LabelsViaSimpleText(NetworkIO output, List<int> labels, List<int> xcoords)
    {
        labels.Clear();
        xcoords.Clear();
        int width = output.Width();
        for (int t = 0; t < width; ++t)
        {
            int label = output.BestLabel(t, out _);
            if (label != model_.NullChar)
            {
                labels.Add(label);
                xcoords.Add(t);
            }
        }
        xcoords.Add(width);
    }

    private static readonly byte[] kNullBytes = System.Text.Encoding.ASCII.GetBytes("<null>");
    private static readonly byte[] kUndecodableBytes = System.Text.Encoding.ASCII.GetBytes("<Undecodable>");
    private static readonly byte[] kSpaceBytes = System.Text.Encoding.ASCII.GetBytes(" ");
    private static readonly byte[] kPartBytes = System.Text.Encoding.ASCII.GetBytes("..");

    // lstmrecognizer.cpp: LSTMRecognizer::DecodeLabel. Returns a string (UTF-8 bytes)
    // corresponding to the label starting at start. Sets end to the next start and, if
    // decoded is not null, decoded[0] to the unichar id.
    internal byte[] DecodeLabel(List<int> labels, int start, out int end, int[]? decoded)
    {
        end = start + 1;
        if (IsRecoding())
        {
            // Decode labels via recoder_.
            RecodedCharID code = new RecodedCharID();
            if (labels[start] == model_.NullChar)
            {
                if (decoded != null)
                {
                    code.Set(0, model_.NullChar);
                    decoded[0] = model_.Recoder.DecodeUnichar(code);
                }
                return kNullBytes;
            }
            int index = start;
            while (index < labels.Count && code.length() < RecodedCharID.kMaxCodeLen)
            {
                code.Set(code.length(), labels[index++]);
                while (index < labels.Count && labels[index] == model_.NullChar)
                {
                    ++index;
                }
                int uni_id = model_.Recoder.DecodeUnichar(code);
                // If the next label isn't a valid first code, then we need to continue
                // extending even if we have a valid uni_id from this prefix.
                if (uni_id != UNICHAR.INVALID_UNICHAR_ID &&
                    (index == labels.Count || code.length() == RecodedCharID.kMaxCodeLen ||
                     model_.Recoder.IsValidFirstCode(labels[index])))
                {
                    end = index;
                    if (decoded != null)
                    {
                        decoded[0] = uni_id;
                    }
                    if (uni_id == (int)SpecialUnicharCodes.UNICHAR_SPACE)
                    {
                        return kSpaceBytes;
                    }
                    return GetUnicharset().get_normed_unichar(uni_id);
                }
            }
            return kUndecodableBytes;
        }
        else
        {
            if (decoded != null)
            {
                decoded[0] = labels[start];
            }
            if (labels[start] == model_.NullChar)
            {
                return kNullBytes;
            }
            if (labels[start] == (int)SpecialUnicharCodes.UNICHAR_SPACE)
            {
                return kSpaceBytes;
            }
            return GetUnicharset().get_normed_unichar(labels[start]);
        }
    }

    // lstmrecognizer.cpp: LSTMRecognizer::DecodeSingleLabel. Returns a string corresponding to
    // a given single label id, falling back to a default of ".." for part of a multi-label
    // unichar-id.
    internal byte[] DecodeSingleLabel(int label)
    {
        if (label == model_.NullChar)
        {
            return kNullBytes;
        }
        if (IsRecoding())
        {
            // Decode label via recoder_.
            RecodedCharID code = new RecodedCharID();
            code.Set(0, label);
            label = model_.Recoder.DecodeUnichar(code);
            if (label == UNICHAR.INVALID_UNICHAR_ID)
            {
                return kPartBytes; // Part of a bigger code.
            }
        }
        if (label == (int)SpecialUnicharCodes.UNICHAR_SPACE)
        {
            return kSpaceBytes;
        }
        return GetUnicharset().get_normed_unichar(label);
    }
}
