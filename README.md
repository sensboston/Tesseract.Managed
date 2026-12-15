# Tesseract.Managed

A fully managed C# port of the [Tesseract](https://github.com/tesseract-ocr/tesseract) OCR engine (5.5.5, LSTM engine only)
for .NET 8 and .NET 10. No P/Invoke and no native binaries. Licensed under Apache-2.0 like Tesseract; see `LICENSE`
and `UPSTREAM.md`.

## Install

```
dotnet add package Tesseract.Managed
```

English (tessdata_fast) comes with the package. Other languages: see [Getting models](#getting-models).

```csharp
using Tesseract;

OcrModel model = await new OcrModelStore(OcrModelStore.DefaultCacheDirectory).LoadAsync("eng", ModelVariant.Fast);
using var engine = new OcrEngine(model);
Console.WriteLine(engine.Recognize("scan.png").Text);
```

Runnable samples are in [samples](samples) (`dotnet run --project samples/HelloOcr`).

## Reader: a sample application

[Tesseract.Managed Reader](samples/Reader/Tesseract.Managed.Reader) turns scanned books (PDF, DjVu, image files) into FB2,
EPUB, DOCX, searchable PDF or text, with the language detected automatically. It is built on Avalonia and runs the same
code on Windows, Linux and macOS. Download it from [Releases](https://github.com/sensboston/Tesseract.Managed/releases/tag/reader-v1.0.0):
one file per platform, nothing to install.

**Try it in the browser: [freeocr.app](https://freeocr.app).** The same app, compiled to WebAssembly. The pages are recognized
by a small server of the site (two ARM cores, so a whole book may wait its turn; the page images are not kept), or, if you
turn that off in Settings, right in your browser on all cores, which is several times slower. Sample books:
[DjVu](https://freeocr.app/?open=samples/francisofassisi.djvu), [PDF](https://freeocr.app/?open=samples/francisofassisi.pdf).
The browser head and the server are samples too: [Reader.Browser](samples/Reader/Tesseract.Managed.Reader.Browser),
[Reader.Server](samples/Reader/Tesseract.Managed.Reader.Server).

| Windows | Linux (Ubuntu, ARM64) | macOS |
|:---:|:---:|:---:|
| [<img src="samples/Reader/screenshots/windows.png" width="280" alt="Reader on Windows">](samples/Reader/screenshots/windows.png) | [<img src="samples/Reader/screenshots/linux.png" width="280" alt="Reader on Linux">](samples/Reader/screenshots/linux.png) | [<img src="samples/Reader/screenshots/macos.png" width="280" alt="Reader on macOS">](samples/Reader/screenshots/macos.png) |

## Facade: the .NET API

On top of the `TessBaseApi` mirror there is a small facade in the same namespace (`Tesseract`): load a model once, make engines
or a pool, get an immutable result tree. It is built on the public `TessBaseApi` and has no OCR logic of its own.

```csharp
OcrModel model = OcrModel.Load("/path/to/tessdata", "eng");            // once; thread safe
var options = new OcrOptions { Outputs = OcrOutputs.Text | OcrOutputs.Hocr };

using var engine = new OcrEngine(model, options);                     // one engine = one thread at a time
OcrPage page = engine.Recognize("scan.png");
Console.WriteLine(page.Text);
foreach (OcrBlock block in page.Blocks)
foreach (OcrParagraph paragraph in block.Paragraphs)
foreach (OcrLine line in paragraph.Lines)
foreach (OcrWord word in line.Words)
    Console.WriteLine($"{word.Confidence,5:F1} {word.Bounds} {word.Text}");
string? hocr = page.Hocr;                                             // made at recognition time, because it was asked for

// Many pages on many cores: N engines over the one model.
using var pool = new OcrEnginePool(model, options, maxDegreeOfParallelism: 4);
await foreach (OcrPage p in pool.RecognizeManyAsync(files))           // in the order of the files
    Console.WriteLine(p.MeanConfidence);

// Async with progress and cancellation (the work runs on the thread pool).
OcrPage async = await engine.RecognizeAsync("scan.png", new Progress<int>(Console.WriteLine), cancellationToken);

// The pages of a multi-page TIFF, one by one.
await foreach (OcrPage tiffPage in engine.RecognizePagesAsync("book.tif")) { ... }

// The layout alone, without recognition: blocks, paragraphs and lines with their boxes and baselines, no words.
OcrPage layout = engine.Analyze("scan.png");
```

- Outputs (hOCR, TSV, ALTO, PAGE XML, PDF) are produced at recognition time for the formats in `OcrOptions.Outputs`, with the same
  renderers as layer 1; the result records do not keep the engine alive. `OcrOptions.SymbolChoices` adds the alternative
  choices of every symbol.
- `Analyze` runs only the layout analysis (`TessBaseAPI::AnalyseLayout`), several times faster than `Recognize`. Its blocks and
  lines are those that `Recognize` finds with the same options, in the same coordinates; the lines have no words, no text and
  confidence 0. The recognition can still change a few things: the justification of paragraphs (found again from the text),
  the boxes of lines to which it attaches stray marks, and the lines that `DropUnreliableLines` drops.
- One `OcrEngine` must not be used by two threads at once (`InvalidOperationException`); use `OcrEnginePool` or one engine per thread.
- A cancelled call throws `OperationCanceledException`; errors of the engine (bad model, unreadable image) are `OcrException`.
- For throughput in a server or a batch job turn on Server GC and turn off concurrent GC (`<ServerGarbageCollector>true</ServerGarbageCollector>`,
  `<ConcurrentGarbageCollection>false</ConcurrentGarbageCollection>`).
- Samples: `samples/Tesseract.Managed.Facade.Console` (recognize a file, print the text and the words) and
  `samples/Tesseract.Managed.WebApi` (ASP.NET Core minimal API: POST an image, get the `OcrPage` as JSON).

## Exact and enhanced modes

By default the engine is exact: the same text, boxes and confidences as native Tesseract 5.5.5, checked against the native
engine page by page. `OcrOptions.Enhanced` turns on steps of our own for scanned books and papers; they are off by default and each
one is also a separate option:

| Option | What it does |
|---|---|
| `WorkingResolution = 300` | Recognizes high-resolution scans (500-600 ppi) at 300 ppi: faster and with fewer errors; boxes stay in the coordinates of the image. |
| `CleanBackground` | Recognizes a grey copy of the page with a plain white background, without the dust and specks of the paper. |
| `DropUnreliableLines` | Drops lines that the recognizer itself is unsure of when they are outside a large text block (specks, stains, ornaments). |
| `ColumnReadingOrder` | Reads a two-column page column by column instead of across. |

```csharp
using var engine = new OcrEngine(model, OcrOptions.Enhanced);
```

Character error rate on hand-checked pages of four scanned books of 1922-1929 (Russian and English, 300-600 ppi, rus+eng):
exact 1.88 / 5.62 / 5.27 / 3.72 %, enhanced 1.65 / 3.73 / 0.63 / 1.54 %. The enhanced mode is judged by such numbers, not
by equality with native Tesseract, and it may change between minor versions.

## Getting models

English of tessdata_fast comes with the package: it is copied to `tessdata/fast` next to the application. Other languages
and the more exact (and slower) tessdata_best models come in model packages, by download, or from your own folder:

- Model packages: `Tesseract.Managed.Models.<code>` for one language (`.rus`, `.chi_sim`, ...; 123 languages, each with its
  fast and best model; `.eng` adds English best), `Tesseract.Managed.Models.Set.<name>` for a set (`US.Short`, `US.Large`,
  `WesternEurope`, `EasternEurope`, `EastAsia`, `SouthAsia`, `SoutheastAsia`, `MiddleEast`, `Africa`, `Historic`) and
  `Tesseract.Managed.Models.All`. The files are copied to `tessdata/fast` and `tessdata/best` next to the application, also
  on `dotnet publish`. The property `TesseractModels` chooses what is copied: `fast` (default), `best` or `both`;
  `TesseractEnglishModel=false` leaves out the English of the main package. In a single-file publish the models stay next
  to the exe (they are content, not part of the bundle); with `IncludeAllContentForSelfExtract` they are extracted with the
  bundle and `AppContext.BaseDirectory` points to the extraction folder, which is where the store looks. In the browser
  (WebAssembly) there is no folder next to the application: load the model from bytes (`OcrModel.Load(byte[], "eng")`).
- Copy the `.traineddata` files yourself and point `OcrModel.Load` at the folder.
- Ask `OcrModelStore`, which finds a model or downloads it on request, only through its API:

```csharp
var store = new OcrModelStore(OcrModelStore.DefaultCacheDirectory);
OcrModel model = await store.LoadAsync("rus+eng", ModelVariant.Fast, new Progress<ModelDownloadProgress>(p => ...), ct);
// or: string tessdata = await store.EnsureAsync("eng", ModelVariant.Best); ResolvedModel? r = store.Resolve("eng", ModelVariant.Fast);
```

Lookup order: the folders in `OcrModelStoreOptions.ExplicitDirectories`, then `tessdata/<variant>` next to the application (the
packages), then the folder in `TESSDATA_PREFIX`, then the per-user cache (`%LOCALAPPDATA%\Tesseract.Managed\tessdata`,
`$XDG_DATA_HOME/tesseract-managed/tessdata`, `~/Library/Application Support/Tesseract.Managed/tessdata`), which is the only
folder that is written. A file that matches the built-in manifest (size and SHA-256 of the pinned tessdata_fast/tessdata_best
commits) wins over an external file; an external file is accepted only if its LSTM data can be read (`ResolvedModel.Verified`
is false). Only when nothing is found, the file is downloaded from raw.githubusercontent.com (size and hash are checked, the
file appears by atomic rename, three attempts with pauses, cancellable). Limits: the system folders of an installed Tesseract are
not searched yet, and two processes that download the same file at the same time do not coordinate (both results are verified).
`tools/models/pack-models.sh` makes the model packages (the languages and sets are listed in
`tools/models/languages.tsv` and `sets.tsv`). The model files are Apache-2.0 (tessdata_fast, tessdata_best).

## AOT, trimming and WebAssembly

The library has no trim, AOT or single-file warnings (`IsTrimmable`, `IsAotCompatible`). `samples/HelloOcr` publishes with
NativeAOT (linux-x64, win-x64) and trimmed, and `samples/BrowserOcr` runs the engine in the browser (Blazor WebAssembly,
SIMD, AOT compiled): the text is the same as with the JIT in every case. NativeAOT: 12 MB executable, 0.3 s for a small page;
a full page is slower than in a JIT process (no dynamic PGO), and the package therefore ships a static profile that a
`PublishAot` project uses by default (`-p:TesseractAotProfile=none` turns it off). Browser: 10 MB download (brotli) with the model,
0.4 s for a line, about a minute for a full page.

### Removing the GPU path

The library is trim and AOT compatible. The only part that is not is the optional GPU path of Leptonica.Managed
(ILGPU), which the library brings in. An application that does not need it can remove it: add this to the project of
the application (not to a library that it references)

```xml
<PropertyGroup>
  <LeptonicaGpuSupport>false</LeptonicaGpuSupport>
</PropertyGroup>
```

ILGPU is then trimmed away, its trim and AOT warnings disappear, and all image operations run on the CPU with the same
results. The command line sample (`samples/Tesseract.Managed.Cli`) sets it for `PublishAot`; its NativeAOT exe
shrinks from 12.3 MB to 8.0 MB. (When the Reader sample is trimmed, it is in partial mode, which keeps whole libraries, so the switch
does not change its size and it is not set there.) At run time `LeptGpu.IsSupported`
tells whether the GPU path is present, and `LeptGpu.CpuOnlyScope()` keeps one part of a program on the CPU.

## Thread safety

A `TessBaseApi` is an engine and, like `TessBaseAPI` in Tesseract, belongs to one thread at a time. A loaded model is
different: `TessModel` holds everything that is read from the `.traineddata` files (networks, character sets, dictionaries,
the kernels chosen for the weights) and is immutable, so one model can be used by any number of engines on any number of
threads. Load it once, make one engine per thread:

```csharp
// Once: read the traineddata (one or more languages, from a directory, a stream or bytes).
TessModel model = TessModel.Load("/path/to/tessdata", "eng+deu");

// One engine per thread, all on the same model.
Parallel.ForEach(files, () => { var api = new TessBaseApi(); api.Init(model); return api; },
    (file, state, api) =>
    {
        api.SetImage(Pix.Read(file));
        api.Recognize();
        Console.WriteLine(api.GetUTF8Text());
        return api;
    },
    api => api.Dispose());
```

- The results are the same as when every engine loads its own copy; the memory for the networks and dictionaries is used once.
- `SetVariable` and the variables of `Init(model, ...)` belong to the engine; they never reach another engine or the model.
- `dotproduct` (the choice of the SIMD kernels) is fixed when the model is loaded: `TessModel.Load(path, lang, dotproduct: "generic")`.
- Do not share a `TessBaseApi`, an iterator or a `Pix` that is being modified between threads.

## Support

Tesseract.Managed and the Reader are free and will stay free and open to everyone.

If you find them useful, you can donate any amount you don't mind:
[Buy Me a Coffee](https://buymeacoffee.com/sensboston),
[PayPal](https://www.paypal.com/donate/?business=WUS8SDY6CL2XC&no_recurring=0&currency_code=USD) or
[GitHub Sponsors](https://github.com/sponsors/sensboston) (also in the "Sponsor this project" box on the
right of this page). If enough comes in, it will pay for code signing of the Reader builds (a Windows certificate and an
Apple developer account), so that Windows and macOS stop warning about the download.
