// Port of the OcrEngineMode enum of Tesseract 5.5.5 include/tesseract/publictypes.h.

namespace Tesseract;

/// <summary>When Tesseract/Cube is run, which engine is used (publictypes.h: OcrEngineMode).</summary>
public enum OcrEngineMode
{
    /// <summary>Run Tesseract only - fastest; legacy engine, not in this build.</summary>
    OEM_TESSERACT_ONLY = 0,
    /// <summary>Run just the LSTM line recognizer.</summary>
    OEM_LSTM_ONLY = 1,
    /// <summary>Run the LSTM recognizer, but allow fallback to Tesseract.</summary>
    OEM_TESSERACT_LSTM_COMBINED = 2,
    /// <summary>Specify this mode when calling init_tesseract.</summary>
    OEM_DEFAULT = 3,
    /// <summary>Number of OEMs</summary>
    OEM_COUNT,
}
