// Port of Tesseract 5.5.5 src/api/lstmboxrenderer.cpp: TessBaseAPI::GetLSTMBoxText and TessLSTMBoxRenderer.
//
// Not ported, and why:
// - TessLSTMBoxRenderer's FILE output is represented by TessResultRenderer's Stream and memory output.

using System;
using System.IO;
using System.Text;
using Tesseract.CCMain;

namespace Tesseract;

/// <summary>LSTM training box text from the recognized page (lstmboxrenderer.cpp: TessBaseAPI::GetLSTMBoxText).</summary>
public sealed partial class TessBaseApi
{
    /// <summary>Gets LSTM box text as UTF-8 bytes (lstmboxrenderer.cpp: TessBaseAPI::GetLSTMBoxText).</summary>
    /// <param name="pageNumber">The zero-based page number in the box output.</param>
    /// <returns>The LSTM box text, or null if recognition fails.</returns>
    public byte[]? GetLSTMBoxTextBytes(int pageNumber = 0)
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
        var lstmBox = new StringBuilder();
        bool firstSymbol = true;
        int left = 0;
        int top = 0;
        int right = 0;
        int bottom = 0;
        while (!resultIterator.Empty(PageIteratorLevel.RIL_BLOCK))
        {
            if (resultIterator.Empty(PageIteratorLevel.RIL_SYMBOL))
            {
                resultIterator.Next(PageIteratorLevel.RIL_SYMBOL);
                continue;
            }
            if (!firstSymbol)
            {
                if (!resultIterator.IsAtBeginningOf(PageIteratorLevel.RIL_TEXTLINE))
                {
                    if (resultIterator.IsAtBeginningOf(PageIteratorLevel.RIL_WORD))
                    {
                        lstmBox.Append("  ").Append(ApiRendererText.N(left));
                        AddBoxToLstm(right, bottom, top, OutputLength(image_height_), pageNumber, lstmBox);
                        lstmBox.Append('\n');
                    }
                }
                else if (resultIterator.IsAtBeginningOf(PageIteratorLevel.RIL_TEXTLINE))
                {
                    lstmBox.Append("\t ").Append(ApiRendererText.N(left));
                    AddBoxToLstm(right, bottom, top, OutputLength(image_height_), pageNumber, lstmBox);
                    lstmBox.Append('\n');
                }
            }
            firstSymbol = false;
            resultIterator.BoundingBox(PageIteratorLevel.RIL_TEXTLINE, out left, out top, out right, out bottom);
            do
            {
                byte[]? symbol = resultIterator.GetUTF8Text(PageIteratorLevel.RIL_SYMBOL);
                if (symbol != null)
                {
                    lstmBox.Append(Encoding.UTF8.GetString(symbol));
                }
                resultIterator.Next(PageIteratorLevel.RIL_SYMBOL);
            } while (!resultIterator.Empty(PageIteratorLevel.RIL_BLOCK) &&
                     !resultIterator.IsAtBeginningOf(PageIteratorLevel.RIL_SYMBOL));
            lstmBox.Append(' ').Append(ApiRendererText.N(left));
            AddBoxToLstm(right, bottom, top, OutputLength(image_height_), pageNumber, lstmBox);
            lstmBox.Append('\n');
        }
        if (!firstSymbol)
        {
            lstmBox.Append("\t ").Append(ApiRendererText.N(left));
            AddBoxToLstm(right, bottom, top, OutputLength(image_height_), pageNumber, lstmBox);
            lstmBox.Append('\n');
        }
        return Encoding.UTF8.GetBytes(lstmBox.ToString());
    }

    /// <summary>Gets LSTM box text (lstmboxrenderer.cpp: TessBaseAPI::GetLSTMBoxText).</summary>
    /// <param name="pageNumber">The zero-based page number in the box output.</param>
    /// <returns>The LSTM box text, or null if recognition fails.</returns>
    public string? GetLSTMBoxText(int pageNumber = 0)
    {
        byte[]? text = GetLSTMBoxTextBytes(pageNumber);
        return text == null ? null : Encoding.UTF8.GetString(text);
    }

    // lstmboxrenderer.cpp: AddBoxToLSTM. Appends the remaining LSTM box coordinates.
    private static void AddBoxToLstm(int right, int bottom, int top, int imageHeight, int pageNumber, StringBuilder text)
    {
        text.Append(' ').Append(ApiRendererText.N(imageHeight - bottom))
            .Append(' ').Append(ApiRendererText.N(right + 5))
            .Append(' ').Append(ApiRendererText.N(imageHeight - top))
            .Append(' ').Append(ApiRendererText.N(pageNumber));
    }
}

/// <summary>Renders the recognition result as an LSTM training box file (lstmboxrenderer.cpp: TessLSTMBoxRenderer).</summary>
public sealed class TessLSTMBoxRenderer : TessResultRenderer
{
    /// <summary>Writes to outputbase + ".box", or to standard output for "-" and "stdout".</summary>
    /// <param name="outputbase">The output file name without the extension.</param>
    public TessLSTMBoxRenderer(string outputbase)
        : base(outputbase, "box")
    {
    }

    /// <summary>Writes to a stream.</summary>
    /// <param name="output">The output stream.</param>
    /// <param name="leaveOpen">If true, disposal leaves the stream open.</param>
    public TessLSTMBoxRenderer(Stream output, bool leaveOpen = false)
        : base(output, "box", leaveOpen)
    {
    }

    /// <summary>Writes to an in-memory buffer returned by GetOutputBytes.</summary>
    public TessLSTMBoxRenderer()
        : base("box")
    {
    }

    // lstmboxrenderer.cpp: TessLSTMBoxRenderer::AddImageHandler.
    /// <inheritdoc />
    protected override bool AddImageHandler(TessBaseApi api)
    {
        byte[]? text = api.GetLSTMBoxTextBytes(ImageNum);
        if (text == null)
        {
            return false;
        }
        AppendData(text, text.Length);
        return true;
    }
}
