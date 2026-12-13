# Tesseract.Managed Reader server

The recognition server of the Reader in the browser ([freeocr.app](https://freeocr.app)): an ASP.NET Core minimal API.
The page in the browser stays the user interface; only the page images come here, and the recognized pages (`OcrPage` as
JSON) go back, made by the same engine with the same options as the desktop Reader.

```
GET  /api/health
POST /api/ocr?lang=rus+eng&best=1&pdf=0          body: the page image (JPEG, PNG, ...)
POST /api/detect?candidates=eng+rus+spa&best=1   form: a few page images as "pages"
```

Books: a page that opened one file (PDF, DjVu, an image) sends the whole file once, and the server reads and recognizes
its pages to the end, also when the page is closed. The id of a book is the SHA-256 of the file, so opening the same file
again finds the book with its recognized pages; there are no links or accounts.

```
GET  /api/books/ID                   the book (ServerBook), or 404
PUT  /api/books/ID?name=book.pdf     body: the file, 100 MB at most; the server checks it against ID
POST /api/books/ID/recognize         body: ServerRecognition (languages, kind of models, pages to do again)
POST /api/books/ID/stop
GET  /api/books/ID/pages?list=0,1,2  the recognized pages among them, 50 at most
```

- The books are kept in `--Books DIR` (default `books` next to the program), outside of what the web server serves; a book
  that nobody opened for 30 days is deleted. The running books go on after a restart.
- The pages of the running books take turns; one address may have two running books.
- Models: a tessdata folder with `fast/` and `best/` in it (`--Models DIR`, default `tessdata` next to the program).
- One page per processor at a time (`--Workers N`); a short queue behind (`--MaxWaiting N`, default 12); when it is full the
  answer is 503, so a crowd cannot take the machine down. The page images of /api/ocr are kept in memory only for their request.
- Listens on 127.0.0.1:5080 (`--Port`): put a web server in front of it for the site, at `/api/` of the same origin as the
  page.

On freeocr.app it runs on two ARM cores (Oracle Cloud, Neoverse-N1): a scanned book of 196 pages took 290 s.

```
dotnet publish samples/Reader/Tesseract.Managed.Reader.Server -c Release -r linux-arm64 --self-contained -o out
```
