# Tesseract.Managed

A fully managed C# port of the [Tesseract](https://github.com/tesseract-ocr/tesseract) OCR engine 5.5.5 (LSTM engine) for
.NET 8 and .NET 10. No P/Invoke and no native binaries: the same package runs on Windows, Linux, macOS, ARM64, with NativeAOT
and trimming, and in the browser (WebAssembly).

- Exact mode gives the same text, boxes and confidences as native Tesseract 5.5.5 (checked against the native engine).
- `OcrOptions.Enhanced` adds preprocessing and layout steps for scanned books (working resolution, background cleaning,
  dropping of unreliable lines, column reading order).
- Thread-safe model sharing: one loaded model, many engines (`OcrEnginePool`).
- Outputs: text, hOCR, TSV, ALTO, PAGE XML, searchable PDF.

```csharp
using Tesseract;

var store = new OcrModelStore(OcrModelStore.DefaultCacheDirectory);
OcrModel model = await store.LoadAsync("eng", ModelVariant.Fast);   // downloads the model once, checks its hash

using var engine = new OcrEngine(model, OcrOptions.Enhanced);
OcrPage page = engine.Recognize("scan.png");
Console.WriteLine(page.Text);
```

Models are the `.traineddata` files of tessdata_fast and tessdata_best (Apache-2.0). Documentation, samples and the
changelog: https://github.com/sensboston/Tesseract.Managed
