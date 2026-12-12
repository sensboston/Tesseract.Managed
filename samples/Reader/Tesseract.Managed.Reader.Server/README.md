# Tesseract.Managed Reader server

The recognition server of the Reader in the browser ([freeocr.app](https://freeocr.app)): an ASP.NET Core minimal API.
The page in the browser stays the user interface; only the page images come here, and the recognized pages (`OcrPage` as
JSON) go back, made by the same engine with the same options as the desktop Reader.

```
GET  /api/health
POST /api/ocr?lang=rus+eng&best=1&pdf=0          body: the page image (JPEG, PNG, ...)
POST /api/detect?candidates=eng+rus+spa&best=1   form: a few page images as "pages"
```

- Models: a tessdata folder with `fast/` and `best/` in it (`--Models DIR`, default `tessdata` next to the program).
- One page per processor at a time (`--Workers N`); a short queue behind (`--MaxWaiting N`, default 12); when it is full the
  answer is 503, so a crowd cannot take the machine down. The page images are kept in memory only for their request.
- Listens on 127.0.0.1:5080 (`--Port`): put a web server in front of it for the site, at `/api/` of the same origin as the
  page.

On freeocr.app it runs on two ARM cores (Oracle Cloud, Neoverse-N1): a scanned book of 196 pages took 290 s.

```
dotnet publish samples/Reader/Tesseract.Managed.Reader.Server -c Release -r linux-arm64 --self-contained -o out
```
