// What is read from the LSTM component of a traineddata file and never changes afterwards: the network (weights and
// kernels), the unicharset, the recoder, the training record fields, and the dawgs that the dictionary of the language
// needs. Not part of upstream: there each LSTMRecognizer owns its copy of these (lstmrecognizer.h), here an
// LSTMRecognizer is the per-engine part (scratch space, beam search, Dict state) and refers to one of these objects, which
// engines can share. Nothing in this class is written after Load or DeSerialize returned.
using System;
using Tesseract.Arch;
using Tesseract.CCUtil;
using DictClass = Tesseract.Dict.Dict;
using DictModelData = Tesseract.Dict.DictModelData;

namespace Tesseract.Lstm;

internal sealed class LstmModelData
{
    // lstmrecognizer.h: network_. The network hierarchy.
    internal Network? Network { get; private set; }

    // lstmrecognizer.h: ccutil_.unicharset. The unicharset. Only the unicharset element is serialized.
    internal UNICHARSET Unicharset { get; } = new UNICHARSET();

    // lstmrecognizer.h: recoder_. For backward compatibility, recoder_ is serialized iff
    // training_flags_ & TF_COMPRESS_UNICHARSET. Further encode/decode ccutil_.unicharset's ids to simplify the unicharset.
    internal UnicharCompress Recoder { get; } = new UnicharCompress();

    // lstmrecognizer.h: network_str_.
    internal string NetworkStr { get; private set; } = string.Empty;

    // lstmrecognizer.h: training_flags_. See enum TrainingFlags.
    internal int TrainingFlagsValue { get; private set; }

    // lstmrecognizer.h: training_iteration_ and sample_iteration_.
    internal int TrainingIteration { get; private set; }

    internal int SampleIteration { get; private set; }

    // lstmrecognizer.h: null_char_. Index in softmax of null character. May take the value UNICHAR_BROKEN or
    // ccutil_.unicharset.size(). Must be smaller than the number of outputs of the network, as it is used as an index into
    // the softmax output; a model with an out-of-range value is rejected when it is loaded.
    internal int NullChar { get; private set; } = (int)SpecialUnicharCodes.UNICHAR_BROKEN;

    // lstmrecognizer.h: learning_rate_, momentum_, adam_beta_.
    internal float LearningRate { get; private set; }

    internal float Momentum { get; private set; }

    internal float AdamBeta { get; private set; }

    // The dawgs of the dictionary (null if the model was loaded without a language).
    internal DictModelData? DictData { get; private set; }

    // lstmrecognizer.cpp: LSTMRecognizer::Load, the part that reads the model. Loads a model from mgr, with the dawgs
    // of the dictionary only if lang is not empty. The kernels are the ones the weights are shaped for (null: the
    // ones that the static fields of SimdDetect describe, for the unit tests).
    internal bool Load(string lang, TessdataManager mgr, KernelSet? kernels)
    {
        TFile fp = new TFile();
        if (!mgr.GetComponent(TessdataType.TESSDATA_LSTM, fp))
        {
            return false;
        }
        if (!DeSerialize(mgr, fp, kernels))
        {
            return false;
        }
        // Recoded codes are used as indices into the network softmax output
        // (top_n_flags_/outputs), sized to the network output count. The recoder is
        // loaded independently of the network, so tie it to that count: a corrupt
        // model with a code range wider than the softmax would index out of bounds
        // during beam search. This covers both the recoding and the pass-through
        // recoder.
        //
        // It applies only when the network actually has a softmax to index into;
        // a zero-output network has no softmax array, so the recoder's code range
        // cannot point out of bounds and the check is skipped.
        Network network = Network ?? throw new InvalidOperationException("No network is loaded.");
        if (network.NumOutputs() > 0 && Recoder.code_range() > network.NumOutputs())
        {
            TessLog.TPrintf("Error: recoder code range " + Network.I(Recoder.code_range()) +
                            " exceeds network output count " + Network.I(network.NumOutputs()) + "\n");
            return false;
        }
        if (lang.Length != 0)
        {
            LoadDictionaryData(lang, mgr);
        }
        return true;
    }

    // The dawgs of the dictionary, loaded once with the default parameters of Dict (the load_*_dawg parameters of the
    // engine are not read by Dict either; see LSTMRecognizer.LoadDictionary). The user words and patterns are not here:
    // they depend on the parameters of each engine.
    private void LoadDictionaryData(string lang, TessdataManager mgr)
    {
        LstmParams dictParams = new LstmParams();
        DictClass dict = new DictClass(Unicharset, dictParams.MemberParams, lang);
        dict.SetupForLoad(null);
        dict.LoadLSTM(lang, mgr);
        DictData = dict.ExportShared();
    }

    // lstmrecognizer.cpp: LSTMRecognizer::DeSerialize. Reads from the given file. Returns false in case of error. If mgr
    // contains a unicharset and recoder, then they are taken from there, otherwise, they are part of the serialization in fp.
    internal bool DeSerialize(TessdataManager? mgr, TFile fp, KernelSet? kernels)
    {
        Network = Network.CreateFromFile(fp, kernels);
        if (Network == null)
        {
            return false;
        }
        bool include_charsets = mgr == null || !mgr.IsComponentAvailable(TessdataType.TESSDATA_LSTM_RECODER) ||
                                !mgr.IsComponentAvailable(TessdataType.TESSDATA_LSTM_UNICHARSET);
        if (include_charsets && !Unicharset.load_from_file(fp, false))
        {
            return false;
        }
        if (!fp.DeSerialize(out string networkStr))
        {
            return false;
        }
        NetworkStr = networkStr;
        if (!fp.DeSerialize(out int trainingFlags))
        {
            return false;
        }
        TrainingFlagsValue = trainingFlags;
        if (!fp.DeSerialize(out int trainingIteration))
        {
            return false;
        }
        TrainingIteration = trainingIteration;
        if (!fp.DeSerialize(out int sampleIteration))
        {
            return false;
        }
        SampleIteration = sampleIteration;
        if (!fp.DeSerialize(out int nullChar))
        {
            return false;
        }
        NullChar = nullChar;
        // null_char_ is used as an index into the network softmax output
        // (top_n_flags_/outputs), so it must lie within the output range. A
        // corrupt or malicious model may store a negative or oversized value,
        // which would index out of bounds during recognition, so reject it here.
        if (NullChar < 0 || NullChar >= Network.NumOutputs())
        {
            TessLog.TPrintf("Error: null_char " + Network.I(NullChar) + " out of range for network with " +
                            Network.I(Network.NumOutputs()) + " outputs\n");
            return false;
        }
        if (!fp.DeSerialize(out float adamBeta))
        {
            return false;
        }
        AdamBeta = adamBeta;
        if (!fp.DeSerialize(out float learningRate))
        {
            return false;
        }
        LearningRate = learningRate;
        if (!fp.DeSerialize(out float momentum))
        {
            return false;
        }
        Momentum = momentum;
        if (include_charsets && !LoadRecoder(fp))
        {
            return false;
        }
        if (!include_charsets && !LoadCharsets(mgr!))
        {
            return false;
        }
        Network.CacheXScaleFactor(Network.XScaleFactor());
        return true;
    }

    // lstmrecognizer.cpp: LSTMRecognizer::LoadCharsets. Loads the charsets from mgr.
    internal bool LoadCharsets(TessdataManager mgr)
    {
        TFile fp = new TFile();
        if (!mgr.GetComponent(TessdataType.TESSDATA_LSTM_UNICHARSET, fp))
        {
            return false;
        }
        if (!Unicharset.load_from_file(fp, false))
        {
            return false;
        }
        if (!mgr.GetComponent(TessdataType.TESSDATA_LSTM_RECODER, fp))
        {
            return false;
        }
        if (!LoadRecoder(fp))
        {
            return false;
        }
        return true;
    }

    // lstmrecognizer.cpp: LSTMRecognizer::LoadRecoder. Loads the Recoder.
    internal bool LoadRecoder(TFile fp)
    {
        if ((TrainingFlagsValue & (int)TrainingFlags.TF_COMPRESS_UNICHARSET) != 0)
        {
            if (!Recoder.DeSerialize(fp))
            {
                return false;
            }
            RecodedCharID code = new RecodedCharID();
            Recoder.EncodeUnichar((uint)SpecialUnicharCodes.UNICHAR_SPACE, code);
            if (code[0] != (int)SpecialUnicharCodes.UNICHAR_SPACE)
            {
                TessLog.TPrintf("Space was garbled in recoding!!\n");
                return false;
            }
        }
        else
        {
            Recoder.SetupPassThrough(Unicharset);
            TrainingFlagsValue |= (int)TrainingFlags.TF_COMPRESS_UNICHARSET;
        }
        return true;
    }
}
