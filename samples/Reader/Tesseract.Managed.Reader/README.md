# Tesseract.Managed Reader (the application)

A desktop sample (Avalonia 12, net10.0; Windows, Linux, macOS) that turns a scanned book into an FB2, EPUB, DOCX, searchable PDF or plain text file.
It uses the public API of the library only (`OcrModel`, `OcrEnginePool`, the `OcrPage` tree), Leptonica.Managed for images
and the Document library of the sample (`../Tesseract.Managed.Reader.Document`) for the language detection, the builder and
the exporters.

The views, the dialogs (panels over the main view), the page sources and the settings are in
[Tesseract.Managed.Reader.App](../Tesseract.Managed.Reader.App); this project is the desktop head around them: the window,
its size and place, the menu and the command line. The browser head is
[Tesseract.Managed.Reader.Browser](../Tesseract.Managed.Reader.Browser/README.md) ([freeocr.app](https://freeocr.app)).

```
dotnet run --project samples/Reader/Tesseract.Managed.Reader
dotnet run --project samples/Reader/Tesseract.Managed.Reader -- book.pdf
```

Ready builds, one file per platform: [Releases](https://github.com/sensboston/Tesseract.Managed/releases/tag/reader-v1.0.0)
(made with `tools/publish-reader.sh`).

![Reader on Windows](../screenshots/windows.png)

## What it does

- **Open**: a PDF (the page images are taken out with PdfPig: JPEG, Flate, CCITT, JBIG2), a DjVu file, a folder of images
  (png, jpg, tif, bmp ..., natural order: page2 before page10), or some image files. Drag and drop works too.
- **Pages**: thumbnails on the left, the page in the middle with the blocks that the layout analysis found (text blue, pictures
  green, tables orange; wheel zooms, drag moves, double click shows the whole page) and, on the right behind a splitter, the
  recognized page as the book will have it: headings, paragraphs, the pictures cut out of the scan with their captions, tables.
- **Recognize all**: pages are recognized in the background by the engines of an `OcrEnginePool`, with progress per page and a
  Cancel button. The window stays responsive. Results are kept per page. Page images are read from the source when they are
  needed, so a book of hundreds of pages does not sit in memory.
- **Language**: a drop-down on the tool bar. "Autoselect" detects the language of the book in the background as soon as it is
  open (the result is shown next to the box) among the languages listed in it (all installed ones when fewer than two are
  ticked); below are the recent choices and the installed
  languages, for example "Russian; English" (the first one is the main language). "More languages..." (Ctrl+L) lists all
  installed models with a filter: tick the ones Autoselect picks from, or the ones to use as they are.
- **Settings**: the tessdata folder (a folder with `.traineddata` files, or with `tessdata_fast` and `tessdata_best` inside:
  then fast or best can be chosen), and the number of pages recognized at the same time.
- **Export**: FB2, EPUB or DOCX. The title of the book is asked for first, filled in with the title found in the pages
  (`TitleFinder`: the running header, or the large lines of the title page), or with the file name. "Searchable PDF" writes the page images with the recognized text under them, all pages in one file. The PDF of a
  page is about a megabyte, so the engine makes it only for this export: pages that are not recognized yet, or were recognized
  without it, are recognized now (with Cancel as usual), and the PDF pages are dropped from memory after the file is written.

The app comes with English, Russian and Spanish, fast and best (from the NuGet model packages, in `tessdata/fast` and
`tessdata/best` next to the program) and downloads nothing by itself. Other languages: put their `.traineddata` files into a
folder and choose it in Settings ([tessdata_fast](https://github.com/tesseract-ocr/tessdata_fast),
[tessdata_best](https://github.com/tesseract-ocr/tessdata_best)).

## DjVu

A managed decoder was looked for first. Findings (2026-12-08):

| Library | License | Result |
|---|---|---|
| OfficeIMO.DjVu 3.6.2 (NuGet) | MIT | pure managed, net8 and net10, no native code. Used. Reads the DjVu3 specification (71 pages, shared JB2 dictionary) and the DjVu primers (IW44 photos, JB2 text) and renders them to RGBA at the page dpi. |
| DjvuNet | MIT | not on NuGet; the version built from source failed on a file with a shared JB2 dictionary. Not used. |
| DjvuSharp, DjvuNet.DjvuLibre | GPL (wrap DjVuLibre) | native code and GPL. Not usable. |

OfficeIMO.DjVu is a young library. When it cannot read a file or a page, the app uses the DjVuLibre tools `ddjvu` and `djvused`
if they are on the PATH, and otherwise shows a message that says where to get them. No native binary is bundled.

## Portable builds

`tools/publish-reader.sh` publishes one self-contained executable per platform (win-x64, linux-x64, linux-arm64, osx-arm64,
osx-x64) into `artifacts/reader/`, with `SHA256SUMS.txt`. The file holds the program, the .NET runtime, the native libraries of
Avalonia (Skia, HarfBuzz) and the models of the packages (English, Russian and Spanish, fast and best); on the first start the
models and the native libraries are unpacked to a folder of the user and later starts reuse them. The builds can be made from
any OS: a cross publish needs only the runtime packs from NuGet, not the target system. On Linux and macOS the downloaded file
needs `chmod +x`; on macOS also `xattr -d com.apple.quarantine`, because the files are not signed.

## Command line (batch runs and automatic checks)

```
tesseract-reader <folder | file.pdf | file.djvu | images...> --languages rus+eng --recognize     --export book.txt --export book.pdf --log run.log --exit
```

Options: `--tessdata DIR` (the models for this run), `--languages rus+eng`, `--auto eng+rus` (detect among these, or `all`),
`--recognize`, `--export FILE` (`.fb2`, `.epub`, `.docx`, `.pdf` or `.txt`; can be given several times, the book is recognized
once), `--log FILE`, `--page N`, `--screenshot FILE.png` (a picture of the window after the other steps),
`--dialog settings|languages` (the screenshot shows that window) and `--exit`. See `StartupOptions.cs`.

With `--exit` and `--recognize` or `--export` the run is a batch, so it can be timed from outside like a console converter:

- An export starts the recognition by itself. The pages are recognized by the normal worker pool, one engine per processor
  (the Threads setting, 0 = all cores). The searchable PDF is made during the recognition, not in a second pass.
- No dialogs: errors (no models, a language that is not installed, a page that cannot be read, a file that cannot be written)
  go to stderr. The exit code is 0 when everything was done and 1 when anything failed; nothing is exported when a page failed.
  A window still opens, because Avalonia needs one, and closes at the end.
- `.txt`: the text of the pages as the engine gives it (UTF-8, no BOM, one line feed after each page), the pages separated by a
  form feed character (U+000C). `.pdf` is the same file as "Save as searchable PDF" in the app.
- `--log FILE` writes the timings, one line each: `open`, `models`, `recognition` (total, pages, threads), `page N` (read and
  recognize, seconds), `export <format>`, `total` and `result: ok|failed`. For example (4 pages, rus+eng, 8 threads):

```
open: 0.062 s, 4 pages
models (rus+eng): 0.224 s
recognition: 8.154 s, 4 pages, 8 threads
page 1: 7.792 s
export txt: 0.017 s (out.txt)
export pdf: 0.890 s (out.pdf)
total: 9.375 s
result: ok
```

## Licenses of the packages

Avalonia (MIT), PdfPig (Apache-2.0), OfficeIMO.DjVu and OfficeIMO.Core (MIT), Leptonica.Managed (BSD-2). The Document library
adds DocumentFormat.OpenXml (MIT) and Lingua (Apache-2.0).

## Not done

Scanners, editing the text, rendering PDF pages that have no image (the app says so).
