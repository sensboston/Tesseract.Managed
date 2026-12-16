# Changelog

## Models 4.1.1

- The model packages (`Tesseract.Managed.Models.<code>`) copy their models again. 4.1.0, packed on Linux, held them at
  `fast/` and `best/` instead of `tessdata/fast` and `tessdata/best`, where their targets look, so an application got no
  model from them; the models themselves are the same. The packing names every model file with its folder and checks the
  layout of each package before it is published.

## 1.2.0

- The raw pixel calls (`OcrEngine.Recognize`, `RecognizeAsync`, `Analyze`, `AnalyzeAsync`, `OcrEnginePool.RecognizeAsync`,
  `AnalyzeAsync`) have overloads with the resolution of the pixels. With it the pixels are read as a `Pix` of that
  resolution would be, so `WorkingResolution` and `CleanBackground` apply to them too. Without it Tesseract takes raw
  pixels for 70 ppi, which on a scan of a higher resolution gives another layout and other words; the overloads without
  the resolution are unchanged.

## 1.1.0

- `OcrEngine.Analyze` and `AnalyzeAsync` (Pix, file, stream, raw pixels) and `OcrEnginePool.AnalyzeAsync`: the layout
  analysis alone (`TessBaseAPI::AnalyseLayout`), without word recognition. The page has the blocks, paragraphs and lines
  with their boxes, types, polygons, orientation and baselines, in the same coordinates as `Recognize` with the same
  options (`Region`, `WorkingResolution`, `CleanBackground`, `ColumnReadingOrder`); the lines have no words and no text.
  About three times faster than `Recognize` on a full page.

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
