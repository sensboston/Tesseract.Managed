// Port of tessdatamanager.h and tessdatamanager.cpp, Tesseract 5.5.5.
// Not ported: Serialize, SaveFile, CombineDataFiles, OverwriteEntry, OverwriteComponents,
// ExtractToFile and LoadArchiveFile are file-writing, training-tool, or libarchive paths;
// model recognition only loads proprietary traineddata files and reads their components.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Tesseract.CCUtil;

/// <summary>Component type values from ccutil/tessdatamanager.h.</summary>
internal enum TessdataType
{
    TESSDATA_LANG_CONFIG = 0,
    TESSDATA_UNICHARSET = 1,
    TESSDATA_AMBIGS = 2,
    TESSDATA_INTTEMP = 3,
    TESSDATA_PFFMTABLE = 4,
    TESSDATA_NORMPROTO = 5,
    TESSDATA_PUNC_DAWG = 6,
    TESSDATA_SYSTEM_DAWG = 7,
    TESSDATA_NUMBER_DAWG = 8,
    TESSDATA_FREQ_DAWG = 9,
    TESSDATA_FIXED_LENGTH_DAWGS = 10,
    TESSDATA_CUBE_UNICHARSET = 11,
    TESSDATA_CUBE_SYSTEM_DAWG = 12,
    TESSDATA_SHAPE_TABLE = 13,
    TESSDATA_BIGRAM_DAWG = 14,
    TESSDATA_UNAMBIG_DAWG = 15,
    TESSDATA_PARAMS_MODEL = 16,
    TESSDATA_LSTM = 17,
    TESSDATA_LSTM_PUNC_DAWG = 18,
    TESSDATA_LSTM_SYSTEM_DAWG = 19,
    TESSDATA_LSTM_NUMBER_DAWG = 20,
    TESSDATA_LSTM_UNICHARSET = 21,
    TESSDATA_LSTM_RECODER = 22,
    TESSDATA_VERSION = 23,
    TESSDATA_NUM_ENTRIES = 24
}

/// <summary>Loads and exposes components in a Tesseract traineddata file.</summary>
internal sealed class TessdataManager
{
    internal const int MaxTessdataEntries = 1000;
    internal const int ComponentCount = (int)TessdataType.TESSDATA_NUM_ENTRIES;

    private static readonly string[] suffixes =
    {
        "config", "unicharset", "unicharambigs", "inttemp", "pffmtable", "normproto",
        "punc-dawg", "word-dawg", "number-dawg", "freq-dawg", "fixed-length-dawgs",
        "cube-unicharset", "cube-word-dawg", "shapetable", "bigram-dawg", "unambig-dawg",
        "params-model", "lstm", "lstm-punc-dawg", "lstm-word-dawg", "lstm-number-dawg",
        "lstm-unicharset", "lstm-recoder", "version"
    };

    private readonly byte[][] entries = new byte[ComponentCount][];
    private string dataFileName = string.Empty;
    private bool loaded;
    private bool swap;

    /// <summary>TessdataManager constructor from ccutil/tessdatamanager.cpp.</summary>
    internal TessdataManager()
    {
        for (var i = 0; i < entries.Length; i++)
        {
            entries[i] = Array.Empty<byte>();
        }
    }

    /// <summary>Init from ccutil/tessdatamanager.cpp.</summary>
    internal bool Init(string fileName)
    {
        try
        {
            var info = new FileInfo(fileName);
            if (!info.Exists || info.Length < 0 || info.Length > TFile.MaximumFileBytes)
            {
                Clear();
                return false;
            }

            var bytes = File.ReadAllBytes(fileName);
            return LoadMemBuffer(fileName, bytes);
        }
        catch (IOException)
        {
            Clear();
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            Clear();
            return false;
        }
        catch (ArgumentException)
        {
            Clear();
            return false;
        }
        catch (OutOfMemoryException)
        {
            Clear();
            return false;
        }
    }

    /// <summary>LoadMemBuffer from ccutil/tessdatamanager.cpp.</summary>
    internal bool LoadMemBuffer(string name, byte[] bytes)
    {
        if (bytes == null || bytes.Length > TFile.MaximumFileBytes)
        {
            Clear();
            return false;
        }

        Clear();
        dataFileName = name ?? string.Empty;
        try
        {
            return LoadMemBufferCore(bytes);
        }
        catch (OutOfMemoryException)
        {
            ClearEntries();
            return false;
        }
    }

    /// <summary>Traineddata directory parsing from ccutil/tessdatamanager.cpp.</summary>
    private bool LoadMemBufferCore(byte[] bytes)
    {
        var file = new TFile();
        if (!file.Open(bytes) || !file.DeSerialize(out uint numEntries))
        {
            return false;
        }

        swap = numEntries > MaxTessdataEntries;
        file.SetSwap(swap);
        if (swap)
        {
            numEntries = System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(numEntries);
        }

        if (numEntries > MaxTessdataEntries || numEntries > (uint)(file.RemainingBytes / sizeof(long)))
        {
            return false;
        }

        var offsets = new long[(int)numEntries];
        if (!file.DeSerialize(offsets.AsSpan()))
        {
            return false;
        }

        var headerSize = sizeof(uint) + (long)numEntries * sizeof(long);
        long previousOffset = headerSize - 1;
        for (var index = 0; index < offsets.Length; index++)
        {
            var componentOffset = offsets[index];
            if (componentOffset < 0)
            {
                continue;
            }

            if (componentOffset < headerSize || componentOffset > bytes.Length || componentOffset < previousOffset)
            {
                ClearEntries();
                return false;
            }

            var nextIndex = index + 1;
            while (nextIndex < offsets.Length && offsets[nextIndex] == -1)
            {
                nextIndex++;
            }

            var endOffset = nextIndex < offsets.Length ? offsets[nextIndex] : bytes.Length;
            if (endOffset < componentOffset || endOffset > bytes.Length)
            {
                ClearEntries();
                return false;
            }

            if (index < ComponentCount)
            {
                var componentSize = checked((int)(endOffset - componentOffset));
                if (componentSize > TFile.MaximumFileBytes)
                {
                    ClearEntries();
                    return false;
                }

                entries[index] = bytes.AsSpan((int)componentOffset, componentSize).ToArray();
            }

            previousOffset = componentOffset;
        }

        if (entries[(int)TessdataType.TESSDATA_VERSION].Length == 0)
        {
            entries[(int)TessdataType.TESSDATA_VERSION] = Encoding.UTF8.GetBytes("Pre-4.0.0");
        }

        loaded = true;
        return true;
    }

    /// <summary>GetDataFileName from ccutil/tessdatamanager.h.</summary>
    internal string GetDataFileName()
    {
        return dataFileName;
    }

    /// <summary>is_loaded from ccutil/tessdatamanager.h.</summary>
    internal bool IsLoaded => loaded;

    /// <summary>swap from ccutil/tessdatamanager.h.</summary>
    internal bool Swap => swap;

    /// <summary>IsComponentAvailable from ccutil/tessdatamanager.h.</summary>
    internal bool IsComponentAvailable(TessdataType type)
    {
        return IsValidType(type) && entries[(int)type].Length != 0;
    }

    /// <summary>GetComponent from ccutil/tessdatamanager.cpp.</summary>
    internal bool GetComponent(TessdataType type, TFile file)
    {
        if (!loaded && !Init(dataFileName))
        {
            return false;
        }

        return GetComponent((TessdataType)type, file, false);
    }

    /// <summary>The bytes of a component, empty if it is not there. The array is shared with the manager and must not be written.</summary>
    internal byte[] GetComponentBytes(TessdataType type)
    {
        return IsValidType(type) ? entries[(int)type] : Array.Empty<byte>();
    }

    /// <summary>GetComponent const overload from ccutil/tessdatamanager.cpp.</summary>
    internal bool GetComponent(TessdataType type, TFile file, bool requireLoaded)
    {
        if (!IsValidType(type) || file == null || (requireLoaded && !loaded))
        {
            return false;
        }

        var component = entries[(int)type];
        if (component.Length == 0 || !file.Open(component))
        {
            return false;
        }

        file.SetSwap(swap);
        return true;
    }

    /// <summary>VersionString from ccutil/tessdatamanager.cpp.</summary>
    internal string VersionString()
    {
        var version = entries[(int)TessdataType.TESSDATA_VERSION];
        return version.Length == 0 ? string.Empty : Encoding.UTF8.GetString(version);
    }

    /// <summary>IsBaseAvailable from ccutil/tessdatamanager.h.</summary>
    internal bool IsBaseAvailable()
    {
        return IsComponentAvailable(TessdataType.TESSDATA_UNICHARSET) &&
               IsComponentAvailable(TessdataType.TESSDATA_INTTEMP);
    }

    /// <summary>IsLSTMAvailable from ccutil/tessdatamanager.h.</summary>
    internal bool IsLSTMAvailable()
    {
        return IsComponentAvailable(TessdataType.TESSDATA_LSTM);
    }

    /// <summary>Directory from ccutil/tessdatamanager.cpp.</summary>
    internal string Directory()
    {
        var output = new StringBuilder();
        output.Append("Version:").Append(VersionString()).Append('\n');
        long currentOffset = ComponentCount * sizeof(long);
        for (var i = 0; i < ComponentCount; i++)
        {
            if (entries[i].Length == 0)
            {
                continue;
            }

            output.Append(i).Append(':').Append(suffixes[i]).Append(":size=")
                .Append(entries[i].Length).Append(", offset=").Append(currentOffset).Append('\n');
            currentOffset += entries[i].Length;
        }

        return output.ToString();
    }

    /// <summary>kTessdataFileSuffixes from ccutil/tessdatamanager.h.</summary>
    internal static string SuffixForType(TessdataType type)
    {
        return IsValidType(type) ? suffixes[(int)type] : string.Empty;
    }

    /// <summary>TessdataTypeFromFileSuffix from ccutil/tessdatamanager.cpp.</summary>
    internal static bool TessdataTypeFromFileSuffix(string suffix, out TessdataType type)
    {
        type = TessdataType.TESSDATA_NUM_ENTRIES;
        for (var i = 0; i < suffixes.Length; i++)
        {
            if (string.Equals(suffixes[i], suffix, StringComparison.Ordinal))
            {
                type = (TessdataType)i;
                return true;
            }
        }

        return false;
    }

    /// <summary>TessdataTypeFromFileName from ccutil/tessdatamanager.cpp.</summary>
    internal static bool TessdataTypeFromFileName(string fileName, out TessdataType type)
    {
        type = TessdataType.TESSDATA_NUM_ENTRIES;
        if (string.IsNullOrEmpty(fileName))
        {
            return false;
        }

        var period = fileName.LastIndexOf('.');
        return period >= 0 && period < fileName.Length - 1 &&
               TessdataTypeFromFileSuffix(fileName[(period + 1)..], out type);
    }

    /// <summary>Clear from ccutil/tessdatamanager.cpp.</summary>
    internal void Clear()
    {
        ClearEntries();
        dataFileName = string.Empty;
        loaded = false;
        swap = false;
    }

    /// <summary>Clear entry arrays from ccutil/tessdatamanager.cpp.</summary>
    private void ClearEntries()
    {
        for (var i = 0; i < entries.Length; i++)
        {
            entries[i] = Array.Empty<byte>();
        }

        loaded = false;
    }

    /// <summary>Type range validation for TessdataManager methods.</summary>
    private static bool IsValidType(TessdataType type)
    {
        return (uint)type < ComponentCount;
    }
}
