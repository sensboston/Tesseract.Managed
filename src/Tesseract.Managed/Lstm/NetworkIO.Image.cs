// Port of Tesseract 5.5.5 src/lstm/networkio.cpp: image input.
// Like upstream, FromPix expects 8-bit grey or 32-bit RGB with no colormap.
// Input::PreparePixInput performs depth conversion (including 1-bit) before this call.
using System;
using Leptonica;
using System.Runtime.InteropServices;
using Tesseract.CCUtil;
using static Tesseract.Lstm.FlexDimensions;

namespace Tesseract.Lstm;

internal sealed partial class NetworkIO
{
    // networkio.cpp: NetworkIO::FromPix.
    internal void FromPix(StaticShape shape, Pix pix, TRand randomizer)
    {
        FromPixes(shape, MemoryMarshal.CreateReadOnlySpan(ref pix, 1), randomizer);
    }

    // networkio.cpp: NetworkIO::FromPixes.
    internal void FromPixes(StaticShape shape, ReadOnlySpan<Pix> pixes, TRand randomizer)
    {
        Span<(int height, int width)> h_w_pairs = pixes.Length <= 128
            ? stackalloc (int, int)[pixes.Length] : new (int, int)[pixes.Length];
        for (int b = 0; b < pixes.Length; ++b)
        {
            h_w_pairs[b] = (shape.height != 0 ? shape.height : pixes[b].Height,
                shape.width != 0 ? shape.width : pixes[b].Width);
        }
        stride_map.SetStride(h_w_pairs);
        ResizeToMap(int_mode, stride_map, shape.depth);
        for (int b = 0; b < pixes.Length; ++b)
        {
            Pix pix = pixes[b];
            float black = 0f;
            float white = 255f;
            if (shape.depth != 3)
            {
                ComputeBlackWhite(pix, out black, out white);
            }
            float contrast = (white - black) / 2f;
            if (contrast <= 0f)
            {
                contrast = 1f;
            }
            if (shape.height == 1)
            {
                Copy1DGreyImage(b, pix, black, contrast, randomizer);
            }
            else
            {
                Copy2DImage(b, pix, black, contrast, randomizer);
            }
        }
    }

    // networkio.cpp: ComputeBlackWhite.
    private static void ComputeBlackWhite(Pix pix, out float black, out float white)
    {
        Span<int> mins = stackalloc int[256];
        Span<int> maxes = stackalloc int[256];
        mins.Clear();
        maxes.Clear();
        int min_count = 0;
        int max_count = 0;
        if (pix.Width >= 3)
        {
            int y = pix.Height / 2;
            int prev = GetDataByte(pix, y, 0);
            int curr = GetDataByte(pix, y, 1);
            for (int x = 1; x + 1 < pix.Width; ++x)
            {
                int next = GetDataByte(pix, y, x + 1);
                if ((curr < prev && curr <= next) || (curr <= prev && curr < next))
                {
                    ++mins[curr];
                    ++min_count;
                }
                if ((curr > prev && curr >= next) || (curr >= prev && curr > next))
                {
                    ++maxes[curr];
                    ++max_count;
                }
                prev = curr;
                curr = next;
            }
        }
        if (min_count == 0)
        {
            ++mins[0];
            min_count = 1;
        }
        if (max_count == 0)
        {
            ++maxes[255];
            max_count = 1;
        }
        black = (float)Ile(mins, min_count, 0.25);
        white = (float)Ile(maxes, max_count, 0.75);
    }

    // ccstruct/statistc.cpp: STATS::ile, fixed [0,255] histogram used by ComputeBlackWhite.
    private static double Ile(ReadOnlySpan<int> buckets, int total_count, double frac)
    {
        double target = Math.Clamp(frac * total_count, 1.0, total_count);
        int sum = 0;
        int index = 0;
        while (index <= 255 && sum < target)
        {
            sum += buckets[index++];
        }
        return index > 0 ? index - (sum - target) / (double)buckets[index - 1] : 0.0;
    }

    // ccstruct/image.h: Image::getDataByte, Leptonica's MSB-first word layout.
    private static int GetDataByte(Pix pix, int y, int x)
    {
        return (int)((pix.Data[y * pix.Wpl + (x >> 2)] >> (24 - (x & 3) * 8)) & 255);
    }

    // networkio.cpp: NetworkIO::Copy2DImage.
    internal void Copy2DImage(int batch, Pix pix, float black, float contrast, TRand randomizer)
    {
        int target_height = stride_map.Size(FD_HEIGHT);
        int target_width = stride_map.Size(FD_WIDTH);
        int width = Math.Min(pix.Width, target_width);
        int num_features = NumFeatures();
        var index = new StrideMap.Index(stride_map, batch);
        int t = index.t;
        for (int y = 0; y < target_height; ++y)
        {
            int x = 0;
            if (y < pix.Height)
            {
                for (; x < width; ++x, ++t)
                {
                    if (num_features == 3)
                    {
                        for (int c = 0; c < 3; ++c)
                        {
                            SetPixel(t, c, GetDataByte(pix, y, x * 4 + c), black, contrast);
                        }
                    }
                    else
                    {
                        SetPixel(t, 0, GetDataByte(pix, y, x), black, contrast);
                    }
                }
            }
            for (; x < target_width; ++x)
            {
                Randomize(t++, 0, num_features, randomizer);
            }
        }
    }

    // networkio.cpp: NetworkIO::Copy1DGreyImage.
    internal void Copy1DGreyImage(int batch, Pix pix, float black, float contrast, TRand randomizer)
    {
        Require(pix.Height == NumFeatures());
        int target_width = stride_map.Size(FD_WIDTH);
        int width = Math.Min(pix.Width, target_width);
        var index = new StrideMap.Index(stride_map, batch);
        int t = index.t;
        int x = 0;
        for (; x < width; ++x, ++t)
        {
            for (int y = 0; y < pix.Height; ++y)
            {
                SetPixel(t, y, GetDataByte(pix, y, x), black, contrast);
            }
        }
        for (; x < target_width; ++x)
        {
            Randomize(t++, 0, pix.Height, randomizer);
        }
    }

    // networkio.cpp: NetworkIO::SetPixel. This uses 128, unlike WriteTimeStep's 127.
    internal void SetPixel(int t, int feature, int pixel, float black, float contrast)
    {
        float float_pixel = (pixel - black) / contrast - 1f;
        if (int_mode)
        {
            i_[t][feature] = (sbyte)Math.Clamp(Helpers.IntCastRounded(128 * float_pixel), -127, 127);
        }
        else
        {
            f_[t][feature] = float_pixel;
        }
    }
}
