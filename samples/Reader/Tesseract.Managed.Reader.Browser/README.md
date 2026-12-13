# Tesseract.Managed Reader in the browser

The Reader compiled to WebAssembly: the same views as the desktop app (`../Tesseract.Managed.Reader.App`), in a browser tab.
Live at [freeocr.app](https://freeocr.app). This head only does what a browser needs:

- the settings in the local storage of the page;
- the fast models of English, Russian and Spanish fetched from `models/fast/` of the site at start: they tell which languages
  there are;
- a picked file has no path in a browser, so it is copied into the memory file system of the page; an export is written there
  and then handed to the browser's save dialog (`../Tesseract.Managed.Reader.App/Import/LocalFiles.cs`);
- the pages are recognized by the server of the site (`../Tesseract.Managed.Reader.Server`, behind `/api/`), with the fast
  models. A book of one file goes there whole, once (in 4 MB parts, with progress), under the SHA-256 of the file: the
  server recognizes it to the end even when the page is closed, and opening the same file again brings its pages back. Of
  a folder or several images only the page images go (one bit pages as PNG, the rest as greyscale JPEG).

- a phone may take the graphics (WebGL) away from a page in the background; the page then starts again by itself and opens
  the book it had from the server (`wwwroot/main.js`, `Program.cs`).

Things learned on the way (Avalonia 12.1, .NET 10):

- .NET in the page runs on one thread. With .NET threads (web workers) the pages were recognized in the browser too, but in
  a long book the stop-the-world garbage collection of the browser runtime could wait forever for one thread, and the whole
  page froze. So the views, the thumbnails and the page images take turns on the one thread, and nothing waits blocking.
- The page images are still decoded here (PDF, DjVu, JPEG 2000): the published app is AOT compiled (10 to 25 minutes).
- The browser build of .NET has no Brotli, in which the language identification (Lingua) keeps its statistics, and no
  culture data (InvariantGlobalization): the language is told by the dictionaries of the models there, and the language names
  come from a table (`Views/LanguageNames.cs`).

Build and publish (needs the wasm-tools workload: `dotnet workload install wasm-tools`):

```
tools/publish-web.sh                                   # artifacts/web: the app, the models and two sample pages
DEPLOY=user@host:/var/www/site/dir tools/publish-web.sh   # and copy it to a web server
```

Any static file server works, with the recognition server behind `/api/`; `?open=samples/phototest.tif` opens a file of the
site at start.
