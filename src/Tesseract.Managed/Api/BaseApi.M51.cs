// Port of the remaining non-renderer TessBaseAPI members from Tesseract 5.5.5 src/api/baseapi.cpp.
//
// Ported in this file and its M51 partials: input/language metadata, config and debug parameters, parameter printing,
// dictionary and unichar access, TesseractRect, text direction/length, component images, box and UNLV output, page
// processing, cache clearing and the other small public accessors.
//
// Not ported, and why:
// - ProcessPages supports filesystem images, TIFF pages and file lists. URL and stdin streaming are omitted because
//   managed code has no CURL or native FILE stream interface.
// - GetBlockTextOrientations requires blocks created by AutoPageSeg (PSM_AUTO or PSM_AUTO_OSD). Non-auto PSMs
//   create blocks with a null poly_block; upstream dereferences it without a check (undefined behavior).
// - PrintFontsTable is inside #ifndef DISABLED_LEGACY_ENGINE. DetectOrientationScript, DetectOS, GetOsdText,
//   AdaptToWordStr and ClearAdaptiveClassifier are also legacy-engine-only. ScrollView output methods are omitted.
//
// ClearPersistentCache sweeps unused DAWGs from all live engine-local caches. Unlike upstream's shared singleton, the
// managed Dict retains the per-engine cache model documented in architecture section 10.
// Methods preserve upstream baseapi.cpp names where the managed API exposes the corresponding operation.

using System;
using System.Collections.Generic;
using System.IO;
using Leptonica;
using Tesseract.CCMain;
using Tesseract.CCUtil;
using Tesseract.Dict;
using TessEngine = Tesseract.CCMain.Tesseract;

namespace Tesseract;

public sealed partial class TessBaseApi
{
    /// <summary>Mirrors TessBaseAPI::GetInitLanguagesAsString.</summary>
    public string GetInitLanguagesAsString()
    {
        return language_;
    }

    /// <summary>Mirrors TessBaseAPI::GetLoadedLanguagesAsVector.</summary>
    public List<string> GetLoadedLanguagesAsVector()
    {
        List<string> langs = new List<string>();
        if (tesseract_ != null)
        {
            langs.Add(tesseract_.lang);
            for (int i = 0; i < tesseract_.sub_langs_.Count; i++)
            {
                langs.Add(tesseract_.sub_langs_[i].lang);
            }
        }
        return langs;
    }

    /// <summary>Mirrors TessBaseAPI::GetAvailableLanguagesAsVector.</summary>
    public List<string> GetAvailableLanguagesAsVector()
    {
        List<string> langs = new List<string>();
        if (tesseract_ != null)
        {
            string[] files = Directory.GetFiles(tesseract_.datadir, "*.traineddata");
            for (int i = 0; i < files.Length; i++)
            {
                langs.Add(Path.GetFileNameWithoutExtension(files[i]));
            }
            string[] sorted = langs.ToArray();
            StdAlgorithms.Sort(sorted.AsSpan(), (a, b) => string.CompareOrdinal(a, b) < 0);
            return new List<string>(sorted);
        }
        return langs;
    }

    /// <summary>Mirrors TessBaseAPI::SetDebugVariable.</summary>
    public bool SetDebugVariable(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        return EnsureEngine().Params.SetDebugVariable(name, value);
    }

    /// <summary>Mirrors TessBaseAPI::ReadConfigFile.</summary>
    public void ReadConfigFile(string filename)
    {
        ArgumentNullException.ThrowIfNull(filename);
        tesseract_!.Params.ReadConfigFile(filename);
    }

    /// <summary>Mirrors TessBaseAPI::ReadDebugConfigFile.</summary>
    public void ReadDebugConfigFile(string filename)
    {
        ArgumentNullException.ThrowIfNull(filename);
        tesseract_!.Params.ReadDebugConfigFile(filename);
    }

    /// <summary>Mirrors TessBaseAPI::PrintVariables.</summary>
    public string PrintVariables()
    {
        return tesseract_!.Params.PrintVariables();
    }

    /// <summary>Mirrors TessBaseAPI::GetInputImage.</summary>
    public Pix? GetInputImage()
    {
        return tesseract_?.pix_original()?.Pix;
    }

    /// <summary>Mirrors TessBaseAPI::GetInputName.</summary>
    public string? GetInputName()
    {
        return input_file_.Length == 0 ? null : input_file_;
    }

    /// <summary>Mirrors TessBaseAPI::GetDatapath.</summary>
    public string GetDatapath()
    {
        return tesseract_!.datadir;
    }

    /// <summary>Mirrors TessBaseAPI::GetSourceYResolution.</summary>
    public int GetSourceYResolution()
    {
        if (thresholder_ == null)
        {
            return -1;
        }
        // The resolution of the caller's image (the same as upstream's unless the facade reduced the image).
        return thresholder_.GetOutputYResolution();
    }

    /// <summary>Mirrors TessBaseAPI::GetGradient.</summary>
    public float GetGradient()
    {
        return tesseract_!.gradient();
    }

    /// <summary>Mirrors TessBaseAPI::TesseractRect.</summary>
    public byte[]? TesseractRect(byte[] imageData, int bytesPerPixel, int bytesPerLine, int left, int top,
                                 int width, int height)
    {
        if (tesseract_ == null || width < 10 || height < 10)
        {
            return null;
        }
        int bitsPerPixel = bytesPerPixel == 0 ? 1 : bytesPerPixel * 8;
        SetImage(imageData, bytesPerLine * 8 / bitsPerPixel, height + top, bytesPerPixel, bytesPerLine);
        SetRectangle(left, top, width, height);
        return GetUTF8TextBytes();
    }

    /// <summary>Mirrors TessBaseAPI::IsValidCharacter.</summary>
    public bool IsValidCharacter(string utf8Character)
    {
        ArgumentNullException.ThrowIfNull(utf8Character);
        return tesseract_!.unicharset.contains_unichar(utf8Character);
    }

    /// <summary>Mirrors TessBaseAPI::GetUnichar.</summary>
    public string GetUnichar(int unicharId)
    {
        return System.Text.Encoding.UTF8.GetString(tesseract_!.unicharset.id_to_unichar(unicharId));
    }

    // baseapi.cpp: TessBaseAPI::GetDawg.
    internal Dawg? GetDawg(int index)
    {
        if (tesseract_ == null || index >= NumDawgs())
        {
            return null;
        }
        return tesseract_.getDict().GetDawg(index);
    }

    // baseapi.cpp: TessBaseAPI::NumDawgs.
    internal int NumDawgs()
    {
        return tesseract_ == null ? 0 : tesseract_.getDict().NumDawgs();
    }

    /// <summary>Mirrors TessBaseAPI::ClearPersistentCache.</summary>
    public static void ClearPersistentCache()
    {
        DawgCache.DeleteUnusedDawgsInAllCaches();
    }

    // baseapi.cpp: TessBaseAPI::SetDictFunc.
    internal void SetDictFunc(LetterIsOkayFunction function)
    {
        if (tesseract_ != null)
        {
            tesseract_.getDict().letter_is_okay_ = function;
        }
    }

    // baseapi.cpp: TessBaseAPI::SetProbabilityInContextFunc.
    internal void SetProbabilityInContextFunc(ProbabilityInContextFunction function)
    {
        if (tesseract_ != null)
        {
            tesseract_.getDict().probability_in_context_ = function;
            for (int i = 0; i < tesseract_.sub_langs_.Count; i++)
            {
                tesseract_.sub_langs_[i].getDict().probability_in_context_ = function;
            }
        }
    }

    // baseapi.h: TessBaseAPI::tesseract.
    internal TessEngine? tesseract()
    {
        return tesseract_;
    }

    /// <summary>Mirrors TessBaseAPI::oem.</summary>
    public OcrEngineMode oem()
    {
        return last_oem_requested_;
    }

    /// <summary>Mirrors TessBaseAPI::set_min_orientation_margin.</summary>
    public void set_min_orientation_margin(double margin)
    {
        tesseract_!.min_orientation_margin.SetValue(margin);
    }
}
