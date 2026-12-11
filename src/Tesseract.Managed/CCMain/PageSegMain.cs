// Port of Tesseract 5.5.5 src/ccmain/pagesegmain.cpp: Tesseract::SegmentPage (the dispatch on the page
// segmentation mode and the single block that the non-auto modes use), RemoveEnclosingCircle,
// Tesseract::AutoPageSeg, Tesseract::SetupPageSegAndDetectOrientation (M4.12), and the page layout
// members of the Tesseract class that they read and write. The rest of the Tesseract class is
// ported by the tasks that need it (M2.10 and later); this file is the partial class that those
// tasks extend.
//
// Not ported, and why:
// - The orientation and script detection code of SetupPageSegAndDetectOrientation and
//   AddAllScriptsConverted (os_detect_blobs, the osd_tess scripts, the weak margin handling). They are
//   inside #ifndef DISABLED_LEGACY_ENGINE upstream, so the LSTM build has no OSD classifier: with
//   PSM_AUTO_OSD, PSM_OSD_ONLY and PSM_SPARSE_TEXT_OSD the same layout analysis as PSM_AUTO / PSM_SPARSE_TEXT runs
//   with osd_orientation 0 (PSM_OSD_ONLY returns from SegmentPage right after AutoPageSeg, without
//   TextordPage). The osd_tess and osr arguments are kept in the signatures and are not read.
//   The equation detector calls of AutoPageSeg and SetupPageSegAndDetectOrientation (equ_detect_) are in the
//   same #ifndef. ColumnFinder.SetEquationDetect is ported for the null path.
// - The debug images (tessedit_dump_pageseg_images, pixa_debug_) and the textord_tabfind_show_vlines flag of
//   LineFinder::FindAndRemoveLines.
// - read_unlv_file (ccstruct/blread.cpp): UNLV zone files are not ported.
//   SegmentPage keeps the file test of upstream and throws NotImplementedException
//   when a zone file exists next to the input; without one it behaves as upstream does.
// - The OSResults argument of SegmentPage (osdetect.cpp is not part of the LSTM-only build).
//
// Notes on fidelity:
// - Upstream Tesseract derives from Wordrec, Classify, CCStruct and CCUtil; the port has one class.
//   Only the members SegmentPage touches are here.
// - tessedit_pageseg_mode, enable_noise_removal, pageseg_devanagari_split_strategy and
//   textord_use_cjk_fp_model are member parameters of Tesseract; they are created by LstmParams
//   and found by name.
// - pix_binary_ is an Image that SegmentPage may replace (PSM_CIRCLE_WORD).

using System;
using System.IO;
using Leptonica;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using Tesseract.Textord;
using BLOBNBOX_CLIST = Tesseract.CCUtil.ConsList<Tesseract.CCStruct.BLOBNBOX>;
using BLOBNBOX_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>;
using BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>.Iterator;
using BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>;
using CCStructBase = Tesseract.CCStruct.CCStruct;
using Image = Tesseract.CCStruct.Image;
using TextordClass = Tesseract.Textord.Textord;
using TabVector_LIST = Tesseract.CCUtil.ConsList<Tesseract.Textord.TabVector>;
using TO_BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>.Iterator;
using TO_BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>;

namespace Tesseract.CCMain;

/// <summary>The engine class (ccmain/tesseractclass.h: Tesseract), as far as page segmentation needs it.</summary>
internal sealed partial class Tesseract
{
    // pagesegmain.cpp: kMaxCircleErosions. Max erosions to perform in removing an enclosing circle.
    private const int kMaxCircleErosions = 8;

    // tesseractclass.h: ShiroRekhaSplitter::NO_SPLIT.
    private const int NO_SPLIT = 0;

    private readonly CCStructBase ccstruct_;

    // The member parameters SegmentPage reads.
    internal readonly IntParam tessedit_pageseg_mode;
    internal readonly BoolParam enable_noise_removal;
    internal readonly IntParam pageseg_devanagari_split_strategy;
    internal readonly BoolParam textord_use_cjk_fp_model;

    // The member parameters AutoPageSeg and SetupPageSegAndDetectOrientation read (tesseractclass.cpp).
    internal readonly BoolParam pageseg_apply_music_mask;
    internal readonly BoolParam textord_tabfind_force_vertical_text;
    internal readonly BoolParam textord_tabfind_vertical_text;
    internal readonly DoubleParam textord_tabfind_vertical_text_ratio;
    internal readonly DoubleParam textord_tabfind_aligned_gap_fraction;

    // publictypes.h: kMinCredibleResolution, kMaxCredibleResolution and kResolutionEstimationFactor. The
    // minimum and maximum credible resolutions, and the factor of the line size that estimates the
    // resolution.
    private const int kMinCredibleResolution = 70;
    private const int kMaxCredibleResolution = 2400;
    private const int kResolutionEstimationFactor = 10;

    // tesseractclass.h: Tesseract::pix_binary_, pix_thresholds_, pix_grey_.
    internal Image? pix_binary_;
    internal Image? pix_thresholds_;
    internal Image? pix_grey_;

    // tesseractclass.h: Tesseract::deskew_, reskew_ and gradient_.
    internal FCOORD deskew_ = new FCOORD(1.0f, 0.0f);
    internal FCOORD reskew_ = new FCOORD(1.0f, 0.0f);
    internal float gradient_;

    // tesseractclass.h: Tesseract::right_to_left_. True if the primary language uses
    // right_to_left reading order.
    private bool right_to_left_;

    // tesseractclass.h: Tesseract::textord_.
    internal readonly TextordClass textord_;

    // The constructor of the class is in TesseractClass.cs (tesseractclass.cpp: Tesseract::Tesseract).

    // tesseractclass.h: Tesseract::right_to_left.
    internal bool right_to_left()
    {
        return right_to_left_;
    }

    // tesseractclass.h: Tesseract::set_right_to_left (the member is set when the language is loaded).
    internal void set_right_to_left(bool value)
    {
        right_to_left_ = value;
    }

    // pagesegmain.cpp: RemoveEnclosingCircle.
    // Helper to remove an enclosing circle from an image.
    // If there isn't one, then the image will most likely get badly mangled.
    // The returned pix must be pixDestroyed after use. nullptr may be returned
    // if the image doesn't meet the trivial conditions that it uses to determine
    // success.
    internal static Image? RemoveEnclosingCircle(Image pixs)
    {
        Pix src = pixs.Pix!;
        Pix pixsi = Pix.Invert(null!, src);
        Pix pixc = Pix.CreateTemplate(src);
        pixc.SetOrClearBorder(1, 1, 1, 1, L.PIX_SET);
        Pix.SeedfillBinary(pixc, pixc, pixsi, 4);
        Pix.Invert(pixc, pixc);
        Pix pixt = Pix.And(null!, src, pixc);
        int max_count = pixt.CountConnComp(8);
        // The count has to go up before we start looking for the minimum.
        int min_count = int.MaxValue;
        Image? pixout = null;
        for (int i = 1; i < kMaxCircleErosions; i++)
        {
            Pix.ErodeBrick(pixc, pixc, 3, 3);
            pixt = Pix.And(null!, src, pixc);
            int count = pixt.CountConnComp(8);
            if (i == 1 || count > max_count)
            {
                max_count = count;
                min_count = count;
            }
            else if (count < min_count)
            {
                min_count = count;
                pixout = new Image(Pix.Copy(null!, pixt)); // Save the best.
            }
            else
            {
                break; // We have passed by the best.
            }
        }
        return pixout;
    }

    // pagesegmain.cpp: Tesseract::SegmentPage.
    // Segment the page according to the current value of tessedit_pageseg_mode.
    // pix_binary_ is used as the source image and should not be nullptr.
    // On return the blocks list owns all the constructed page layout.
    internal int SegmentPage(string? input_file, BLOCK_LIST blocks, Tesseract? osd_tess, object? osr)
    {
        if (pix_binary_?.Pix == null)
        {
            throw new TessErrorException("Tesseract.SegmentPage: ASSERT_HOST(pix_binary_ != nullptr) failed.");
        }
        int width = pix_binary_.Pix.Width;
        int height = pix_binary_.Pix.Height;
        // Get page segmentation mode.
        PageSegMode pageseg_mode = (PageSegMode)tessedit_pageseg_mode.Value;
        // If a UNLV zone file can be found, use that instead of segmentation.
        if (!PageSegModes.PSM_COL_FIND_ENABLED(pageseg_mode) && input_file != null && input_file.Length > 0)
        {
            string name = input_file;
            int lastdot = name.LastIndexOf('.');
            if (lastdot >= 0)
            {
                name = name.Substring(0, lastdot);
            }
            // read_unlv_file(name, width, height, blocks): ccstruct/blread.cpp is not ported.
            // Without a zone file it reads nothing, which is what is kept here.
            if (File.Exists(name + ".uzn"))
            {
                throw new NotImplementedException("read_unlv_file (ccstruct/blread.cpp): UNLV zone files are not ported");
            }
        }
        if (blocks.Empty())
        {
            // No UNLV file present. Work according to the PageSegMode.
            // First make a single block covering the whole image.
            BLOCK_IT block_it = new BLOCK_IT(blocks);
            BLOCK block = new BLOCK("", true, 0, 0, 0, 0, (short)width, (short)height);
            block.set_right_to_left(right_to_left());
            block_it.AddToEnd(block);
        }
        else
        {
            // UNLV file present. Use PSM_SINGLE_BLOCK.
            pageseg_mode = PageSegMode.PSM_SINGLE_BLOCK;
        }
        // The diacritic_blobs holds noise blobs that may be diacritics. They
        // are separated out on areas of the image that seem noisy and short-circuit
        // the layout process, going straight from the initial partition creation
        // right through to after word segmentation, where they are added to the
        // rej_cblobs list of the most appropriate word. From there classification
        // will determine whether they are used.
        BLOBNBOX_LIST diacritic_blobs = new BLOBNBOX_LIST();
        int auto_page_seg_ret_val = 0;
        TO_BLOCK_LIST to_blocks = new TO_BLOCK_LIST();
        if (PageSegModes.PSM_OSD_ENABLED(pageseg_mode) || PageSegModes.PSM_BLOCK_FIND_ENABLED(pageseg_mode) ||
            PageSegModes.PSM_SPARSE(pageseg_mode))
        {
            auto_page_seg_ret_val = AutoPageSeg(pageseg_mode, blocks, to_blocks,
                                                enable_noise_removal.Value ? diacritic_blobs : null, osd_tess, osr);
            if (pageseg_mode == PageSegMode.PSM_OSD_ONLY)
            {
                return auto_page_seg_ret_val;
            }
            // To create blobs from the image region bounds uncomment this line:
            //  to_blocks.clear();  // Uncomment to go back to the old mode.
        }
        else
        {
            deskew_ = new FCOORD(1.0f, 0.0f);
            reskew_ = new FCOORD(1.0f, 0.0f);
            if (pageseg_mode == PageSegMode.PSM_CIRCLE_WORD)
            {
                Image? pixcleaned = RemoveEnclosingCircle(pix_binary_);
                if (pixcleaned != null)
                {
                    pix_binary_.Destroy();
                    pix_binary_ = pixcleaned;
                }
            }
        }

        if (auto_page_seg_ret_val < 0)
        {
            return -1;
        }

        if (blocks.Empty())
        {
            return 0; // AutoPageSeg found an empty page.
        }
        bool splitting = pageseg_devanagari_split_strategy != NO_SPLIT;
        bool cjk_mode = textord_use_cjk_fp_model;

        textord_.TextordPage(pageseg_mode, reskew_, width, height, pix_binary_, pix_thresholds_,
                             pix_grey_, splitting || cjk_mode, diacritic_blobs, blocks, to_blocks,
                             ref gradient_);
        return auto_page_seg_ret_val;
    }

    // pagesegmain.cpp: Tesseract::AutoPageSeg.
    // Auto page segmentation. Divide the page image into blocks of uniform text linespacing and images.
    //
    // Resolution (in ppi) is derived from the input image.
    //
    // The output goes in the blocks list with corresponding TO_BLOCKs in the to_blocks list.
    //
    // If !PSM_COL_FIND_ENABLED(pageseg_mode), then no attempt is made to divide the image into columns,
    // but multiple blocks are still made if the text is of non-uniform linespacing.
    //
    // If diacritic_blobs is non-null, then diacritics/noise blobs, that would confuse layout analysis by
    // causing textline overlap, are placed there, with the expectation that they will be reassigned to
    // words later and noise/diacriticness determined via classification.
    //
    // If osd (orientation and script detection) is true then that is performed as well. If only_osd is
    // true, then only orientation and script detection is performed. If osd is desired, (osd or only_osd)
    // then osr_tess must be another Tesseract that was initialized especially for osd, and the results
    // will be output into osr (orientation and script result).
    internal int AutoPageSeg(PageSegMode pageseg_mode, BLOCK_LIST blocks, TO_BLOCK_LIST to_blocks,
                             BLOBNBOX_LIST? diacritic_blobs, Tesseract? osd_tess, object? osr)
    {
        Image? musicmask_pix;
        // The blocks made by the ColumnFinder. Moved to blocks before return.
        BLOCK_LIST found_blocks = new BLOCK_LIST();
        TO_BLOCK_LIST temp_blocks = new TO_BLOCK_LIST();

        ColumnFinder? finder = SetupPageSegAndDetectOrientation(
            pageseg_mode, blocks, osd_tess, osr, temp_blocks, out Image photomask_pix,
            pageseg_apply_music_mask.Value, out musicmask_pix);
        int result = 0;
        if (finder != null)
        {
            TO_BLOCK_IT to_block_it = new TO_BLOCK_IT(temp_blocks);
            TO_BLOCK to_block = to_block_it.Data();
            if (musicmask_pix != null)
            {
                // TODO(rays) pass the musicmask_pix into FindBlocks and mark music
                // blocks separately. For now combine with photomask_pix.
                Pix.Or(photomask_pix.Pix!, photomask_pix.Pix!, musicmask_pix.Pix!);
            }
            result = finder.FindBlocks(pageseg_mode, to_block, photomask_pix, pix_thresholds_, pix_grey_,
                                       found_blocks, diacritic_blobs, to_blocks);
            if (result >= 0)
            {
                finder.GetDeskewVectors(out deskew_, out reskew_);
            }
        }
        photomask_pix.Destroy();
        musicmask_pix?.Destroy();
        if (result < 0)
        {
            return result;
        }

        blocks.Clear();
        BLOCK_IT block_it = new BLOCK_IT(blocks);
        // Move the found blocks to the input/output blocks.
        block_it.AddListAfter(found_blocks);
        return result;
    }

    // pagesegmain.cpp: Tesseract::SetupPageSegAndDetectOrientation.
    // Sets up auto page segmentation, determines the orientation, and corrects it.
    // Somewhat arbitrary chunk of functionality, factored out of AutoPageSeg to facilitate testing.
    // photo_mask_pix is filled on return with the leptonica photo mask. to_blocks is an empty list that
    // will be filled with (usually a single) block that is used during layout analysis. This ugly API is
    // required because of the possibility of a unlv zone file.
    // TODO(rays) clean this up.
    // See AutoPageSeg for other arguments. music_mask_pix is the music mask found when apply_music_mask is
    // true (upstream passes a pointer to it, or nullptr, in its place).
    internal ColumnFinder? SetupPageSegAndDetectOrientation(PageSegMode pageseg_mode, BLOCK_LIST blocks,
                                                           Tesseract? osd_tess, object? osr,
                                                           TO_BLOCK_LIST to_blocks, out Image photo_mask_pix,
                                                           bool apply_music_mask, out Image? music_mask_pix)
    {
        int vertical_x = 0;
        int vertical_y = 1;
        TabVector_LIST v_lines = new TabVector_LIST();
        TabVector_LIST h_lines = new TabVector_LIST();

        if (pix_binary_ == null)
        {
            throw new TessErrorException("Tesseract.SetupPageSegAndDetectOrientation: ASSERT_HOST(pix_binary_ != nullptr) failed.");
        }
        // Leptonica is used to find the rule/separator lines in the input. The font style pass needs the
        // removed lines, because a long underline is one of them.
        Image? pix_with_lines = lstm_font_attributes.Value ? pix_binary_.Copy() : null;
        LineFinder.FindAndRemoveLines(Params.GlobalParams, source_resolution_, apply_music_mask, pix_binary_,
                                      out vertical_x, out vertical_y, out music_mask_pix, v_lines, h_lines);
        pix_removed_lines_?.Destroy();
        if (pix_with_lines != null)
        {
            Pix.Subtract(pix_with_lines.Pix!, pix_with_lines.Pix!, pix_binary_.Pix!);
            pix_removed_lines_ = pix_with_lines;
        }
        // Leptonica is used to find a mask of the photo regions in the input.
        photo_mask_pix = ImageFind.FindImages(pix_binary_);
        if (!PageSegModes.PSM_COL_FIND_ENABLED(pageseg_mode))
        {
            v_lines.DeepClear();
        }

        // The rest of the algorithm uses the usual connected components.
        textord_.find_components(pix_binary_, blocks, to_blocks);

        TO_BLOCK_IT to_block_it = new TO_BLOCK_IT(to_blocks);
        // There must be exactly one input block.
        // TODO(rays) handle new textline finding with a UNLV zone file.
        if (!to_blocks.Singleton())
        {
            throw new TessErrorException("Tesseract.SetupPageSegAndDetectOrientation: ASSERT_HOST(to_blocks->singleton()) failed.");
        }
        TO_BLOCK to_block = to_block_it.Data();
        TBOX blkbox = to_block.block!.pdblk.bounding_box();
        ColumnFinder? finder = null;
        int estimated_resolution = source_resolution_;
        if (source_resolution_ == kMinCredibleResolution)
        {
            // Try to estimate resolution from typical body text size.
            int res = Helpers.IntCastRounded(to_block.line_size * kResolutionEstimationFactor);
            if (res > estimated_resolution && res < kMaxCredibleResolution)
            {
                estimated_resolution = res;
                TessLog.TPrintf("Estimating resolution as " +
                                estimated_resolution.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n");
            }
        }

        if (to_block.line_size >= 2)
        {
            finder = new ColumnFinder((int)to_block.line_size, blkbox.botleft(), blkbox.topright(),
                                      estimated_resolution, textord_use_cjk_fp_model.Value,
                                      textord_tabfind_aligned_gap_fraction.Value, v_lines, h_lines, vertical_x,
                                      vertical_y, Params.GlobalParams);

            finder.SetupAndFilterNoise(pageseg_mode, photo_mask_pix, to_block);

            BLOBNBOX_CLIST osd_blobs = new BLOBNBOX_CLIST();
            // osd_orientation is the number of 90 degree rotations to make the characters upright. (See
            // tesseract/osdetect.h for precise definition.) We want the text lines horizontal, (vertical
            // text indicates vertical textlines) which may conflict (eg vertically written CJK).
            int osd_orientation = 0;
            bool vertical_text = textord_tabfind_force_vertical_text.Value ||
                                 pageseg_mode == PageSegMode.PSM_SINGLE_BLOCK_VERT_TEXT;
            if (!vertical_text && textord_tabfind_vertical_text.Value &&
                PageSegModes.PSM_ORIENTATION_ENABLED(pageseg_mode))
            {
                vertical_text = finder.IsVerticallyAlignedText(textord_tabfind_vertical_text_ratio.Value, to_block,
                                                               osd_blobs);
            }

            osd_blobs.ShallowClear();
            finder.CorrectOrientation(to_block, vertical_text, osd_orientation);
        }

        return finder;
    }
}
