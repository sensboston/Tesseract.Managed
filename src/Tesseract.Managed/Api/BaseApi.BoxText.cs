// Port of TessBaseAPI::GetBoxText and TessBaseAPI::GetUNLVText from Tesseract 5.5.5 src/api/baseapi.cpp.
// The methods return managed byte arrays so the UTF-8 box output and Latin-1 UNLV output retain the
// encoding of their upstream char buffers.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Tesseract.CCMain;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

namespace Tesseract;

public sealed partial class TessBaseApi
{
    /// <summary>Mirrors TessBaseAPI::GetBoxText.</summary>
    public byte[]? GetBoxText(int pageNumber)
    {
        if (tesseract_ == null || (!recognition_done_ && Recognize() < 0))
        {
            return null;
        }
        LTRResultIterator? it = GetLTRIterator();
        if (it == null)
        {
            return null;
        }
        StringBuilder result = new StringBuilder();
        do
        {
            if (it.BoundingBox(PageIteratorLevel.RIL_SYMBOL, out int left, out int top, out int right,
                               out int bottom))
            {
                byte[]? text = it.GetUTF8Text(PageIteratorLevel.RIL_SYMBOL);
                if (text != null)
                {
                    for (int i = 0; i < text.Length; i++)
                    {
                        if (text[i] == (byte)' ')
                        {
                            text[i] = (byte)'~';
                        }
                    }
                    result.Append(Encoding.UTF8.GetString(text));
                    result.Append(' ');
                    result.Append(left.ToString(CultureInfo.InvariantCulture));
                    result.Append(' ');
                    result.Append((image_height_ - bottom).ToString(CultureInfo.InvariantCulture));
                    result.Append(' ');
                    result.Append(right.ToString(CultureInfo.InvariantCulture));
                    result.Append(' ');
                    result.Append((image_height_ - top).ToString(CultureInfo.InvariantCulture));
                    result.Append(' ');
                    result.Append(pageNumber.ToString(CultureInfo.InvariantCulture));
                    result.Append('\n');
                }
            }
        }
        while (it.Next(PageIteratorLevel.RIL_SYMBOL));
        return Encoding.UTF8.GetBytes(result.ToString());
    }

    /// <summary>Mirrors TessBaseAPI::GetUNLVText.</summary>
    public byte[]? GetUNLVText()
    {
        if (tesseract_ == null || (!recognition_done_ && Recognize() < 0))
        {
            return null;
        }
        bool tildeCrunchWritten = false;
        bool lastCharWasNewline = true;
        bool lastCharWasTilde = false;
        List<byte> result = new List<byte>();
        PAGE_RES_IT pageResIt = new PAGE_RES_IT(page_res_!);
        for (WERD_RES? word = pageResIt.restart_page(); word != null; word = pageResIt.forward())
        {
            WERD? inputWord = word.word;
            if (inputWord == null)
            {
                continue;
            }
            if (word.unlv_crunch_mode != CRUNCH_MODE.CR_NONE)
            {
                if (word.unlv_crunch_mode != CRUNCH_MODE.CR_DELETE &&
                    (!tildeCrunchWritten ||
                     (word.unlv_crunch_mode == CRUNCH_MODE.CR_KEEP_SPACE && inputWord.space() > 0 &&
                      !inputWord.flag(WERD_FLAGS.W_FUZZY_NON) && !inputWord.flag(WERD_FLAGS.W_FUZZY_SP))))
                {
                    if (!inputWord.flag(WERD_FLAGS.W_BOL) && inputWord.space() > 0 &&
                        !inputWord.flag(WERD_FLAGS.W_FUZZY_NON) && !inputWord.flag(WERD_FLAGS.W_FUZZY_SP))
                    {
                        result.Add((byte)' ');
                        lastCharWasTilde = false;
                    }
                    if (!lastCharWasTilde)
                    {
                        lastCharWasTilde = true;
                        result.Add((byte)'~');
                        tildeCrunchWritten = true;
                        lastCharWasNewline = false;
                    }
                }
            }
            else
            {
                tildeCrunchWritten = false;
                WERD_CHOICE? bestChoice = word.best_choice;
                if (bestChoice == null)
                {
                    continue;
                }
                byte[] wordText = bestChoice.unichar_string();
                byte[] lengths = bestChoice.unichar_lengths();
                int length = lengths.Length;
                int i = 0;
                int offset = 0;
                if (lastCharWasTilde && inputWord.space() == 0 && wordText.Length != 0 && wordText[0] == (byte)' ')
                {
                    offset = lengths[i++];
                }
                if (i < length && offset < wordText.Length && wordText[offset] != 0)
                {
                    if (!lastCharWasNewline)
                    {
                        result.Add((byte)' ');
                    }
                    else
                    {
                        lastCharWasNewline = false;
                    }
                    for (; i < length; offset += lengths[i++])
                    {
                        if (offset >= wordText.Length)
                        {
                            break;
                        }
                        if (wordText[offset] == (byte)' ' || wordText[offset] == (byte)'~')
                        {
                            result.Add((byte)'~');
                            lastCharWasTilde = true;
                        }
                        else
                        {
                            if (i < word.reject_map.length() && word.reject_map[(uint)i].rejected())
                            {
                                result.Add((byte)'^');
                            }
                            UNICHAR character = new UNICHAR(wordText.AsSpan(offset), lengths[i]);
                            int unicode = character.first_uni();
                            unicode = ToLatin1(unicode);
                            if (unicode <= 0xff)
                            {
                                result.Add((byte)unicode);
                                lastCharWasTilde = false;
                            }
                            else
                            {
                                result.Add((byte)'~');
                                lastCharWasTilde = true;
                            }
                        }
                    }
                }
            }
            if (inputWord.flag(WERD_FLAGS.W_EOL) && !lastCharWasNewline)
            {
                result.Add((byte)'\n');
                tildeCrunchWritten = false;
                lastCharWasNewline = true;
                lastCharWasTilde = false;
            }
        }
        result.Add((byte)'\n');
        return result.ToArray();
    }

    // baseapi.cpp: GetUNLVText kUniChs / kLatinChs conversion table.
    private static int ToLatin1(int unicode)
    {
        switch (unicode)
        {
            case 0x20ac:
                return 0x00a2;
            case 0x201c:
            case 0x201d:
                return 0x0022;
            case 0x2018:
            case 0x2019:
                return 0x0027;
            case 0x2022:
                return 0x00b7;
            case 0x2014:
                return 0x002d;
            default:
                return unicode;
        }
    }
}
