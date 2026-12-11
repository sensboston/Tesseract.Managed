// Port of TessBaseAPI::ProcessPages, ProcessPagesInternal, ProcessPagesFileList,
// ProcessPagesMultipageTiff and ProcessPage from Tesseract 5.5.5 src/api/baseapi.cpp.
// The managed implementation accepts filesystem paths and file lists. URLs and stdin streaming
// are omitted because the managed API has no CURL or native FILE stream interface.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Leptonica;
using Tesseract.CCMain;
using Tesseract.CCUtil;

namespace Tesseract;

public sealed partial class TessBaseApi
{
    /// <summary>Mirrors TessBaseAPI::ProcessPages.</summary>
    public bool ProcessPages(string filename, string? retryConfig, int timeoutMillisec,
                             TessResultRenderer? renderer)
    {
        return ProcessPagesInternal(filename, retryConfig, timeoutMillisec, renderer);
    }

    /// <summary>Mirrors TessBaseAPI::ProcessPagesInternal.</summary>
    public bool ProcessPagesInternal(string filename, string? retryConfig, int timeoutMillisec,
                                     TessResultRenderer? renderer)
    {
        if (tesseract_ == null || string.IsNullOrEmpty(filename))
        {
            return false;
        }
        if (!File.Exists(filename))
        {
            TessLog.TPrintf("Error, cannot read input file " + filename + "\n");
            return false;
        }

        using FileStream stream = File.OpenRead(filename);
        // upstream: findFileFormat fails for a file that is not an image and the file is then a list of files; the decoders
        // of Leptonica.Managed throw for it (see DecodeGuard).
        if (DecodeGuard.Try(() => Pix.FileFormatIsTiff(stream), false))
        {
            int pageCount = 0;
            DecodeGuard.Try(() =>
            {
                Pix.TiffGetCount(stream, out pageCount);
                return true;
            }, false);
            if (renderer != null && !renderer.BeginDocument(GetStringVariable("document_title") ?? string.Empty))
            {
                return false;
            }
            int selectedPage = -1;
            tesseract_.Params.GetIntVariable("tessedit_page_number", out selectedPage);
            bool ok = ProcessPagesMultipageTiff(filename, pageCount, selectedPage, retryConfig,
                                                timeoutMillisec, renderer);
            return ok && (renderer == null || renderer.EndDocument());
        }

        // pixRead returns NULL for a file that is not an image; then the file is a list of image files.
        Pix? pix;
        try
        {
            pix = DecodeGuard.CallOrNull(() => Pix.Read(filename));
        }
        catch (Exception exception) when (exception is IOException || exception is InvalidOperationException)
        {
            pix = null;
        }
        if (pix == null)
        {
            return ProcessPagesFileList(File.ReadAllLines(filename), retryConfig, timeoutMillisec, renderer);
        }

        if (renderer != null && !renderer.BeginDocument(GetStringVariable("document_title") ?? string.Empty))
        {
            return false;
        }
        bool result = ProcessPage(pix, 0, filename, retryConfig, timeoutMillisec, renderer);
        return result && (renderer == null || renderer.EndDocument());
    }

    // baseapi.cpp: TessBaseAPI::ProcessPagesFileList.
    internal bool ProcessPagesFileList(IReadOnlyList<string> filenames, string? retryConfig,
                                       int timeoutMillisec, TessResultRenderer? renderer)
    {
        if (tesseract_ == null)
        {
            return false;
        }
        bool begun = false;
        if (renderer != null)
        {
            begun = renderer.BeginDocument(GetStringVariable("document_title") ?? string.Empty);
            if (!begun)
            {
                return false;
            }
        }
        for (int i = 0; i < filenames.Count; i++)
        {
            string filename = filenames[i].Trim();
            if (filename.Length == 0)
            {
                continue;
            }
            // pixRead returns NULL for a file that cannot be read: "Image file ... cannot be read!".
            Pix? pix;
            try
            {
                pix = DecodeGuard.CallOrNull(() => Pix.Read(filename));
            }
            catch (Exception exception) when (exception is IOException || exception is InvalidOperationException)
            {
                pix = null;
            }
            if (pix == null)
            {
                return false;
            }
            if (!ProcessPage(pix, i, filename, retryConfig, timeoutMillisec, renderer))
            {
                return false;
            }
        }
        return renderer == null || renderer.EndDocument();
    }

    // baseapi.cpp: TessBaseAPI::ProcessPagesMultipageTiff.
    internal bool ProcessPagesMultipageTiff(string filename, int pageCount, int selectedPage,
                                            string? retryConfig, int timeoutMillisec,
                                            TessResultRenderer? renderer)
    {
        int firstPage = selectedPage >= 0 ? selectedPage : 0;
        int endPage = selectedPage >= 0 ? selectedPage + 1 : pageCount;
        for (int page = firstPage; page < endPage; page++)
        {
            // pixReadTiff returns NULL at the end of the file or for a page that cannot be read.
            int tiffPage = page;
            Pix? pix = DecodeGuard.CallOrNull(() => Pix.ReadTiff(filename, tiffPage));
            if (pix == null)
            {
                break;
            }
            if (pageCount > 1 || page > 0)
            {
                TessLog.TPrintf("Page " + (page + 1).ToString(CultureInfo.InvariantCulture) + "\n");
            }
            SetVariable("applybox_page", page.ToString(CultureInfo.InvariantCulture));
            if (!ProcessPage(pix, page, filename, retryConfig, timeoutMillisec, renderer))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Mirrors TessBaseAPI::ProcessPage.</summary>
    public bool ProcessPage(Pix pix, int pageIndex, string filename, string? retryConfig,
                            int timeoutMillisec, TessResultRenderer? renderer)
    {
        SetInputName(filename);
        SetImage(pix);
        bool failed;
        if (GetPageSegMode() == PageSegMode.PSM_AUTO_ONLY)
        {
            failed = AnalyseLayout() == null;
        }
        else if (GetPageSegMode() == PageSegMode.PSM_OSD_ONLY)
        {
            failed = FindLines() != 0;
        }
        else if (timeoutMillisec > 0)
        {
            ETEXT_DESC monitor = new ETEXT_DESC();
            monitor.set_deadline_msecs(timeoutMillisec);
            failed = Recognize(monitor) < 0;
        }
        else
        {
            failed = Recognize() < 0;
        }

        if (failed && !string.IsNullOrEmpty(retryConfig))
        {
            ReadConfigFile(retryConfig);
            SetImage(pix);
            failed = Recognize() < 0;
        }
        if (!failed && renderer != null)
        {
            failed = !renderer.AddImage(this);
        }
        return !failed;
    }
}
