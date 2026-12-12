# Samples

Small console programs (net10.0, one `Program.cs` each) that use only the public facade:
`OcrModel`, `OcrEngine`, `OcrEnginePool` and the `OcrPage` tree. They share one helper file,
`common/SampleSupport.cs` (argument parsing, default paths).

| Sample | What it shows |
|---|---|
| [HelloOcr](HelloOcr/Program.cs) | Recognize one image, print the text. |
| [WordsAndBoxes](WordsAndBoxes/Program.cs) | Every word (or line, or symbol) with confidence and bounding box. |
| [ToSearchablePdf](ToSearchablePdf/Program.cs) | Image(s) to one multi-page searchable PDF (layer 1 `TessPDFRenderer`). |
| [ToHocrTsvAlto](ToHocrTsvAlto/Program.cs) | One image to `.hocr`, `.tsv`, `.alto.xml` and `.page.xml`. |
| [BatchFolder](BatchFolder/Program.cs) | A folder of images in parallel with `OcrEnginePool`; Server GC. |
| [MultiPageTiff](MultiPageTiff/Program.cs) | A multi-page TIFF to text per page (`RecognizePagesAsync`). |
| [Region](Region/Program.cs) | Only a rectangle (`OcrOptions.Region`), and a single line (`PSM_SINGLE_LINE`). |
| [Cancel](Cancel/Program.cs) | Async recognition with a progress bar and a timeout. |
| [BrowserOcr](BrowserOcr/README.md) | The engine in the browser (Blazor WebAssembly, SIMD, AOT); a page fetches a model and an image and shows the text. |
| [Tesseract.Managed.Cli](Tesseract.Managed.Cli) | Mirrors the native `tesseract` command line. |
| [Reader](Reader/Tesseract.Managed.Reader/README.md) | A desktop app (Avalonia): scanned books (PDF, DjVu, images) to FB2, EPUB, DOCX, searchable PDF. |
| [Reader.Browser](Reader/Tesseract.Managed.Reader.Browser/README.md) | The same app in the browser (WebAssembly, threads); live at [freeocr.app](https://freeocr.app). |
| [Reader.Server](Reader/Tesseract.Managed.Reader.Server/README.md) | The recognition server of the browser app (ASP.NET Core). |

## Run without arguments

Every sample runs with no arguments: the images come from [images](images) (found by walking up from the executable
to `Tesseract.Managed.slnx`), and the best model of `--lang` is downloaded once into the model cache of `OcrModelStore`
and checked against the manifest (size and SHA-256). `--models fast` takes the fast model instead.

Common options (all optional): `--tessdata DIR` (a folder with `.traineddata` files instead of the cache), `--lang eng`,
`--models best|fast`.
Samples that write files take `--out DIR` (default `artifacts/samples-out`).

## HelloOcr

```
dotnet run --project samples/HelloOcr -- [image] [--tessdata DIR] [--lang eng]
```

## WordsAndBoxes

```
dotnet run --project samples/WordsAndBoxes -- [image] [--level word|line|symbol] [--tessdata DIR] [--lang eng]
```

Prints `confidence  [left,top,right,bottom]  text`, one item per line.

## ToSearchablePdf

```
dotnet run --project samples/ToSearchablePdf -- [image ...] [--out FILE.pdf] [--tessdata DIR] [--lang eng]
```

One PDF with a page per image (default `artifacts/samples-out/document.pdf`). The facade only gives a PDF per page, so the
sample drives the layer 1 renderer: `BeginDocument`, then `SetImage` + `Recognize` + `AddImage` per image, `EndDocument`.

## ToHocrTsvAlto

```
dotnet run --project samples/ToHocrTsvAlto -- [image] [--out DIR] [--tessdata DIR] [--lang eng]
```

## BatchFolder

```
dotnet run --project samples/BatchFolder -- [folder] [--max 8] [--threads N] [--out DIR] [--tessdata DIR] [--lang eng]
```

Default folder: `samples/images`. The project file sets Server GC and turns off concurrent
GC (`BatchFolder.csproj`, written to `BatchFolder.runtimeconfig.json`), which is the setting the pool recommends for batch
jobs and servers; the first output line prints whether it is on.

## MultiPageTiff

```
dotnet run --project samples/MultiPageTiff -- [file.tif] [--out DIR] [--tessdata DIR] [--lang eng]
```

Without a file the sample builds a 3-page TIFF from the sample images first.

## Region

```
dotnet run --project samples/Region -- [image] [--region left,top,width,height] [--line-image image] [--tessdata DIR] [--lang eng]
```

Part 1 recognizes a rectangle of the page (default `30,85,600,100` of `phototest.tif`); part 2 recognizes a one-line image
(default `blocks/HelloGoogle.tif`) with `PSM_SINGLE_LINE`.

## Cancel

```
dotnet run --project samples/Cancel -- [image] [--timeout 8] [--tessdata DIR] [--lang eng]
```

Draws a progress bar; when the timeout (seconds) passes, the recognition is cancelled. Use a larger `--timeout` to let it
finish.
