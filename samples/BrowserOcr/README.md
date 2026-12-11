# BrowserOcr

Tesseract.Managed in the browser (browser-wasm, SIMD on). A Blazor WebAssembly page fetches `data/eng.traineddata` and
`data/page.png` from its own wwwroot, recognizes the image and shows the text in `#out`.

The data files are not in git. Copy a model and a page image into `wwwroot/data` (the model is in the cache after any
other sample has run, or in any `tessdata_fast` folder):

```
mkdir -p samples/BrowserOcr/wwwroot/data
cp /path/to/tessdata_fast/eng.traineddata samples/BrowserOcr/wwwroot/data/
cp samples/images/p01_onecol_justified.png samples/BrowserOcr/wwwroot/data/page.png
dotnet publish samples/BrowserOcr -c Release                 # interpreter
dotnet publish samples/BrowserOcr -c Release -p:WasmAot=true # AOT, needs: dotnet workload install wasm-tools
```

`ci/check.mjs` serves the published `wwwroot`, opens it in headless Chrome and prints the recognized text and timing.
