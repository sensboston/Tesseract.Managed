// Port of the base class and of the text and TSV renderers of Tesseract 5.5.5 src/api/renderer.cpp and
// include/tesseract/renderer.h (M2.12): TessResultRenderer, TessTextRenderer, TessTsvRenderer.
//
// Not ported, and why:
// - TessUnlvRenderer, TessBoxTextRenderer, TessOsdRenderer (GetUNLVText, GetBoxText and GetOsdText are not ported,
//   see BaseApi.cs), and the PDF renderer: M5.
// - The FILE * of upstream: the output goes to a file that the renderer opens (outputbase + "." + extension, or
//   standard output for "-" and "stdout"), to a Stream the caller gives, or to a buffer in memory (GetOutput).
// - font_info of TessTsvRenderer is stored and not used, as in upstream (the TSV text has no font columns).
// - The destructor: Dispose closes the file and disposes the next renderer.

using System;
using System.IO;
using System.Text;

namespace Tesseract;

/// <summary>
/// Interface for rendering the results into a document, such as text or TSV (renderer.h: TessResultRenderer). Renderers
/// form a list (Insert); BeginDocument, AddImage and EndDocument run on every renderer of it.
/// </summary>
public abstract class TessResultRenderer : IDisposable
{
    private TessResultRenderer? next_;
    private Stream? fout_;
    private readonly bool ownsStream_;
    private readonly MemoryStream? memory_;
    private string title_ = string.Empty;
    private int imagenum_ = -1;
    private bool happy_ = true;

    /// <summary>
    /// Writes to the file outputbase + "." + extension, or to standard output if outputbase is "-" or "stdout"
    /// (renderer.cpp: TessResultRenderer::TessResultRenderer).
    /// </summary>
    /// <param name="outputbase">The name of the output file without the extension.</param>
    /// <param name="extension">The extension of the file, for example "txt".</param>
    protected TessResultRenderer(string outputbase, string extension)
    {
        ArgumentNullException.ThrowIfNull(outputbase);
        ArgumentNullException.ThrowIfNull(extension);
        FileExtension = extension;
        if (outputbase != "-" && outputbase != "stdout")
        {
            string outfile = outputbase + "." + extension;
            try
            {
                fout_ = new FileStream(outfile, FileMode.Create, FileAccess.Write, FileShare.Read);
                ownsStream_ = true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                                      e is System.Security.SecurityException || e is NotSupportedException ||
                                      e is ArgumentException)
            {
                happy_ = false;
            }
        }
        else
        {
            fout_ = Console.OpenStandardOutput();
        }
    }

    /// <summary>Writes to a stream that the caller gives.</summary>
    /// <param name="output">The stream, which must be writable.</param>
    /// <param name="extension">The extension of the format, for example "txt".</param>
    /// <param name="leaveOpen">If true, Dispose does not close the stream.</param>
    protected TessResultRenderer(Stream output, string extension, bool leaveOpen)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(extension);
        FileExtension = extension;
        fout_ = output;
        ownsStream_ = !leaveOpen;
    }

    /// <summary>Writes to a buffer in memory; GetOutput and GetOutputBytes return it.</summary>
    /// <param name="extension">The extension of the format, for example "txt".</param>
    protected TessResultRenderer(string extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        FileExtension = extension;
        memory_ = new MemoryStream();
        fout_ = memory_;
        ownsStream_ = true;
    }

    /// <summary>Takes the next renderer into the list after this one (renderer.cpp: TessResultRenderer::insert).</summary>
    /// <param name="next">The renderer to add; its own list goes with it.</param>
    public void Insert(TessResultRenderer? next)
    {
        if (next == null)
        {
            return;
        }

        TessResultRenderer? remainder = next_;
        next_ = next;
        if (remainder != null)
        {
            while (next.next_ != null)
            {
                next = next.next_;
            }
            next.next_ = remainder;
        }
    }

    /// <summary>The next renderer of the list, or null (renderer.h: next).</summary>
    public TessResultRenderer? Next => next_;

    /// <summary>The file extension of the format (renderer.h: file_extension).</summary>
    public string FileExtension { get; }

    /// <summary>The title of the document (renderer.h: title).</summary>
    public string Title => title_;

    /// <summary>True if everything is fine; false if something went wrong (renderer.h: happy).</summary>
    public bool Happy => happy_;

    /// <summary>
    /// The index of the last image given to AddImage, whether it succeeded or not; -1 if no document was started
    /// (renderer.h: imagenum).
    /// </summary>
    public int ImageNum => imagenum_;

    /// <summary>Starts a new document with the given title (renderer.cpp: TessResultRenderer::BeginDocument).</summary>
    /// <param name="title">The title, UTF-8 text.</param>
    /// <returns>True on success for all renderers of the list.</returns>
    public bool BeginDocument(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        if (!happy_)
        {
            return false;
        }
        title_ = title;
        imagenum_ = -1;
        bool ok = BeginDocumentHandler();
        if (next_ != null)
        {
            ok = next_.BeginDocument(title) && ok;
        }
        return ok;
    }

    /// <summary>
    /// Adds the recognized text of the image of the API to the document (renderer.cpp: TessResultRenderer::AddImage).
    /// Call BeginDocument first.
    /// </summary>
    /// <param name="api">The API object that has the image; it recognizes the image if that was not done.</param>
    /// <returns>True on success for all renderers of the list.</returns>
    public bool AddImage(TessBaseApi api)
    {
        ArgumentNullException.ThrowIfNull(api);
        if (!happy_)
        {
            return false;
        }
        ++imagenum_;
        bool ok = AddImageHandler(api);
        if (next_ != null)
        {
            ok = next_.AddImage(api) && ok;
        }
        return ok;
    }

    /// <summary>Finishes the document (renderer.cpp: TessResultRenderer::EndDocument).</summary>
    /// <returns>True on success for all renderers of the list.</returns>
    public bool EndDocument()
    {
        if (!happy_)
        {
            return false;
        }
        bool ok = EndDocumentHandler();
        if (next_ != null)
        {
            ok = next_.EndDocument() && ok;
        }
        return ok;
    }

    /// <summary>The output as bytes, for a renderer that writes to memory.</summary>
    /// <returns>The bytes written so far, or null for a renderer that writes to a file or a stream.</returns>
    public byte[]? GetOutputBytes()
    {
        return memory_?.ToArray();
    }

    /// <summary>The output as text, for a renderer that writes to memory.</summary>
    /// <returns>The UTF-8 text written so far, or null for a renderer that writes to a file or a stream.</returns>
    public string? GetOutput()
    {
        byte[]? bytes = GetOutputBytes();
        return bytes == null ? null : Encoding.UTF8.GetString(bytes);
    }

    /// <summary>Hook for the handling in BeginDocument (renderer.cpp: TessResultRenderer::BeginDocumentHandler).</summary>
    /// <returns>True on success.</returns>
    protected virtual bool BeginDocumentHandler()
    {
        return happy_;
    }

    /// <summary>Renders the results of the API into the output (renderer.h: AddImageHandler).</summary>
    /// <param name="api">The API object.</param>
    /// <returns>True on success.</returns>
    protected abstract bool AddImageHandler(TessBaseApi api);

    /// <summary>Hook for the handling in EndDocument (renderer.cpp: TessResultRenderer::EndDocumentHandler).</summary>
    /// <returns>True on success.</returns>
    protected virtual bool EndDocumentHandler()
    {
        return happy_;
    }

    /// <summary>Appends text, encoded as UTF-8, to the output (renderer.cpp: TessResultRenderer::AppendString).</summary>
    /// <param name="s">The text; null does nothing.</param>
    protected void AppendString(string? s)
    {
        if (s == null)
        {
            return;
        }
        byte[] data = Encoding.UTF8.GetBytes(s);
        AppendData(data, data.Length);
    }

    /// <summary>Appends bytes to the output (renderer.cpp: TessResultRenderer::AppendData).</summary>
    /// <param name="s">The bytes.</param>
    /// <param name="len">The number of bytes to append.</param>
    protected void AppendData(byte[] s, int len)
    {
        ArgumentNullException.ThrowIfNull(s);
        try
        {
            if (fout_ == null)
            {
                happy_ = false;
                return;
            }
            fout_.Write(s, 0, len);
            fout_.Flush();
        }
        catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is NotSupportedException)
        {
            happy_ = false;
        }
    }

    /// <summary>Closes the output and disposes the next renderer (renderer.cpp: TessResultRenderer::~TessResultRenderer).</summary>
    public void Dispose()
    {
        if (fout_ != null)
        {
            if (ownsStream_)
            {
                fout_.Dispose();
            }
            fout_ = null;
        }
        next_?.Dispose();
        next_ = null;
    }
}

/// <summary>Renders the results as UTF-8 text (renderer.h: TessTextRenderer).</summary>
public sealed class TessTextRenderer : TessResultRenderer
{
    /// <summary>Writes to the file outputbase + ".txt", or to standard output for "-" and "stdout".</summary>
    /// <param name="outputbase">The name of the output file without the extension.</param>
    public TessTextRenderer(string outputbase)
        : base(outputbase, "txt")
    {
    }

    /// <summary>Writes to a stream.</summary>
    /// <param name="output">The stream.</param>
    /// <param name="leaveOpen">If true, Dispose does not close the stream.</param>
    public TessTextRenderer(Stream output, bool leaveOpen = false)
        : base(output, "txt", leaveOpen)
    {
    }

    /// <summary>Writes to a buffer in memory (GetOutput).</summary>
    public TessTextRenderer()
        : base("txt")
    {
    }

    /// <inheritdoc />
    protected override bool AddImageHandler(TessBaseApi api)
    {
        // renderer.cpp: TessTextRenderer::AddImageHandler.
        byte[]? utf8 = api.GetUTF8TextBytes();
        if (utf8 == null)
        {
            return false;
        }

        string? pageSeparator = api.GetStringVariable("page_separator");
        if (!string.IsNullOrEmpty(pageSeparator) && ImageNum > 0)
        {
            AppendString(pageSeparator);
        }

        AppendData(utf8, utf8.Length);

        return true;
    }
}

/// <summary>Renders the results as TSV text (renderer.h: TessTsvRenderer).</summary>
public sealed class TessTsvRenderer : TessResultRenderer
{
    // renderer.h: font_info_ (whether to print font information). Not used, as in upstream.
    private readonly bool font_info_;

    /// <summary>Writes to the file outputbase + ".tsv", or to standard output for "-" and "stdout".</summary>
    /// <param name="outputbase">The name of the output file without the extension.</param>
    /// <param name="fontInfo">Whether to print font information (no effect, as in upstream).</param>
    public TessTsvRenderer(string outputbase, bool fontInfo = false)
        : base(outputbase, "tsv")
    {
        font_info_ = fontInfo;
    }

    /// <summary>Writes to a stream.</summary>
    /// <param name="output">The stream.</param>
    /// <param name="leaveOpen">If true, Dispose does not close the stream.</param>
    /// <param name="fontInfo">Whether to print font information (no effect, as in upstream).</param>
    public TessTsvRenderer(Stream output, bool leaveOpen = false, bool fontInfo = false)
        : base(output, "tsv", leaveOpen)
    {
        font_info_ = fontInfo;
    }

    /// <summary>Writes to a buffer in memory (GetOutput).</summary>
    public TessTsvRenderer()
        : base("tsv")
    {
        font_info_ = false;
    }

    /// <summary>Whether font information was asked for.</summary>
    public bool FontInfo => font_info_;

    /// <inheritdoc />
    protected override bool BeginDocumentHandler()
    {
        // renderer.cpp: TessTsvRenderer::BeginDocumentHandler. Output TSV column headings.
        AppendString("level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n");
        return true;
    }

    /// <inheritdoc />
    protected override bool EndDocumentHandler()
    {
        // renderer.cpp: TessTsvRenderer::EndDocumentHandler.
        return true;
    }

    /// <inheritdoc />
    protected override bool AddImageHandler(TessBaseApi api)
    {
        // renderer.cpp: TessTsvRenderer::AddImageHandler.
        byte[]? tsv = api.GetTSVTextBytes(ImageNum);
        if (tsv == null)
        {
            return false;
        }

        AppendData(tsv, tsv.Length);

        return true;
    }
}
