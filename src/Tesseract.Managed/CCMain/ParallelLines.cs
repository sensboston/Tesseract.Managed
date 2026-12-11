// Not a port of an upstream file: this port only. Recognition of the text lines of one page on several threads.
//
// Upstream recognizes the lines (in the LSTM build every WordData is one line) one after the other:
// RecogAllWordsPassN calls classify_word_and_language for each, which calls LSTMRecognizeWord. What dominates the time is
// the first part of that: the line image, the network and the beam search. That part is a pure function of the line and the
// language: LSTMRecognizer::RecognizeLine seeds its randomizer from the immutable sample iteration before each use
// (SetRandomSeed), and the beam search, the scratch space and the Dict state are made per line or are per recognizer. The
// second part - which language is tried first (most_recently_used_), SelectBestWords, ConsumeWordResults, ReplaceCurrentWord
// and the progress monitor - depends on the order of the lines, and it stays sequential and unchanged.
//
// So the lines run in two parts:
//   - Workers (and the calling thread, when it needs a result that nobody has started) run GetRectImage and
//     RecognizeLineImage for (line, language) with a recognizer that is their own: a clone over the same shared model.
//     The result is a list of WERD_RES that LSTMRecognizeWord takes instead of running the network.
//   - The calling thread runs classify_word_and_language as before.
// The inputs that the workers read from the page (the box of the line, the rotation and box of the block) are copied
// before they start, so no worker reads a structure that PAGE_RES_IT changes.
//
// Languages: with several languages a line is tried in the most recently used one first, and in the others only when the
// result is not acceptable. The workers guess the first language (the one that the calling thread used last); a wrong guess
// costs only the wasted work, because the calling thread runs the line itself when the result it needs is not there. The
// output is the same for every number of threads.
//
// Not parallel: the debug levels that print (classify_debug_level, multilang_debug_level), because the output of several
// threads would mix.
using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using Tesseract.Lstm;

namespace Tesseract.CCMain;

/// <summary>What the worker threads did on one page (for the tests and the benchmarks).</summary>
internal sealed class ParallelLinesStats
{
    // The number of worker threads and the lines of the page.
    internal int Threads;
    internal int Lines;

    // Results that the calling thread found done or running on a worker, and results that it had to run itself.
    internal int Prefetched;
    internal int RunByCaller;

    // Of the results that the calling thread ran itself: the worker had run the line in another language (the guess of
    // the language was wrong).
    internal int WrongLanguage;

    // Results that a worker made and that nobody asked for.
    internal int Wasted;

    // The fraction of the results that the calling thread found ready or running.
    internal double HitRate => Prefetched + RunByCaller == 0 ? 1.0 : (double)Prefetched / (Prefetched + RunByCaller);
}

/// <summary>One line in one language: what a thread needs to recognize it, and the result.</summary>
internal sealed class LstmLineJob
{
    internal const int Free = 0;
    internal const int Running = 1;
    internal const int Done = 2;

    internal LstmLineJob(LstmLineScheduler scheduler, int line, int language_index, Tesseract language, TBOX word_box,
                         FCOORD block_re_rotation, TBOX block_box)
    {
        Scheduler = scheduler;
        Line = line;
        LanguageIndex = language_index;
        Language = language;
        WordBox = word_box;
        BlockReRotation = block_re_rotation;
        BlockBox = block_box;
    }

    internal readonly LstmLineScheduler Scheduler;
    internal readonly int Line;

    // The index in WordData.lang_words: the index of the language in sub_langs_, sub_langs_.Count for the master.
    internal readonly int LanguageIndex;

    // The engine of the language whose parameters, unicharset and image the line is recognized with.
    internal readonly Tesseract Language;
    internal readonly TBOX WordBox;
    internal readonly FCOORD BlockReRotation;
    internal readonly TBOX BlockBox;

    // The three below are guarded by the lock of the scheduler.
    internal int State;
    internal bool RunByWorker;
    internal bool Asked;
    internal PointerVector<WERD_RES>? Words;
    internal Exception? Error;
}

/// <summary>The clones of the recognizers of all the languages for one worker thread.</summary>
internal sealed class LstmWorkerSet
{
    internal LstmWorkerSet(LSTMRecognizer[] recognizers)
    {
        Recognizers = recognizers;
    }

    // Indexed like WordData.lang_words.
    internal LSTMRecognizer[] Recognizers { get; }

    internal void Dispose()
    {
        foreach (LSTMRecognizer recognizer in Recognizers)
        {
            recognizer.DisposeClone();
        }
    }
}

/// <summary>Hands out the lines of a page to the worker threads and the results to the calling thread.</summary>
internal sealed class LstmLineScheduler
{
    private readonly Tesseract master_;
    private readonly LstmLineJob[][] jobs_;
    private readonly LstmWorkerSet[] sets_;
    private readonly object gate_ = new object();
    private readonly int window_;
    private int next_;
    private int position_;
    private int active_;
    private bool finished_;
    private Tesseract predicted_;

    internal LstmLineScheduler(Tesseract master, LstmLineJob[][] jobs, LstmWorkerSet[] sets)
    {
        master_ = master;
        jobs_ = jobs;
        sets_ = sets;
        predicted_ = master;
        window_ = Math.Max(4, 3 * sets.Length);
        Stats = new ParallelLinesStats { Threads = sets.Length, Lines = jobs.Length };
    }

    internal ParallelLinesStats Stats { get; }

    // Starts the worker threads. The calling thread is the consumer of the results; it recognizes a line itself only when no
    // worker has started it.
    internal void Start()
    {
        for (int k = 0; k < sets_.Length; ++k)
        {
            LstmWorkerSet set = sets_[k];
            Task.Run(() => WorkerLoop(set));
        }
    }

    // Called by the calling thread before it recognizes line w: the lines before w are not needed any more, and the
    // language that it used last is the guess of the workers for the lines that follow.
    internal void Position(int w, Tesseract most_recently_used)
    {
        lock (gate_)
        {
            position_ = w;
            predicted_ = most_recently_used;
            Monitor.PulseAll(gate_);
        }
    }

    // Stops the workers and waits until those that are running a line are out. Workers that have not started will find
    // the scheduler finished and do nothing.
    internal void Finish()
    {
        lock (gate_)
        {
            finished_ = true;
            Monitor.PulseAll(gate_);
            while (active_ > 0)
            {
                Monitor.Wait(gate_);
            }
            foreach (LstmLineJob[] line in jobs_)
            {
                foreach (LstmLineJob? job in line)
                {
                    if (job != null && job.State == LstmLineJob.Done && !job.Asked && job.RunByWorker)
                    {
                        ++Stats.Wasted;
                    }
                }
            }
        }
    }

    // The job of line w in the language of the engine, or null.
    internal LstmLineJob? JobFor(int w, Tesseract language)
    {
        LstmLineJob[] line = jobs_[w];
        for (int i = 0; i < line.Length; ++i)
        {
            if (line[i] != null && ReferenceEquals(line[i].Language, language))
            {
                return line[i];
            }
        }
        return null;
    }

    // Gives the result of the job to the calling thread: waits for a worker that has started it, or runs it here with
    // the recognizer of the engine itself when nobody has. Returns false when the result was taken before.
    internal bool Obtain(LstmLineJob job, PointerVector<WERD_RES> words)
    {
        bool run_here = false;
        lock (gate_)
        {
            job.Asked = true;
            for (;;)
            {
                if (job.State == LstmLineJob.Done)
                {
                    break;
                }
                if (job.State == LstmLineJob.Free)
                {
                    job.State = LstmLineJob.Running;
                    run_here = true;
                    break;
                }
                Monitor.Wait(gate_);
            }
            if (run_here)
            {
                ++Stats.RunByCaller;
                LstmLineJob[] line = jobs_[job.Line];
                for (int i = 0; i < line.Length; ++i)
                {
                    if (line[i] != null && line[i] != job && line[i].RunByWorker)
                    {
                        ++Stats.WrongLanguage;
                        break;
                    }
                }
            }
            else if (job.Words != null || job.Error != null)
            {
                ++Stats.Prefetched;
            }
        }
        if (run_here)
        {
            Run(job, job.Language.lstm_recognizer_!);
            lock (gate_)
            {
                job.State = LstmLineJob.Done;
                Monitor.PulseAll(gate_);
            }
        }
        if (job.Error != null)
        {
            ExceptionDispatchInfo.Capture(job.Error).Throw();
        }
        PointerVector<WERD_RES>? result = job.Words;
        if (result == null)
        {
            return false;
        }
        job.Words = null;
        for (int i = 0; i < result.size(); ++i)
        {
            words.push_back(result[i]);
        }
        return true;
    }

    // The part of LSTMRecognizeWord that does not depend on the order of the lines.
    private static void Run(LstmLineJob job, LSTMRecognizer recognizer)
    {
        try
        {
            Tesseract language = job.Language;
            PointerVector<WERD_RES> words = new PointerVector<WERD_RES>();
            ImageData? im_data = language.GetRectImage(job.WordBox, job.BlockReRotation, job.BlockBox, 4,
                                                       out TBOX word_box);
            if (im_data != null)
            {
                language.RecognizeLineImage(recognizer, im_data, word_box, words);
            }
            job.Words = words;
        }
        catch (Exception e)
        {
            job.Error = e;
        }
    }

    private void WorkerLoop(LstmWorkerSet set)
    {
        lock (gate_)
        {
            if (finished_)
            {
                return;
            }
            ++active_;
        }
        try
        {
            for (;;)
            {
                LstmLineJob job;
                lock (gate_)
                {
                    for (;;)
                    {
                        if (finished_)
                        {
                            return;
                        }
                        if (next_ < position_)
                        {
                            next_ = position_;
                        }
                        if (next_ >= jobs_.Length)
                        {
                            return;
                        }
                        if (next_ >= position_ + window_)
                        {
                            Monitor.Wait(gate_);
                            continue;
                        }
                        int w = next_++;
                        LstmLineJob? candidate = JobFor(w, predicted_);
                        if (candidate == null || candidate.State != LstmLineJob.Free)
                        {
                            continue;
                        }
                        candidate.State = LstmLineJob.Running;
                        candidate.RunByWorker = true;
                        job = candidate;
                        break;
                    }
                }
                Run(job, set.Recognizers[job.LanguageIndex]);
                lock (gate_)
                {
                    job.State = LstmLineJob.Done;
                    Monitor.PulseAll(gate_);
                }
            }
        }
        finally
        {
            lock (gate_)
            {
                --active_;
                Monitor.PulseAll(gate_);
            }
        }
    }
}

internal sealed partial class Tesseract
{
    // The recognizers of the worker threads, kept from page to page (the clone of a Dict is not free).
    internal readonly List<LstmWorkerSet> worker_sets_ = new List<LstmWorkerSet>();

    // The statistics of the last page that ran with more than one thread; null before the first.
    internal ParallelLinesStats? last_parallel_lines_stats_;

    // The language engines in the order of WordData.lang_words: sub_langs_, then this.
    private Tesseract LanguageAt(int index)
    {
        return index < sub_langs_.Count ? sub_langs_[index] : this;
    }

    // lstm_parallel_lines: 1 or less = sequential, 0 = automatic, N = N threads.
    private int ParallelLineThreads(int line_count)
    {
        int n = lstm_parallel_lines.Value;
        if (n == 0)
        {
            n = Math.Min(Environment.ProcessorCount, 8);
        }
        if (n <= 1 || line_count < 2)
        {
            return 1;
        }
        n = Math.Min(n, line_count);
        for (int i = 0; i <= sub_langs_.Count; ++i)
        {
            Tesseract language = LanguageAt(i);
            if (language.lstm_recognizer_ == null ||
                language.tessedit_ocr_engine_mode.Value != (int)OcrEngineMode.OEM_LSTM_ONLY ||
                language.classify_debug_level.Value > 0 || language.multilang_debug_level.Value > 0)
            {
                return 1;
            }
        }
        return n;
    }

    // Makes the scheduler of the page, or returns null when the lines run one after the other.
    private LstmLineScheduler? StartParallelLines(int pass_n, List<WordData> words)
    {
        if (pass_n != 1)
        {
            return null;
        }
        int threads = ParallelLineThreads(words.Count);
        if (threads <= 1)
        {
            return null;
        }
        int language_count = sub_langs_.Count + 1;
        // The recognizers are cloned here, on the thread that owns this engine.
        while (worker_sets_.Count < threads)
        {
            LSTMRecognizer[] clones = new LSTMRecognizer[language_count];
            for (int i = 0; i < language_count; ++i)
            {
                clones[i] = LanguageAt(i).lstm_recognizer_!.CloneForWorker();
            }
            worker_sets_.Add(new LstmWorkerSet(clones));
        }
        LstmWorkerSet[] sets = new LstmWorkerSet[threads];
        for (int k = 0; k < sets.Length; ++k)
        {
            sets[k] = worker_sets_[k];
        }
        LstmLineJob[][] jobs = new LstmLineJob[words.Count][];
        LstmLineScheduler scheduler = new LstmLineScheduler(this, jobs, sets);
        for (int w = 0; w < words.Count; ++w)
        {
            WordData word = words[w];
            jobs[w] = new LstmLineJob[language_count];
            if (word.word == null || word.block == null || word.word.tess_failed)
            {
                continue;
            }
            for (int i = 0; i < language_count && i < word.lang_words.size(); ++i)
            {
                WERD_RES? lang_word = word.lang_words[i];
                if (lang_word == null || lang_word.word == null)
                {
                    continue;
                }
                Tesseract language = LanguageAt(i);
                TBOX word_box = language.LSTMWordBox(word.row, lang_word);
                jobs[w][i] = new LstmLineJob(scheduler, w, i, language, word_box, word.block.re_rotation(),
                                             word.block.pdblk.bounding_box());
            }
            word.lstm_jobs = jobs[w];
        }
        last_parallel_lines_stats_ = scheduler.Stats;
        scheduler.Start();
        return scheduler;
    }

    // Takes the result that a worker made for the line (or makes it here) instead of running the network. False when the
    // lines do not run in parallel.
    private bool TryTakeParallelLine(WordData word_data, PointerVector<WERD_RES> words)
    {
        LstmLineJob?[]? jobs = word_data.lstm_jobs;
        if (jobs == null)
        {
            return false;
        }
        for (int i = 0; i < jobs.Length; ++i)
        {
            LstmLineJob? job = jobs[i];
            if (job != null && ReferenceEquals(job.Language, this))
            {
                return job.Scheduler.Obtain(job, words);
            }
        }
        return false;
    }
}
