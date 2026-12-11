# Changelog

## 1.0.0

First release.

- Managed port of Tesseract 5.5.5, LSTM engine (`--oem 1`): `.traineddata` loading, the network (int8 path of the fast
  models, float path of the best models), beam search, dictionaries, all page segmentation modes and the layout analysis.
- Layer 1: a mirror of `TessBaseAPI` with the result iterators and the renderers (text, hOCR, TSV, ALTO, PAGE XML, PDF).
- Layer 2: the .NET facade (`OcrModel`, `OcrEngine`, `OcrEnginePool`, immutable results, async and multi-page calls, input
  limits, `OcrModelStore` for verified model downloads).
- Exact mode is checked against native Tesseract 5.5.5; `OcrOptions.Enhanced` adds working resolution, background
  cleaning, dropping of unreliable lines and column reading order for scanned books.
- SIMD kernels: AVX2, SSSE3, SSE4.1 and AdvSimd with a portable fallback; NativeAOT, trimming and browser-wasm builds; a
  static PGO profile for NativeAOT consumers.
