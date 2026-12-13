// The books of the site: the file the page sent, under the SHA-256 of its bytes, and the recognized pages. The server reads the
// pages from the file itself and recognizes them to the end, also when the page in the browser is closed. Opening the same file
// again finds the book by its hash: no links or accounts. A book that nobody opened for 30 days is deleted.
//
//   books/<sha256>/book.pdf       the file (the extension says what it is: PDF, DjVu or an image)
//   books/<sha256>/meta.json      name, pages, languages, errors, running or not, last access
//   books/<sha256>/pages/<n>.json the recognized page n (from 0), as /api/ocr sends it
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
    /// <summary>The largest file: Cloudflare in front of the site takes no bigger requests.</summary>
    public const long MaxFileSize = 100L * 1024 * 1024;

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

    /// <summary>
    /// Takes a file: checks that its SHA-256 is the id and that it opens, and keeps it. A book the server has already is kept
    /// as it is (with its pages).
    /// </summary>
    public async Task<ServerBook> AddAsync(string id, string name, Stream body, CancellationToken token)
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
        string temp = Path.Combine(root_, "incoming-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            string file = Path.Combine(temp, "book" + extension);
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            await using (FileStream target = File.Create(file))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await body.ReadAsync(buffer, token)) > 0)
                {
                    total += read;
                    if (total > MaxFileSize)
                    {
                        throw new ArgumentException("The file is larger than 100 MB.");
                    }
                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), token);
                }
                if (Convert.ToHexStringLower(hash.GetHashAndReset()) != id)
                {
                    throw new ArgumentException("The file does not match its hash.");
                }
            }
            int pages;
            try
            {
                using IPageSource source = PageSources.Open(new[] { file });
                pages = source.PageCount;
            }
            catch (ImportException e)
            {
                throw new ArgumentException(e.Message);
            }
            var meta = new Meta { Name = Path.GetFileName(name), Extension = extension, Pages = pages, LastAccess = DateTime.UtcNow };
            File.WriteAllText(Path.Combine(temp, "meta.json"), JsonSerializer.Serialize(meta, json_));
            Directory.CreateDirectory(Path.Combine(temp, "pages"));
            lock (lock_)
            {
                if (!Directory.Exists(Folder(id)))
                {
                    Directory.Move(temp, Folder(id));
                }
            }
            return Get(id) ?? throw new IOException("The book was not kept.");
        }
        finally
        {
            if (Directory.Exists(temp))
            {
                Directory.Delete(temp, true);
            }
        }
    }

    /// <summary>
    /// Starts or extends the recognition of a book. Returns null when the server does not have the book; throws
    /// <see cref="InvalidOperationException"/> when the owner has too many running books.
    /// </summary>
    public ServerBook? Recognize(string id, ServerRecognition request, string owner)
    {
        service_.CheckLanguages(request.Languages);
        lock (lock_)
        {
            Meta? meta = LoadMeta(id);
            if (meta == null)
            {
                return null;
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
                meta.Errors.Clear();
                meta.Languages = request.Languages;
                meta.Best = request.Best;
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
                                 DateTime.UtcNow - Directory.GetCreationTimeUtc(dir) > TimeSpan.FromDays(1))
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
