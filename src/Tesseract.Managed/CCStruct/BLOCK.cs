// Port of Tesseract 5.5.5 src/ccstruct/ocrblock.h and ocrblock.cpp: the page block (BLOCK) and the
// free functions of ocrblock.cpp.
//
// Not ported:
// - BLOCK::print: tprintf debug output.
// - PrintSegmentationStats: tprintf output only; its single caller (devanagari_processing.cpp) is
//   behind the devanagari split debug flag.
// - The destructor: the managed objects are collected.
// Everything else is ported, including ExtractBlobsFromSegmentation, which nothing in the
// recognition path calls.
//
// Notes on fidelity:
// - BLOCK_LIST is an ELIST (singly linked) upstream: IntrusiveForwardList here.
// - pdblk is a public member upstream (textord and ccmain read and write it): internal here, and
//   it is a reference that is created in the constructors; operator= copies it with
//   PDBLK.operator_assign like the C++ assignment (the side lists and the box, not hand_poly).
// - The 8 bit kerning is a sbyte and wraps like int8_t; the 16 bit fields are short.
// - render_mask(TBOX *mask_box) has no null case: the box is always returned (out parameter).
// - std::unique_ptr of the line segments in compute_row_margins is a plain local.
// - BLOCK::operator= keeps the quirks of upstream: it does not copy right_to_left_, pitch,
//   font_class, xheight, cell_over_xheight_, paras_, c_blobs, rej_blobs and median_size_, and it
//   empties the row list.

using Tesseract.CCUtil;
using C_BLOB_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>.Iterator;
using C_BLOB_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>;
using BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>.Iterator;
using BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>;
using ICOORDELT_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>.Iterator;
using ICOORDELT_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>;
using PARA_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.PARA>;
using ROW_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ROW>.Iterator;
using ROW_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ROW>;
using WERD_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.WERD>.Iterator;
using WERD_LIST = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.WERD>;

namespace Tesseract.CCStruct;

/// <summary>Page block: a PDBLK with its rows, paragraphs and blobs.</summary>
internal sealed class BLOCK : IntrusiveForwardList<BLOCK>.Link
{
    // ocrblock.cpp: ROW_SPACING (a macro local to BLOCK::compress).
    private const short ROW_SPACING = 5;

    internal PDBLK pdblk;                                     // Page Description Block

    private bool proportional = false;                        // proportional
    private bool right_to_left_ = false;                      // major script is right to left.
    private sbyte kerning = 0;                                // inter blob gap
    private short spacing = 0;                                // inter word gap
    private short pitch = 0;                                  // pitch of non-props
    private short font_class = 0;                             // correct font class
    private int xheight = 0;                                  // height of chars
    private float cell_over_xheight_ = 0.0f;                  // Ratio of cell height to xheight.
    private string filename = "";                             // name of block
    private readonly ROW_LIST rows = new ROW_LIST();          // rows in block
    private readonly PARA_LIST paras_ = new PARA_LIST();      // paragraphs of block
    private readonly C_BLOB_LIST c_blobs = new C_BLOB_LIST(); // before textord
    private readonly C_BLOB_LIST rej_blobs = new C_BLOB_LIST(); // duff stuff
    private FCOORD re_rotation_;                              // How to transform coords back to image.
    private FCOORD classify_rotation_;                        // Apply this before classifying.
    private FCOORD skew_;                                     // Direction of true horizontal.
    private ICOORD median_size_;                              // Median size of blobs.

    // ocrblock.h: BLOCK::BLOCK().
    internal BLOCK()
    {
        pdblk = new PDBLK();
        re_rotation_ = new FCOORD(1.0f, 0.0f);
        classify_rotation_ = new FCOORD(1.0f, 0.0f);
        skew_ = new FCOORD(1.0f, 0.0f);
    }

    // ocrblock.cpp: BLOCK::BLOCK(const char *name, bool prop, int16_t kern, int16_t space,
    //                            TDimension xmin, TDimension ymin, TDimension xmax, TDimension ymax).
    // Constructor for a simple rectangular block.
    internal BLOCK(string name,  // filename
                   bool prop,    // proportional
                   short kern,   // kerning
                   short space,  // spacing
                   short xmin,   // bottom left
                   short ymin,
                   short xmax,   // top right
                   short ymax)
    {
        pdblk = new PDBLK(xmin, ymin, xmax, ymax);
        filename = name;
        re_rotation_ = new FCOORD(1.0f, 0.0f);
        classify_rotation_ = new FCOORD(1.0f, 0.0f);
        skew_ = new FCOORD(1.0f, 0.0f);
        ICOORDELT_IT left_it = new ICOORDELT_IT(pdblk.leftside);
        ICOORDELT_IT right_it = new ICOORDELT_IT(pdblk.rightside);

        proportional = prop;
        kerning = unchecked((sbyte)kern);
        spacing = space;
        font_class = -1; // not assigned
        cell_over_xheight_ = 2.0f;
        pdblk.hand_poly = null;
        left_it.SetToList(pdblk.leftside);
        right_it.SetToList(pdblk.rightside);
        // make default box
        left_it.AddToEnd(new ICOORDELT(xmin, ymin));
        left_it.AddToEnd(new ICOORDELT(xmin, ymax));
        right_it.AddToEnd(new ICOORDELT(xmax, ymin));
        right_it.AddToEnd(new ICOORDELT(xmax, ymax));
    }

    // ocrblock.h: BLOCK::set_stats.
    // set space size etc.
    //   prop      proportional
    //   kern      inter char size
    //   space     inter word size
    //   ch_pitch  pitch if fixed
    internal void set_stats(bool prop, short kern, short space, short ch_pitch)
    {
        proportional = prop;
        kerning = unchecked((sbyte)kern);
        spacing = space;
        pitch = ch_pitch;
    }

    // ocrblock.h: BLOCK::set_xheight. Set char size.
    internal void set_xheight(int height)
    {
        xheight = height;
    }

    // ocrblock.h: BLOCK::set_font_class. Set font class.
    internal void set_font_class(short font)
    {
        font_class = font;
    }

    // ocrblock.h: BLOCK::prop. Return proportional.
    internal bool prop()
    {
        return proportional;
    }

    // ocrblock.h: BLOCK::right_to_left.
    internal bool right_to_left()
    {
        return right_to_left_;
    }

    // ocrblock.h: BLOCK::set_right_to_left.
    internal void set_right_to_left(bool value)
    {
        right_to_left_ = value;
    }

    // ocrblock.h: BLOCK::fixed_pitch. Return pitch.
    internal int fixed_pitch()
    {
        return pitch;
    }

    // ocrblock.h: BLOCK::kern. Return kerning.
    internal short kern()
    {
        return kerning;
    }

    // ocrblock.h: BLOCK::font. Return font class.
    internal short font()
    {
        return font_class;
    }

    // ocrblock.h: BLOCK::space. Return spacing.
    internal short space()
    {
        return spacing;
    }

    // ocrblock.h: BLOCK::name. Return filename.
    internal string name()
    {
        return filename;
    }

    // ocrblock.h: BLOCK::x_height. Return xheight.
    internal int x_height()
    {
        return xheight;
    }

    // ocrblock.h: BLOCK::cell_over_xheight.
    internal float cell_over_xheight()
    {
        return cell_over_xheight_;
    }

    // ocrblock.h: BLOCK::set_cell_over_xheight.
    internal void set_cell_over_xheight(float ratio)
    {
        cell_over_xheight_ = ratio;
    }

    // ocrblock.h: BLOCK::row_list. Get rows.
    internal ROW_LIST row_list()
    {
        return rows;
    }

    // ocrblock.h: BLOCK::para_list. Get paragraphs.
    internal PARA_LIST para_list()
    {
        return paras_;
    }

    // ocrblock.h: BLOCK::blob_list. Get blobs.
    internal C_BLOB_LIST blob_list()
    {
        return c_blobs;
    }

    // ocrblock.h: BLOCK::reject_blobs.
    internal C_BLOB_LIST reject_blobs()
    {
        return rej_blobs;
    }

    // ocrblock.h: BLOCK::re_rotation. How to transform coords back to image.
    internal FCOORD re_rotation()
    {
        return re_rotation_;
    }

    // ocrblock.h: BLOCK::set_re_rotation.
    internal void set_re_rotation(FCOORD rotation)
    {
        re_rotation_ = rotation;
    }

    // ocrblock.h: BLOCK::classify_rotation. Apply this before classifying.
    internal FCOORD classify_rotation()
    {
        return classify_rotation_;
    }

    // ocrblock.h: BLOCK::set_classify_rotation.
    internal void set_classify_rotation(FCOORD rotation)
    {
        classify_rotation_ = rotation;
    }

    // ocrblock.h: BLOCK::skew. Direction of true horizontal.
    internal FCOORD skew()
    {
        return skew_;
    }

    // ocrblock.h: BLOCK::set_skew.
    internal void set_skew(FCOORD skew)
    {
        skew_ = skew;
    }

    // ocrblock.h: BLOCK::median_size.
    internal ICOORD median_size()
    {
        return median_size_;
    }

    // ocrblock.h: BLOCK::set_median_size.
    internal void set_median_size(int x, int y)
    {
        median_size_.set_x(unchecked((short)x));
        median_size_.set_y(unchecked((short)y));
    }

    // ocrblock.h: BLOCK::render_mask.
    internal Image render_mask(out TBOX mask_box)
    {
        return pdblk.render_mask(re_rotation_, out mask_box);
    }

    // ocrblock.cpp: decreasing_top_order.
    // Sort Comparator: Return <0 if row1 top < row2 top.
    private static int decreasing_top_order(ROW row1, ROW row2)
    {
        return row2.bounding_box().top() - row1.bounding_box().top();
    }

    // ocrblock.cpp: BLOCK::rotate.
    // Rotate the polygon by the given rotation and recompute the bounding_box.
    internal void rotate(FCOORD rotation)
    {
        pdblk.poly_block()!.rotate(rotation);
        pdblk.box = pdblk.poly_block()!.bounding_box();
    }

    // ocrblock.cpp: BLOCK::restricted_bounding_box.
    // Returns the bounding box including the desired combination of upper and lower noise/diacritic
    // elements.
    internal TBOX restricted_bounding_box(bool upper_dots, bool lower_dots)
    {
        TBOX box = new TBOX();
        // This is a read-only iteration of the rows in the block.
        ROW_IT it = new ROW_IT(rows);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            box += it.Data().restricted_bounding_box(upper_dots, lower_dots);
        }
        return box;
    }

    // ocrblock.cpp: BLOCK::reflect_polygon_in_y_axis.
    // Reflects the polygon in the y-axis and recompute the bounding_box. Does nothing to any
    // contained rows/words/blobs etc.
    internal void reflect_polygon_in_y_axis()
    {
        pdblk.poly_block()!.reflect_in_y_axis();
        pdblk.box = pdblk.poly_block()!.bounding_box();
    }

    // ocrblock.cpp: BLOCK::sort_rows. Order rows so that they are in order of decreasing Y coordinate.
    internal void sort_rows()
    {
        // order on "top"
        ROW_IT row_it = new ROW_IT(rows);

        row_it.Sort(decreasing_top_order);
    }

    // ocrblock.cpp: BLOCK::compress.
    // Delete space between the rows. (And maybe one day, compress the rows)
    // Fill space of block from top down, left aligning rows.
    internal void compress()
    {
        // squash it up
        ROW_IT row_it = new ROW_IT(rows);
        ROW row;
        ICOORD row_spacing = new ICOORD(0, ROW_SPACING);

        ICOORDELT_IT icoordelt_it = new ICOORDELT_IT();

        sort_rows();

        pdblk.box = new TBOX(pdblk.box.topleft(), pdblk.box.topleft());
        pdblk.box.move_bottom_edge(ROW_SPACING);
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            row.move(pdblk.box.botleft() - row_spacing - row.bounding_box().topleft());
            pdblk.box += row.bounding_box();
        }

        pdblk.leftside.Clear();
        icoordelt_it.SetToList(pdblk.leftside);
        icoordelt_it.AddToEnd(new ICOORDELT(pdblk.box.left(), pdblk.box.bottom()));
        icoordelt_it.AddToEnd(new ICOORDELT(pdblk.box.left(), pdblk.box.top()));
        pdblk.rightside.Clear();
        icoordelt_it.SetToList(pdblk.rightside);
        icoordelt_it.AddToEnd(new ICOORDELT(pdblk.box.right(), pdblk.box.bottom()));
        icoordelt_it.AddToEnd(new ICOORDELT(pdblk.box.right(), pdblk.box.top()));
    }

    // ocrblock.cpp: BLOCK::check_pitch.
    // Check whether the block is fixed or prop, set the flag, and set the pitch if it is fixed.
    internal void check_pitch()
    {
        // check prop
        //      tprintf("Missing FFT fixed pitch stuff!\n");
        pitch = -1;
    }

    // ocrblock.cpp: BLOCK::compress(const ICOORD vec). Compress and move in a single operation.
    internal void compress(ICOORD vec)
    {
        // squash it up and move
        pdblk.box.move(vec);
        compress();
    }

    // ocrblock.cpp: BLOCK::operator=.
    // Assignment - duplicate the block structure, but with an EMPTY row list.
    internal BLOCK operator_assign(BLOCK source)
    {
        // this->ELIST<BLOCK>::LINK::operator=(source): the link of the target is reset.
        next = null;
        pdblk.operator_assign(source.pdblk);
        proportional = source.proportional;
        kerning = source.kerning;
        spacing = source.spacing;
        filename = source.filename; // STRINGs assign ok
        if (!rows.Empty())
        {
            rows.Clear();
        }
        re_rotation_ = source.re_rotation_;
        classify_rotation_ = source.classify_rotation_;
        skew_ = source.skew_;
        return this;
    }

    // ocrblock.cpp: LeftMargin.
    // This function is for finding the approximate (horizontal) distance from the x-coordinate of
    // the left edge of a symbol to the left edge of the text block which contains it. We are passed:
    //   segments - output of PB_LINE_IT::get_line() which contains x-coordinate intervals for the
    //       scan line going through the symbol's y-coordinate. Each element of segments is of the
    //       form (x()=start_x, y()=length).
    //   x - the x coordinate of the symbol we're interested in.
    //   margin - return value, the distance from x,y to the left margin of the block containing it.
    // If all segments were to the right of x, we return false and 0.
    private static bool LeftMargin(ICOORDELT_LIST segments, int x, out int margin)
    {
        bool found = false;
        margin = 0;
        if (segments.Empty())
        {
            return found;
        }
        ICOORDELT_IT seg_it = new ICOORDELT_IT(segments);
        for (seg_it.MarkCyclePt(); !seg_it.CycledList(); seg_it.Forward())
        {
            int cur_margin = x - seg_it.Data().x();
            if (cur_margin >= 0)
            {
                if (!found)
                {
                    margin = cur_margin;
                }
                else if (cur_margin < margin)
                {
                    margin = cur_margin;
                }
                found = true;
            }
        }
        return found;
    }

    // ocrblock.cpp: RightMargin.
    // This function is for finding the approximate (horizontal) distance from the x-coordinate of
    // the right edge of a symbol to the right edge of the text block which contains it. We are
    // passed:
    //   segments - output of PB_LINE_IT::get_line() which contains x-coordinate intervals for the
    //       scan line going through the symbol's y-coordinate. Each element of segments is of the
    //       form (x()=start_x, y()=length).
    //   x - the x coordinate of the symbol we're interested in.
    //   margin - return value, the distance from x,y to the right margin of the block containing it.
    // If all segments were to the left of x, we return false and 0.
    private static bool RightMargin(ICOORDELT_LIST segments, int x, out int margin)
    {
        bool found = false;
        margin = 0;
        if (segments.Empty())
        {
            return found;
        }
        ICOORDELT_IT seg_it = new ICOORDELT_IT(segments);
        for (seg_it.MarkCyclePt(); !seg_it.CycledList(); seg_it.Forward())
        {
            int cur_margin = seg_it.Data().x() + seg_it.Data().y() - x;
            if (cur_margin >= 0)
            {
                if (!found)
                {
                    margin = cur_margin;
                }
                else if (cur_margin < margin)
                {
                    margin = cur_margin;
                }
                found = true;
            }
        }
        return found;
    }

    // ocrblock.cpp: BLOCK::compute_row_margins.
    // Compute the distance from the left and right ends of each row to the left and right edges of
    // the block's polyblock.
    // If we identify a drop-cap, we measure the left margin for the lines below the first line
    // relative to one space past the drop cap. The first line's margin and those past the drop cap
    // area are measured relative to the enclosing polyblock.
    internal void compute_row_margins()
    {
        if (row_list().Empty() || row_list().Singleton())
        {
            return;
        }

        // If Layout analysis was not called, default to this.
        POLY_BLOCK rect_block = new POLY_BLOCK(pdblk.bounding_box(), PolyBlockType.PT_FLOWING_TEXT);
        POLY_BLOCK pblock = rect_block;
        if (pdblk.poly_block() != null)
        {
            pblock = pdblk.poly_block()!;
        }

        // Step One: Determine if there is a drop-cap.
        //           TODO(eger): Fix up drop cap code for RTL languages.
        ROW_IT r_it = new ROW_IT(row_list());
        ROW first_row = r_it.Data();
        ROW second_row = r_it.DataRelative(1);

        // initialize the bottom of a fictitious drop cap far above the first line.
        int drop_cap_bottom = first_row.bounding_box().top() + first_row.bounding_box().height();
        int drop_cap_right = first_row.bounding_box().left();
        int mid_second_line = second_row.bounding_box().top() - second_row.bounding_box().height() / 2;
        WERD_IT werd_it = new WERD_IT(r_it.Data().word_list()); // words of line one
        if (!werd_it.Empty())
        {
            C_BLOB_IT cblob_it = new C_BLOB_IT(werd_it.Data().cblob_list());
            for (cblob_it.MarkCyclePt(); !cblob_it.CycledList(); cblob_it.Forward())
            {
                TBOX bbox = cblob_it.Data().bounding_box();
                if (bbox.bottom() <= mid_second_line)
                {
                    // we found a real drop cap
                    first_row.set_has_drop_cap(true);
                    if (drop_cap_bottom > bbox.bottom())
                    {
                        drop_cap_bottom = bbox.bottom();
                    }
                    if (drop_cap_right < bbox.right())
                    {
                        drop_cap_right = bbox.right();
                    }
                }
            }
        }

        // Step Two: Calculate the margin from the text of each row to the block
        //           (or drop-cap) boundaries.
        PB_LINE_IT lines = new PB_LINE_IT(pblock);
        r_it.SetToList(row_list());
        for (r_it.MarkCyclePt(); !r_it.CycledList(); r_it.Forward())
        {
            ROW row = r_it.Data();
            TBOX row_box = row.bounding_box();
            int left_y = (int)(row.base_line(row_box.left()) + row.x_height());
            int left_margin;
            ICOORDELT_LIST segments_left = lines.get_line(unchecked((short)left_y));
            LeftMargin(segments_left, row_box.left(), out left_margin);

            if (row_box.top() >= drop_cap_bottom)
            {
                int drop_cap_distance = row_box.left() - row.space() - drop_cap_right;
                if (drop_cap_distance < 0)
                {
                    drop_cap_distance = 0;
                }
                if (drop_cap_distance < left_margin)
                {
                    left_margin = drop_cap_distance;
                }
            }

            int right_y = (int)(row.base_line(row_box.right()) + row.x_height());
            int right_margin;
            ICOORDELT_LIST segments_right = lines.get_line(unchecked((short)right_y));
            RightMargin(segments_right, row_box.right(), out right_margin);
            row.set_lmargin(unchecked((short)left_margin));
            row.set_rmargin(unchecked((short)right_margin));
        }
    }
}

/// <summary>The free functions of ocrblock.cpp.</summary>
internal static class OcrBlockFunctions
{
    // ocrblock.cpp: ExtractBlobsFromSegmentation.
    // Extracts blobs from the given block list and adds them to the output list. The block list
    // must have been created by performing a page segmentation.
    internal static void ExtractBlobsFromSegmentation(BLOCK_LIST blocks, C_BLOB_LIST output_blob_list)
    {
        C_BLOB_IT return_list_it = new C_BLOB_IT(output_blob_list);
        BLOCK_IT block_it = new BLOCK_IT(blocks);
        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            BLOCK block = block_it.Data();
            ROW_IT row_it = new ROW_IT(block.row_list());
            for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
            {
                ROW row = row_it.Data();
                // Iterate over all werds in the row.
                WERD_IT werd_it = new WERD_IT(row.word_list());
                for (werd_it.MarkCyclePt(); !werd_it.CycledList(); werd_it.Forward())
                {
                    WERD werd = werd_it.Data();
                    return_list_it.MoveToLast();
                    return_list_it.AddListAfter(werd.cblob_list());
                    return_list_it.MoveToLast();
                    return_list_it.AddListAfter(werd.rej_cblob_list());
                }
            }
        }
    }

    // ocrblock.cpp: RefreshWordBlobsFromNewBlobs.
    // Refreshes the words in the block_list by using blobs in the new_blobs list.
    // Block list must have word segmentation in it.
    // It consumes the blobs provided in the new_blobs list. The blobs leftover in the new_blobs list
    // after the call weren't matched to any blobs of the words in block list.
    // The output not_found_blobs is a list of blobs from the original segmentation in the
    // block_list for which no corresponding new blobs were found; it may be null (as upstream passes
    // nullptr), and then the blobs of a word without a match stay in the word.
    internal static void RefreshWordBlobsFromNewBlobs(BLOCK_LIST block_list, C_BLOB_LIST new_blobs,
                                                      C_BLOB_LIST? not_found_blobs)
    {
        // Now iterate over all the blobs in the segmentation_block_list_, and just replace the
        // corresponding c-blobs inside the werds.
        BLOCK_IT block_it = new BLOCK_IT(block_list);
        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            BLOCK block = block_it.Data();
            if (block.pdblk.poly_block() != null && !block.pdblk.poly_block()!.IsText())
            {
                continue; // Don't touch non-text blocks.
            }
            // Iterate over all rows in the block.
            ROW_IT row_it = new ROW_IT(block.row_list());
            for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
            {
                ROW row = row_it.Data();
                // Iterate over all werds in the row.
                WERD_IT werd_it = new WERD_IT(row.word_list());
                WERD_LIST new_words = new WERD_LIST();
                WERD_IT new_words_it = new WERD_IT(new_words);
                for (werd_it.MarkCyclePt(); !werd_it.CycledList(); werd_it.Forward())
                {
                    WERD werd = werd_it.Extract()!;
                    WERD? new_werd = werd.ConstructWerdWithNewBlobs(new_blobs, not_found_blobs);
                    if (new_werd != null)
                    {
                        // Insert this new werd into the actual row's werd-list. Remove the existing
                        // one.
                        new_words_it.AddAfterThenMove(new_werd);
                    }
                    else
                    {
                        // Reinsert the older word back, for lack of better options.
                        // This is critical since dropping the words messes up segmentation:
                        // eg. 1st word in the row might otherwise have W_FUZZY_NON turned on.
                        new_words_it.AddAfterThenMove(werd);
                    }
                }
                // Get rid of the old word list & replace it with the new one.
                row.word_list().Clear();
                werd_it.MoveToFirst();
                werd_it.AddListAfter(new_words);
            }
        }
    }
}
