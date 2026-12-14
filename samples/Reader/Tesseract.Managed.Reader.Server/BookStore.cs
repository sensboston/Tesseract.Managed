// The books of the site: the file the page sent, under the SHA-256 of its bytes, and the recognized pages. The server reads the
// pages from the file itself and recognizes them to the end, also when the page in the browser is closed. Opening the same file
// again finds the book by its hash: no links or accounts. A book that nobody opened for 30 days is deleted.
//
//   books/<sha256>/book.pdf       the file (the extension says what it is: PDF, DjVu or an image)
//   books/<sha256>/meta.json      name, pages, languages, errors, running or not, last access
//   books/<sha256>/pages/<n>.json the recognized page n (from 0), as /api/ocr sends it
//   books/incoming-<sha256>/data  the file while it comes, in parts; checked against the hash when it is all there
//
// The pages of the running books take turns, so a long book does not keep a short one waiting for an hour. The engines are
// those of the RecognitionService, and the pages wait for its slots like the pages of /api/ocr.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Leptonica;
using Tesseract;
using Tesseract.Managed.Reader.Document;
using Tesseract.Managed.Reader.Import;

internal sealed class BookStore
{
    /// <summary>The largest file. It comes in parts (Cloudflare in front of the site takes no request over 100 MB).</summary>
    public const long MaxFileSize = 200L * 1024 * 1024;

    // The running books one address may have; more would let one visitor take the server for a day.
    private const int MaxRunningPerOwner = 2;

    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

    private readonly string root_;
    private readonly RecognitionService service_;
    private readonly JsonSerializerOptions json_;
    private readonly object lock_ = new();
    // The running books by id, and their order for the turns.
    private readonly Dictionary<string, Job> jobs_ = new();
    private readonly List<Job> turns_ = new();
    private int nextTurn_;
    // One count per queued page; a worker takes a count, then a page (it may find none if the book was stopped meanwhile).
    private readonly SemaphoreSlim queued_ = new(0);
    // One upload at a time per book.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> uploads_ = new();

    public BookStore(string root, RecognitionService service, JsonSerializerOptions json, int workers)
    {
        root_ = root;
        service_ = service;
        json_ = json;
        Directory.CreateDirectory(root_);
        for (int i = 0; i < workers; i++)
        {
            Task.Factory.StartNew(WorkAsync, TaskCreationOptions.LongRunning);
        }
        // The books that were running when the server stopped go on.
        foreach (string dir in Directory.EnumerateDirectories(root_))
        {
            string id = Path.GetFileName(dir);
            Meta? meta = IsId(id) ? LoadMeta(id) : null;
            if (meta is { Running: true })
            {
                try
                {
                    lock (lock_)
                    {
                        Start(id, meta, new ServerRecognition { Languages = meta.Languages, Best = meta.Best, Pdf = meta.Pdf }, meta.Owner);
                    }
                }
                catch (ArgumentException)
                {
                    // The file does not open any more; the book stays stopped.
                }
            }
        }
        _ = CleanUpAsync();
    }

    /// <summary>True for a SHA-256 written as 64 lowercase hex digits; nothing else is used as a folder name.</summary>
    public static bool IsId(string id)
    {
        return id.Length == 64 && id.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');
    }

    /// <summary>The book, or null when the server does not have it.</summary>
    public ServerBook? Get(string id)
    {
        lock (lock_)
        {
            Meta? meta = LoadMeta(id);
            if (meta == null)
            {
                return null;
            }
            meta.LastAccess = DateTime.UtcNow;
            SaveMeta(id, meta);
            return Status(id, meta);
        }
    }

    /// <summary>The bytes of the file of a book that have come so far (it comes in parts, so that a broken upload goes on).</summary>
    public long Uploaded(string id)
    {
        string path = IncomingPath(id);
        return File.Exists(path) ? new FileInfo(path).Length : 0;
    }

    /// <summary>
    /// Adds a part of the file of a book at the offset, which must be the length so far (or 0 to start again). Returns the
    /// length after the part.
    /// </summary>
    public async Task<long> AppendAsync(string id, long offset, Stream body, CancellationToken token)
    {
        SemaphoreSlim upload = uploads_.GetOrAdd(id, _ => new SemaphoreSlim(1));
        await upload.WaitAsync(token);
        try
        {
            string path = IncomingPath(id);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            long length = File.Exists(path) ? new FileInfo(path).Length : 0;
            if (offset != length && offset != 0)
            {
                throw new ArgumentException($"The upload is at {length}, not at {offset}.");
            }
            await using FileStream target = new(path, offset == 0 ? FileMode.Create : FileMode.Append);
            var buffer = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(buffer, token)) > 0)
            {
                if (target.Length + read > MaxFileSize)
                {
                    throw new ArgumentException($"The file is larger than {MaxFileSize / 1024 / 1024} MB.");
                }
                await target.WriteAsync(buffer.AsMemory(0, read), token);
            }
            return target.Length;
        }
        finally
        {
            upload.Release();
        }
    }

    /// <summary>
    /// Takes the uploaded file as the book: checks that its SHA-256 is the id and that it opens, and keeps it. A book the
    /// server has already is kept as it is (with its pages).
    /// </summary>
    public ServerBook Finish(string id, string name)
    {
        string extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension is not (".pdf" or ".djvu" or ".djv") && !PageSources.ImageExtensions.Contains(extension))
        {
            throw new ArgumentException("Only PDF, DjVu and image files can be recognized on the server.");
        }
        if (Get(id) is { } known)
        {
            return known;
        }
        string incoming = Path.GetDirectoryName(IncomingPath(id))!;
        try
        {
            string data = IncomingPath(id);
            if (!File.Exists(data))
            {
                throw new ArgumentException("Nothing was uploaded.");
            }
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            using (FileStream file = File.OpenRead(data))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = file.Read(buffer)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                }
                if (Convert.ToHexStringLower(hash.GetHashAndReset()) != id)
                {
                    throw new ArgumentException("The file does not match its hash.");
                }
            }
            string book = Path.Combine(incoming, "book" + extension);
            File.Move(data, book);
            int pages;
            try
            {
                using IPageSource source = PageSources.Open(new[] { book });
                pages = source.PageCount;
            }
            catch (ImportException e)
            {
                throw new ArgumentException(e.Message);
            }
            var meta = new Meta { Name = Path.GetFileName(name), Extension = extension, Pages = pages, LastAccess = DateTime.UtcNow };
            File.WriteAllText(Path.Combine(incoming, "meta.json"), JsonSerializer.Serialize(meta, json_));
            Directory.CreateDirectory(Path.Combine(incoming, "pages"));
            lock (lock_)
            {
                if (!Directory.Exists(Folder(id)))
                {
                    Directory.Move(incoming, Folder(id));
                }
            }
            return Get(id) ?? throw new IOException("The book was not kept.");
        }
        finally
        {
            // A file that does not match or does not open is not kept: the next upload starts from the beginning.
            if (Directory.Exists(incoming))
            {
                Directory.Delete(incoming, true);
            }
        }
    }

    /// <summary>
    /// Starts or extends the recognition of a book. Returns null when the server does not have the book; throws
    /// <see cref="InvalidOperationException"/> when the owner has too many running books.
    /// </summary>
    public async Task<ServerBook?> RecognizeAsync(string id, ServerRecognition request, string owner)
    {
        // The languages to detect: from the file itself, once per set of candidates.
        string detectFrom = "";
        if (request.Languages.Length == 0)
        {
            detectFrom = string.Join("+", request.Candidates ?? new List<string>());
            service_.CheckLanguages(detectFrom, max: 20);
            Meta? known = LoadMeta(id);
            if (known == null)
            {
                return null;
            }
            if (known.DetectedFrom == detectFrom && known.Languages.Length > 0)
            {
                request.Languages = known.Languages;
            }
            else
            {
                string file = BookPath(id, known);
                LanguageDetectionResult detected = await service_.InSlotAsync(() =>
                {
                    using IPageSource source = PageSources.Open(new[] { file });
                    return service_.Detect(new SamplePages(source), request.Candidates!, request.Best);
                });
                request.Languages = string.Join("+", detected.Languages);
            }
        }
        service_.CheckLanguages(request.Languages);
        lock (lock_)
        {
            Meta? meta = LoadMeta(id);
            if (meta == null)
            {
                return null;
            }
            if (detectFrom.Length > 0)
            {
                meta.DetectedFrom = detectFrom;
            }
            if (!jobs_.ContainsKey(id) && jobs_.Values.Count(j => j.Owner == owner) >= MaxRunningPerOwner)
            {
                throw new InvalidOperationException(
                    $"The server recognizes {MaxRunningPerOwner} books for you already; stop one or wait until it is done.");
            }
            // Pages of other languages or models are not valid: the book starts anew.
            if (meta.Languages != request.Languages || meta.Best != request.Best)
            {
                Stop(id, meta, discard: true);
                foreach (string page in Directory.EnumerateFiles(PagesFolder(id)))
                {
                    File.Delete(page);
                }
                Invalidate(id);
                meta.Errors.Clear();
                meta.Languages = request.Languages;
                meta.Best = request.Best;
            }
            if (request.Pages is { Count: > 0 })
            {
                Invalidate(id);
            }
            foreach (int page in request.Pages ?? Enumerable.Empty<int>())
            {
                File.Delete(PagePath(id, page));
                meta.Errors.Remove(page);
            }
            if (request.Pages == null)
            {
                // The failed pages get another chance.
                meta.Errors.Clear();
            }
            meta.Pdf = request.Pdf;
            meta.LastAccess = DateTime.UtcNow;
            Start(id, meta, request, owner);
            return Status(id, meta);
        }
    }

    /// <summary>Stops the recognition; the recognized pages stay. Returns null when the server does not have the book.</summary>
    public ServerBook? Stop(string id)
    {
        lock (lock_)
        {
            Meta? meta = LoadMeta(id);
            if (meta == null)
            {
                return null;
            }
            Stop(id, meta, discard: false);
            return Status(id, meta);
        }
    }

    /// <summary>
    /// The recognized pages among the asked ones, as a JSON object from the page number to the page, the way /api/ocr sends a
    /// page. The files are put together as they are.
    /// </summary>
    public string Pages(string id, IEnumerable<int> pages)
    {
        var parts = new List<string>();
        foreach (int page in pages.Distinct().Take(50))
        {
            string path = PagePath(id, page);
            if (File.Exists(path))
            {
                parts.Add($"\"{page}\":{File.ReadAllText(path)}");
            }
        }
        return "{" + string.Join(",", parts) + "}";
    }

    // ---------------------------------------------------------------- export

    // The exports in work or done, by book: one at a time per book.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ServerExportState> exports_ = new();

    /// <summary>
    /// Starts the export of a book whose pages are all recognized: the book is built here, with the pictures cut from the
    /// file, into books/ID/export. Returns null when the server does not have the book.
    /// </summary>
    public ServerExportState? StartExport(string id, ServerExport request)
    {
        Meta? meta;
        ServerBook? book;
        lock (lock_)
        {
            meta = LoadMeta(id);
            book = meta == null ? null : Status(id, meta);
        }
        if (meta == null || book == null)
        {
            return null;
        }
        if (book.Running || book.Done.Count < meta.Pages)
        {
            throw new ArgumentException($"{meta.Pages - book.Done.Count} pages are not recognized yet.");
        }
        if (exports_.TryGetValue(id, out ServerExportState? current) && !current.Ready && current.Error == null)
        {
            return current;
        }
        // With the title found in the pages, the files made when the recognition ended are taken (or the ones being made).
        if (request.PreferFoundTitle)
        {
            string ready = AutoPath(id, request.Format);
            string titleFile = Path.Combine(AutoFolder(id), "title.txt");
            if (File.Exists(ready) && File.Exists(titleFile))
            {
                var done = new ServerExportState { Total = meta.Pages, Done = meta.Pages, Ready = true, Title = File.ReadAllText(titleFile) };
                exportFiles_[id] = ready;
                exports_[id] = done;
                return done;
            }
            // Not made yet (a book recognized before this server version): made now, all three at once.
            if (!prebuilding_.ContainsKey(id))
            {
                Prebuild(id, meta);
            }
            if (prebuilding_.TryGetValue(id, out ServerExportState? building))
            {
                exportFiles_[id] = ready;
                exports_[id] = building;
                return building;
            }
        }
        var state = new ServerExportState { Total = meta.Pages };
        exports_[id] = state;
        exportFiles_[id] = ExportPath(id);
        _ = service_.InSlotAsync(() =>
        {
            try
            {
                Book built = BuildBook(id, meta, request.Title, (done, _) => state.Done = done);
                built = built with { Title = request.PreferFoundTitle ? built.Title : request.Title };
                Directory.CreateDirectory(Path.Combine(Folder(id), "export"));
                BookExporter.Save(built, request.Format, ExportPath(id));
                state.Title = built.Title;
                state.Ready = true;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                state.Error = e.Message;
            }
            return true;
        });
        return state;
    }

    /// <summary>The file of a book (to open it again in a page that had to start again), or null.</summary>
    public string? BookFile(string id)
    {
        lock (lock_)
        {
            Meta? meta = LoadMeta(id);
            return meta == null ? null : BookPath(id, meta);
        }
    }

    /// <summary>The state of the export of a book, or null when there is none.</summary>
    public ServerExportState? ExportState(string id) => exports_.TryGetValue(id, out ServerExportState? state) ? state : null;

    /// <summary>The file of the last export of a book, or null.</summary>
    public string? ExportFile(string id) =>
        exports_.TryGetValue(id, out ServerExportState? state) && state.Ready && exportFiles_.TryGetValue(id, out string? file) &&
        File.Exists(file) ? file : null;

    // The files of the exports, by book: the one made for the request, or one of the files made in advance.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> exportFiles_ = new();

    // The books whose files are being made in advance, and a count of the changes of each book's pages: files made from
    // pages that changed meanwhile are not kept.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ServerExportState> prebuilding_ = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> versions_ = new();

    // Makes FB2, EPUB and DOCX of a recognized book (one build for the three), with the title found in its pages.
    private void Prebuild(string id, Meta meta)
    {
        var state = new ServerExportState { Total = meta.Pages };
        if (!prebuilding_.TryAdd(id, state))
        {
            return;
        }
        int version = versions_.GetValueOrDefault(id);
        _ = service_.InSlotAsync(() =>
        {
            try
            {
                Book built = BuildBook(id, meta, Path.GetFileNameWithoutExtension(meta.Name), (done, _) => state.Done = done);
                string temp = AutoFolder(id) + ".new";
                Directory.CreateDirectory(temp);
                foreach (ExportFormat format in new[] { ExportFormat.Fb2, ExportFormat.Epub, ExportFormat.Docx })
                {
                    BookExporter.Save(built, format, Path.Combine(temp, "book" + BookExporter.Extension(format)));
                }
                File.WriteAllText(Path.Combine(temp, "title.txt"), built.Title);
                lock (lock_)
                {
                    if (versions_.GetValueOrDefault(id) == version && Directory.Exists(Folder(id)))
                    {
                        if (Directory.Exists(AutoFolder(id)))
                        {
                            Directory.Delete(AutoFolder(id), true);
                        }
                        Directory.Move(temp, AutoFolder(id));
                    }
                    else
                    {
                        Directory.Delete(temp, true);
                    }
                }
                state.Title = built.Title;
                state.Ready = true;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                state.Error = e.Message;
            }
            finally
            {
                prebuilding_.TryRemove(id, out _);
            }
            return true;
        });
    }

    // The pages of a book changed: the files made in advance are not valid any more.
    private void Invalidate(string id)
    {
        versions_.AddOrUpdate(id, 1, (_, v) => v + 1);
        if (Directory.Exists(AutoFolder(id)))
        {
            Directory.Delete(AutoFolder(id), true);
        }
    }

    // Builds the book from its recognized pages and its file.
    private Book BuildBook(string id, Meta meta, string fallbackTitle, Action<int, int> progress)
    {
        // One open file per thread of the builder: a source reads one page at a time, and reading the page images (for the
        // pictures) is most of the work.
        string file = BookPath(id, meta);
        var sources = new System.Collections.Concurrent.ConcurrentBag<IPageSource>();
        using var source = new ThreadLocal<IPageSource>(() =>
        {
            IPageSource opened = PageSources.Open(new[] { file });
            sources.Add(opened);
            return opened;
        });
        using var close = new Closer(sources);
        var pages = new List<BuilderPage>();
        for (int i = 0; i < meta.Pages; i++)
        {
            int index = i;
            OcrPage page = JsonSerializer.Deserialize<OcrPage>(File.ReadAllText(PagePath(id, index)), json_)!;
            pages.Add(new BuilderPage(page, () => source.Value!.GetPage(index)));
        }
        var options = new BuilderOptions { FallbackTitle = fallbackTitle, Languages = meta.Languages.Split('+') };
        return BookBuilder.Build(pages, options, progress);
    }

    private string ExportPath(string id) => Path.Combine(Folder(id), "export", "book");

    private string AutoFolder(string id) => Path.Combine(Folder(id), "export", "auto");

    private string AutoPath(string id, ExportFormat format) => Path.Combine(AutoFolder(id), "book" + BookExporter.Extension(format));

    // Closes the files that the threads of an export opened.
    private sealed class Closer(System.Collections.Concurrent.ConcurrentBag<IPageSource> sources) : IDisposable
    {
        public void Dispose()
        {
            foreach (IPageSource source in sources)
            {
                source.Dispose();
            }
        }
    }

    // ---------------------------------------------------------------- the queue

    // Under the lock. Queues the asked pages, or all that are not done (and not failed), unless they are queued or running already.
    private void Start(string id, Meta meta, ServerRecognition request, string owner)
    {
        // The engines of a running book make the searchable PDF or not; a change of mind takes new ones.
        if (jobs_.TryGetValue(id, out Job? job) && job.Pdf != request.Pdf)
        {
            job.Queued.Clear();
            Remove(job);
            job = null;
        }
        if (job == null)
        {
            IPageSource source;
            try
            {
                source = PageSources.Open(new[] { BookPath(id, meta) });
            }
            catch (ImportException e)
            {
                meta.Running = false;
                SaveMeta(id, meta);
                throw new ArgumentException(e.Message);
            }
            job = new Job(id, source, owner, meta.Languages, meta.Best, request.Pdf, service_.Pool(meta.Languages, meta.Best, request.Pdf));
            jobs_[id] = job;
            turns_.Add(job);
        }
        int added = 0;
        for (int page = 0; page < meta.Pages; page++)
        {
            if ((request.Pages == null || request.Pages.Contains(page)) && !File.Exists(PagePath(id, page)) &&
                !meta.Errors.ContainsKey(page) && !job.Queued.Contains(page) && !job.Running.Contains(page))
            {
                job.Queued.Add(page);
                added++;
            }
        }
        meta.Running = job.Queued.Count + job.Running.Count > 0;
        meta.Owner = owner;
        SaveMeta(id, meta);
        if (!meta.Running)
        {
            Remove(job);
        }
        else if (added > 0)
        {
            queued_.Release(added);
        }
    }

    // Under the lock. With discard the pages that are running now are not kept (their languages are not valid any more).
    private void Stop(string id, Meta meta, bool discard)
    {
        if (jobs_.TryGetValue(id, out Job? job))
        {
            job.Queued.Clear();
            job.Discard |= discard;
            Remove(job);
        }
        meta.Running = false;
        SaveMeta(id, meta);
    }

    // Under the lock: the book takes no more turns; its file is closed when its last page is done.
    private void Remove(Job job)
    {
        jobs_.Remove(job.Id);
        int at = turns_.IndexOf(job);
        if (at >= 0)
        {
            turns_.RemoveAt(at);
            if (nextTurn_ > at)
            {
                nextTurn_--;
            }
        }
        job.Removed = true;
        if (job.Running.Count == 0)
        {
            job.Source.Dispose();
        }
    }

    private async Task WorkAsync()
    {
        while (true)
        {
            await queued_.WaitAsync();
            Job? job = null;
            int page = -1;
            lock (lock_)
            {
                // The next book in turn that has a page waiting.
                for (int i = 0; i < turns_.Count && job == null; i++)
                {
                    Job candidate = turns_[(nextTurn_ + i) % turns_.Count];
                    if (candidate.Queued.Count > 0)
                    {
                        job = candidate;
                        nextTurn_ = (nextTurn_ + i + 1) % turns_.Count;
                    }
                }
                if (job == null)
                {
                    continue;
                }
                page = job.Queued.Min;
                job.Queued.Remove(page);
                job.Running.Add(page);
            }
            OcrPage? result = null;
            string? error = null;
            try
            {
                result = await service_.RecognizeAsync(job.Pool, job.Languages, job.Best, () => job.Source.GetPage(page));
            }
            catch (Exception e) when (e is ImportException or OcrException or ArgumentException or InvalidOperationException or IOException)
            {
                error = e.Message;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                error = $"{e.GetType().Name}: {e.Message}";
            }
            Finish(job, page, result, error);
        }
    }

    private void Finish(Job job, int page, OcrPage? result, string? error)
    {
        lock (lock_)
        {
            job.Running.Remove(page);
            Meta? meta = LoadMeta(job.Id);
            if (meta != null && !job.Discard)
            {
                if (result != null)
                {
                    // Written aside and moved, so that a page is never read half written.
                    string path = PagePath(job.Id, page);
                    File.WriteAllText(path + ".part", JsonSerializer.Serialize(result, json_));
                    File.Move(path + ".part", path, true);
                    Invalidate(job.Id);
                }
                else
                {
                    meta.Errors[page] = error ?? "The page was not recognized.";
                }
            }
            if (job.Removed)
            {
                if (job.Running.Count == 0)
                {
                    job.Source.Dispose();
                }
            }
            else if (job.Queued.Count == 0 && job.Running.Count == 0)
            {
                Remove(job);
                if (meta != null)
                {
                    meta.Running = false;
                    // The whole book is recognized: its files are made now, so that an export is ready at once.
                    if (meta.Errors.Count == 0 && Status(job.Id, meta).Done.Count == meta.Pages)
                    {
                        Prebuild(job.Id, meta);
                    }
                }
            }
            if (meta != null)
            {
                SaveMeta(job.Id, meta);
            }
        }
    }

    // Once an hour: the books that nobody opened for 30 days go, with the files that an upload left behind.
    private async Task CleanUpAsync()
    {
        while (true)
        {
            try
            {
                foreach (string dir in Directory.EnumerateDirectories(root_))
                {
                    string id = Path.GetFileName(dir);
                    lock (lock_)
                    {
                        if (IsId(id))
                        {
                            Meta? meta = LoadMeta(id);
                            if (meta != null && !jobs_.ContainsKey(id) && DateTime.UtcNow - meta.LastAccess > KeepFor)
                            {
                                Directory.Delete(dir, true);
                            }
                        }
                        else if (id.StartsWith("incoming-", StringComparison.Ordinal) &&
                                 DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) > TimeSpan.FromDays(1))
                        {
                            Directory.Delete(dir, true);
                        }
                    }
                }
            }
            catch (IOException)
            {
                // Next time.
            }
            await Task.Delay(TimeSpan.FromHours(1));
        }
    }

    // ---------------------------------------------------------------- files

    private ServerBook Status(string id, Meta meta)
    {
        var done = new List<int>();
        foreach (string file in Directory.EnumerateFiles(PagesFolder(id), "*.json"))
        {
            if (int.TryParse(Path.GetFileNameWithoutExtension(file), out int page))
            {
                done.Add(page);
            }
        }
        done.Sort();
        return new ServerBook
        {
            Name = meta.Name,
            Pages = meta.Pages,
            Languages = meta.Languages,
            Best = meta.Best,
            Running = jobs_.ContainsKey(id),
            Done = done,
            Errors = new Dictionary<int, string>(meta.Errors),
        };
    }

    private string Folder(string id) => Path.Combine(root_, id);

    // The file of a book while it comes.
    private string IncomingPath(string id) => Path.Combine(root_, "incoming-" + id, "data");

    private string PagesFolder(string id) => Path.Combine(Folder(id), "pages");

    private string PagePath(string id, int page) => Path.Combine(PagesFolder(id), $"{page}.json");

    private string BookPath(string id, Meta meta) => Path.Combine(Folder(id), "book" + meta.Extension);

    private Meta? LoadMeta(string id)
    {
        string path = Path.Combine(Folder(id), "meta.json");
        return File.Exists(path) ? JsonSerializer.Deserialize<Meta>(File.ReadAllText(path), json_) : null;
    }

    private void SaveMeta(string id, Meta meta)
    {
        string path = Path.Combine(Folder(id), "meta.json");
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(meta, json_));
        File.Move(path + ".new", path, true);
    }

    private sealed class Meta
    {
        public string Name { get; set; } = "";
        public string Extension { get; set; } = "";
        public int Pages { get; set; }
        public string Languages { get; set; } = "";
        // The candidates the languages were detected from, if they were.
        public string DetectedFrom { get; set; } = "";
        public bool Best { get; set; }
        public bool Pdf { get; set; }
        public bool Running { get; set; }
        public string Owner { get; set; } = "";
        public DateTime LastAccess { get; set; }
        public Dictionary<int, string> Errors { get; set; } = new();
    }

    // A running book: its open file, the pages that wait and the pages in work.
    private sealed class Job(string id, IPageSource source, string owner, string languages, bool best, bool pdf, OcrEnginePool pool)
    {
        public string Languages { get; } = languages;
        public bool Best { get; } = best;
        public string Id { get; } = id;
        public IPageSource Source { get; } = source;
        public string Owner { get; } = owner;
        public bool Pdf { get; } = pdf;
        public OcrEnginePool Pool { get; } = pool;
        public SortedSet<int> Queued { get; } = new();
        public HashSet<int> Running { get; } = new();
        public bool Discard { get; set; }
        public bool Removed { get; set; }
    }
}
