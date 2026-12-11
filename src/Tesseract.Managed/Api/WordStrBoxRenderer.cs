// Port of Tesseract 5.5.5 src/api/wordstrboxrenderer.cpp: TessBaseAPI::GetWordStrBoxText and TessWordStrBoxRenderer.
//
// Not ported, and why:
// - TessWordStrBoxRenderer's FILE output is represented by TessResultRenderer's Stream and memory output.

using System;
using System.IO;
using System.Text;
using Tesseract.CCMain;

namespace Tesseract;

/// <summary>WordStr box text from the recognized page (wordstrboxrenderer.cpp: TessBaseAPI::GetWordStrBoxText).</summary>
public sealed partial class TessBaseApi
{
    /// <summary>Gets WordStr box text as UTF-8 bytes (wordstrboxrenderer.cpp: TessBaseAPI::GetWordStrBoxText).</summary>
    /// <param name="pageNumber">The zero-based page number in the box output.</param>
    /// <returns>The WordStr box text, or null if recognition fails.</returns>
    public byte[]? GetWordStrBoxTextBytes(int pageNumber = 0)
    {
        if (tesseract_ == null || ((page_res_ == null || !recognition_done_) && Recognize(null) < 0))
        {
            return null;
        }

        LTRResultIterator? resultIterator = GetLTRIterator();
        if (resultIterator == null)
        {
            return null;
        }
        var wordStr = new StringBuilder();
        int left = 0;
        int top = 0;
        int right = 0;
        int bottom = 0;
        bool firstLine = true;
        while (!resultIterator.Empty(PageIteratorLevel.RIL_BLOCK))
        {
            if (resultIterator.Empty(PageIteratorLevel.RIL_WORD))
            {
                resultIterator.Next(PageIteratorLevel.RIL_WORD);
                continue;
            }
            if (resultIterator.IsAtBeginningOf(PageIteratorLevel.RIL_TEXTLINE))
            {
                if (!firstLine)
                {
                    wordStr.Append("\n\t ").Append(ApiRendererText.N(right + 1))
                        .Append(' ').Append(ApiRendererText.N(OutputLength(image_height_) - bottom))
                        .Append(' ').Append(ApiRendererText.N(right + 5))
                        .Append(' ').Append(ApiRendererText.N(OutputLength(image_height_) - top))
                        .Append(' ').Append(ApiRendererText.N(pageNumber)).Append('\n');
                }
                else
                {
                    firstLine = false;
                }
                resultIterator.BoundingBox(PageIteratorLevel.RIL_TEXTLINE, out left, out top, out right, out bottom);
                wordStr.Append("WordStr ").Append(ApiRendererText.N(left))
                    .Append(' ').Append(ApiRendererText.N(OutputLength(image_height_) - bottom))
                    .Append(' ').Append(ApiRendererText.N(right))
                    .Append(' ').Append(ApiRendererText.N(OutputLength(image_height_) - top))
                    .Append(' ').Append(ApiRendererText.N(pageNumber)).Append(" #");
            }
            do
            {
                byte[]? word = resultIterator.GetUTF8Text(PageIteratorLevel.RIL_WORD);
                if (word != null)
                {
                    wordStr.Append(Encoding.UTF8.GetString(word));
                }
                wordStr.Append(' ');
                resultIterator.Next(PageIteratorLevel.RIL_WORD);
            } while (!resultIterator.Empty(PageIteratorLevel.RIL_BLOCK) &&
                     !resultIterator.IsAtBeginningOf(PageIteratorLevel.RIL_WORD));
        }
        if (!firstLine)
        {
            wordStr.Append("\n\t ").Append(ApiRendererText.N(right + 1))
                .Append(' ').Append(ApiRendererText.N(OutputLength(image_height_) - bottom))
                .Append(' ').Append(ApiRendererText.N(right + 5))
                .Append(' ').Append(ApiRendererText.N(OutputLength(image_height_) - top))
                .Append(' ').Append(ApiRendererText.N(pageNumber)).Append('\n');
        }
        return Encoding.UTF8.GetBytes(wordStr.ToString());
    }

    /// <summary>Gets WordStr box text (wordstrboxrenderer.cpp: TessBaseAPI::GetWordStrBoxText).</summary>
    /// <param name="pageNumber">The zero-based page number in the box output.</param>
    /// <returns>The WordStr box text, or null if recognition fails.</returns>
    public string? GetWordStrBoxText(int pageNumber = 0)
    {
        byte[]? text = GetWordStrBoxTextBytes(pageNumber);
        return text == null ? null : Encoding.UTF8.GetString(text);
    }
}

/// <summary>Renders the recognition result as a WordStr box file (wordstrboxrenderer.cpp: TessWordStrBoxRenderer).</summary>
public sealed class TessWordStrBoxRenderer : TessResultRenderer
{
    /// <summary>Writes to outputbase + ".box", or to standard output for "-" and "stdout".</summary>
    /// <param name="outputbase">The output file name without the extension.</param>
    public TessWordStrBoxRenderer(string outputbase)
        : base(outputbase, "box")
    {
    }

    /// <summary>Writes to a stream.</summary>
    /// <param name="output">The output stream.</param>
    /// <param name="leaveOpen">If true, disposal leaves the stream open.</param>
    public TessWordStrBoxRenderer(Stream output, bool leaveOpen = false)
        : base(output, "box", leaveOpen)
    {
    }

    /// <summary>Writes to an in-memory buffer returned by GetOutputBytes.</summary>
    public TessWordStrBoxRenderer()
        : base("box")
    {
    }

    // wordstrboxrenderer.cpp: TessWordStrBoxRenderer::AddImageHandler.
    /// <inheritdoc />
    protected override bool AddImageHandler(TessBaseApi api)
    {
        byte[]? text = api.GetWordStrBoxTextBytes(ImageNum);
        if (text == null)
        {
            return false;
        }
        AppendData(text, text.Length);
        return true;
    }
}
