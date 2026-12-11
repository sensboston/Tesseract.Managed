// Port of Tesseract 5.5.5 src/ccstruct/imagedata.h and src/ccstruct/imagedata.cpp
// (tag 5.5.5, commit 4292f689), the part that recognition uses (M1.8).
//
// Ported: ImageData::ImageData(), ImageData::ImageData(bool, Image), the accessors
// (imagefilename, page_number, image_data, language, transcription, boxes, box_texts,
// box_text, set_*), SetPix, GetPix, SetPixInternal, PreScale, MemoryUsed,
// AddBoxes(vector, vector, vector) and the kFeaturePadding and kImagePadding constants.
// The image is kept as in upstream's TESSERACT_IMAGEDATA_AS_PIX build (internal_pix_, GetPix
// returns it), not as PNG data that every GetPix decodes again (the default build). The two give
// the same pixels: the PNG round trip is lossless for the images recognition stores (8 bit grey,
// colormapped or 32 bit), and the only reader is PreScale, which scales into a new image. It
// saves a PNG encode and decode per text line. image_data() and MemoryUsed() encode on demand.
//
// The Image wrapper of ccstruct/image.h is not used here: Pix? stands for Image, and a null
// Pix is the nullptr Image.
//
// Not ported:
// - ImageData::Build, ImageData::AddBoxes(const char*), Serialize, DeSerialize,
//   SkipDeSerialize: reading box and truth files and the lstmf serialization are training
//   only.
// - Display: debug display (GRAPHICS_DISABLED).
// - CachingStrategy, DocumentData, ImageCache and the rest of imagedata.h: training data
//   sets.
using System;
using System.Collections.Generic;
using Leptonica;
using Tesseract.CCUtil;

namespace Tesseract.CCStruct;

/// <summary>imagedata.h: ImageData. Information on a single line image: the encoded image,
/// the optional character boxes and the transcription.</summary>
internal sealed class ImageData
{
    // imagedata.h: kFeaturePadding. Amount of padding to apply in output pixels in feature
    // mode.
    internal const int kFeaturePadding = 2;

    // imagedata.h: kImagePadding. Number of pixels to pad around text boxes.
    internal const int kImagePadding = 4;

    // imagedata.h: imagefilename_. File to read image from.
    private string imagefilename_ = string.Empty;

    // imagedata.h: page_number_. Page number if multi-page tif or -1.
    private int page_number_;

    // imagedata.h: internal_pix_ (TESSERACT_IMAGEDATA_AS_PIX).
    private Pix? internal_pix_;

    // imagedata.h: image_data_. PNG/PNM file data, made from internal_pix_ when asked for.
    private byte[]? image_data_;

    // imagedata.h: language_. Language code for image.
    private string language_ = string.Empty;

    // imagedata.h: transcription_. UTF-8 ground truth of image.
    private string transcription_ = string.Empty;

    // imagedata.h: boxes_. If non-empty boxes of the image.
    private readonly List<TBOX> boxes_ = new List<TBOX>();

    // imagedata.h: box_texts_. String for text in each box.
    private readonly List<string> box_texts_ = new List<string>();

    // imagedata.h: vertical_text_. Image has been rotated from vertical.
    private bool vertical_text_;

    // imagedata.cpp: ImageData::ImageData().
    internal ImageData()
    {
        page_number_ = -1;
        vertical_text_ = false;
    }

    // imagedata.cpp: ImageData::ImageData(bool vertical, Image pix). Takes ownership of the
    // pix and destroys it.
    internal ImageData(bool vertical, Pix? pix)
    {
        page_number_ = 0;
        vertical_text_ = vertical;
        SetPix(pix);
    }

    // imagedata.h: imagefilename().
    internal string imagefilename() => imagefilename_;

    // imagedata.h: set_imagefilename().
    internal void set_imagefilename(string name)
    {
        imagefilename_ = name;
    }

    // imagedata.h: page_number().
    internal int page_number() => page_number_;

    // imagedata.h: set_page_number().
    internal void set_page_number(int num)
    {
        page_number_ = num;
    }

    // imagedata.h: image_data().
    internal byte[] image_data() => image_data_ ??= EncodePix(internal_pix_);

    // imagedata.h: language().
    internal string language() => language_;

    // imagedata.h: set_language().
    internal void set_language(string lang)
    {
        language_ = lang;
    }

    // imagedata.h: transcription().
    internal string transcription() => transcription_;

    // imagedata.h: boxes().
    internal List<TBOX> boxes() => boxes_;

    // imagedata.h: box_texts().
    internal List<string> box_texts() => box_texts_;

    // imagedata.h: box_text().
    internal string box_text(int index) => box_texts_[index];

    // imagedata.h: vertical_text_, read access for the tests.
    internal bool VerticalText => vertical_text_;

    // imagedata.cpp: ImageData::SetPix. Saves the given Pix as a PNG-encoded string and
    // destroys it. In case of missing PNG support in Leptonica use PNM format, which
    // requires more memory.
    internal void SetPix(Pix? pix)
    {
        internal_pix_ = pix;
        image_data_ = null;
    }

    // imagedata.cpp: ImageData::GetPix. Returns the Pix image for *this.
    internal Pix? GetPix()
    {
        // TESSERACT_IMAGEDATA_AS_PIX with GRAPHICS_DISABLED: internal_pix_.clone(), the same image. The only
        // caller (PreScale) does not change it.
        return internal_pix_;
    }

    // imagedata.cpp: ImageData::PreScale. Gets anything and everything with a non-null
    // pointer, prescaled to a given target_height (if 0, then the original image height),
    // and aligned. Also returns the width and height of the scaled image. The return value
    // is the scaled Pix, and scale_factor is set to the scale factor that was applied to the
    // image to achieve the target_height. The boxes are returned only when the list is
    // given.
    internal Pix? PreScale(int target_height, int max_height, out float scale_factor, out int scaled_width,
                           out int scaled_height, List<TBOX>? boxes)
    {
        scale_factor = 0f;
        Pix? src_pix = GetPix();
        if (src_pix == null)
        {
            throw new TessErrorException("ASSERT_HOST(src_pix != nullptr) in ImageData::PreScale");
        }
        int input_width = src_pix.Width;
        int input_height = src_pix.Height;
        if (target_height == 0)
        {
            target_height = Math.Min(input_height, max_height);
        }
        float im_factor = (float)target_height / input_height;
        scaled_width = Helpers.IntCastRounded(im_factor * input_width);
        scaled_height = target_height;
        // Get the scaled image.
        // pixScale returns NULL when the scaled image cannot be made (for example an empty size).
        Pix? pix = LeptCompat.CallOrNull(() => src_pix.Scale(im_factor, im_factor));
        if (pix == null)
        {
            TessLog.TPrintf("Scaling pix of size " + input_width + ", " + input_height + " by factor " + im_factor +
                            " made null pix!!\n");
            return null;
        }
        scaled_width = pix.Width;
        scaled_height = pix.Height;
        if (boxes != null)
        {
            // Get the boxes.
            boxes.Clear();
            foreach (TBOX source in boxes_)
            {
                TBOX box = source;
                box.scale(im_factor);
                boxes.Add(box);
            }
            if (boxes.Count == 0)
            {
                // Make a single box for the whole image.
                TBOX box = new TBOX(0, 0, (short)(im_factor * input_width), (short)target_height);
                boxes.Add(box);
            }
        }
        scale_factor = im_factor;
        return pix;
    }

    // imagedata.cpp: ImageData::MemoryUsed.
    internal int MemoryUsed() => image_data().Length;

    // imagedata.cpp: ImageData::AddBoxes(boxes, texts, box_pages). Adds the supplied boxes
    // and transcriptions that correspond to the correct page number.
    internal void AddBoxes(List<TBOX> boxes, List<string> texts, List<int> box_pages)
    {
        // Copy the boxes and make the transcription.
        for (int i = 0; i < box_pages.Count; ++i)
        {
            if (page_number_ >= 0 && box_pages[i] != page_number_)
            {
                continue;
            }
            transcription_ += texts[i];
            boxes_.Add(boxes[i]);
            box_texts_.Add(texts[i]);
        }
    }

    // imagedata.cpp: ImageData::SetPixInternal. Saves the given Pix as a PNG-encoded string.
    private static byte[] EncodePix(Pix? pix)
    {
        SetPixInternal(pix, out byte[] data);
        return data;
    }

    private static void SetPixInternal(Pix? pix, out byte[] image_data)
    {
        byte[]? data = null;
        if (pix != null)
        {
            // pixWriteMem returns an error code for PNG; upstream then tries PNM.
            data = LeptCompat.CallOrNull(() => Pix.WriteMem(pix, L.IFF_PNG));
            if (data == null)
            {
                data = LeptCompat.CallOrNull(() => Pix.WriteMem(pix, L.IFF_PNM));
            }
        }
        if (data == null)
        {
            // Leptonica could not encode the image (e.g. pix is null): leave image_data
            // empty instead of copying garbage.
            image_data = Array.Empty<byte>();
            return;
        }
        image_data = data;
    }
}
