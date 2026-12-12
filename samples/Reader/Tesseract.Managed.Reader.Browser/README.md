# Tesseract.Managed Reader in the browser

The Reader compiled to WebAssembly: the same views as the desktop app (`../Tesseract.Managed.Reader.App`), in a browser tab.
Live at [freeocr.app](https://freeocr.app). This head only does what a browser needs:

- the settings in the local storage of the page;
- the fast models of English, Russian and Spanish fetched from `models/fast/` of the site at start; the best ones (the
  default) from `models/best/` when the pages are recognized in the browser;
- a picked file has no path in a browser, so it is copied into the memory file system of the page; an export is written there
  and then handed to the browser's save dialog (`../Tesseract.Managed.Reader.App/Import/LocalFiles.cs`);
- the recognition server of the site (`../Tesseract.Managed.Reader.Server`, behind `/api/`) when there is one: then only the
  page images go there, as greyscale JPEG, and the recognized pages come back. Without it the pages are recognized in the
  browser on all cores (.NET threads on web workers), several times slower than on the desktop.

Things learned on the way (Avalonia 12.1, .NET 10):

- The threads of .NET need a cross-origin isolated page: the site must send `Cross-Origin-Opener-Policy: same-origin` and
  `Cross-Origin-Embedder-Policy: require-corp`. Without them the threaded runtime does not start at all.
- Only the AOT build works with threads; the interpreter with threads hangs. The AOT build takes 10 to 25 minutes.
- With threads the dispatcher of Avalonia runs on a web worker and, when idle, does not wake up for clicks; a timer on the UI
  thread keeps it awake (`Program.cs`).
- The browser build of .NET has no Brotli, in which the language identification (Lingua) keeps its statistics, and no
  culture data (InvariantGlobalization): the language is told by the dictionaries of the models there, and the language names
  come from a table (`Views/LanguageNames.cs`).

Build and publish (needs the wasm-tools workload: `dotnet workload install wasm-tools`):

```
tools/publish-web.sh                                   # artifacts/web: the app, the models and two sample pages
DEPLOY=user@host:/var/www/site/dir tools/publish-web.sh   # and copy it to a web server
```

Any static file server works if it sends the two headers above; `?open=samples/phototest.tif` opens a file of the site at
start.
