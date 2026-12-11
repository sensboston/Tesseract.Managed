// Port of Tesseract 5.5.5 src/ccmain/pageiterator.cpp and include/tesseract/pageiterator.h: PageIterator,
// the iterator over the page structure (blocks, paragraphs, text lines, words, symbols) of a PAGE_RES.
//
// Not ported, and why:
// - The destructor and the delete calls: the managed objects are collected.
// - The Pta and Pix returned by BlockPolygon, GetBinaryImage and GetImage are the managed Leptonica
//   objects; the caller does not destroy them.
// - TESS_API and the friend declarations (access rules only).
//
// Notes on fidelity:
// - C++ copies (the copy constructor and operator=) are the copy constructor and AssignFrom. The
//   copy constructor of upstream is not virtual: the iterators that upstream copies by slicing
//   (PageIterator other = *this, LTRResultIterator it(*this)) are made with the copy constructor of
//   the base class, so the base class methods run on them.
// - The non-virtual calls PageIterator::Next, PageIterator::IsAtBeginningOf, PageIterator::RestartRow
//   and PageIterator::Begin of upstream are the methods named PageIteratorNext, PageIteratorIsAtBeginningOf,
//   PageIteratorRestartRow and PageIteratorBegin.
// - The iterator over the PAGE_RES (it_) is a PAGE_RES_IT; "*it_ = para" is a new PAGE_RES_IT copied from para.
// - ASSERT_HOST failures throw TessErrorException (upstream aborts the process).
// - The output parameters of BoundingBox, Baseline and the other accessors are out parameters.

using System;
using Leptonica;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using C_BLOB_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>.Iterator;
using ICOORDELT_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>.Iterator;
using ICOORDELT_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>;
using Image = Tesseract.CCStruct.Image;

namespace Tesseract.CCMain;

/// <summary>Iterator over the page structure, without exposing the internal structures (pageiterator.h: PageIterator).</summary>
public class PageIterator
{
    // pageiterator.h: PageIterator::page_res_. Pointer to the page_res owned by the API.
    internal PAGE_RES? page_res_;

    // pageiterator.h: PageIterator::tesseract_. Pointer to the Tesseract object owned by the API.
    internal Tesseract tesseract_;

    // pageiterator.h: PageIterator::it_. The iterator to the page_res_. Owned by this iterator.
    internal PAGE_RES_IT it_;

    // pageiterator.h: PageIterator::word_. The current input WERD being iterated. If there is an output from
    // OCR, then word_ is null.
    internal WERD? word_;

    // pageiterator.h: PageIterator::word_length_. The length of the current word_.
    internal int word_length_;

    // pageiterator.h: PageIterator::blob_index_. The current blob index within the word.
    internal int blob_index_;

    // pageiterator.h: PageIterator::cblob_it_. Iterator to the blobs within the word. If null, then we are
    // iterating OCR results in the box_word.
    internal C_BLOB_IT? cblob_it_;

    // pageiterator.h: PageIterator::include_upper_dots_, include_lower_dots_. Control over what to include in
    // bounding boxes.
    internal bool include_upper_dots_;
    internal bool include_lower_dots_;

    // pageiterator.h: PageIterator::scale_, scaled_yres_, rect_left_, rect_top_, rect_width_, rect_height_.
    // Parameters saved from the Thresholder. Needed to rebuild coordinates.
    internal int scale_;
    internal int scaled_yres_;
    internal int rect_left_;
    internal int rect_top_;
    internal int rect_width_;
    internal int rect_height_;

    // Not in upstream: the reduction factor of the image (see ImageThresholder.Reduction). Output coordinates are
    // multiplied by it. 1 in the exact mode.
    internal int reduction_ = 1;

    // pageiterator.cpp: PageIterator::PageIterator.
    // page_res and tesseract come directly from the BaseAPI. The rectangle parameters are copied indirectly
    // from the Thresholder, via the BaseAPI. They represent the coordinates of some rectangle in an original
    // image (in top-left-origin coordinates) and therefore the top-left needs to be added to any output boxes
    // in order to specify coordinates in the original image. The scale and scaled_yres are in case the
    // Thresholder scaled the image rectangle prior to thresholding. Any coordinates in tesseract's image must
    // be divided by scale before adding (rect_left, rect_top). The scaled_yres indicates the effective
    // resolution of the binary image that tesseract has been given by the Thresholder. After the constructor,
    // Begin has already been called.
    internal PageIterator(PAGE_RES? page_res, Tesseract tesseract, int scale, int scaled_yres, int rect_left,
                          int rect_top, int rect_width, int rect_height)
    {
        page_res_ = page_res;
        tesseract_ = tesseract;
        word_ = null;
        word_length_ = 0;
        blob_index_ = 0;
        cblob_it_ = null;
        include_upper_dots_ = false;
        include_lower_dots_ = false;
        scale_ = scale;
        scaled_yres_ = scaled_yres;
        rect_left_ = rect_left;
        rect_top_ = rect_top;
        rect_width_ = rect_width;
        rect_height_ = rect_height;
        it_ = new PAGE_RES_IT(page_res!);
        PageIteratorBegin();
    }

    /// <summary>Mirrors PageIterator::PageIterator(const PageIterator &amp;src). PageIterators may be copied! This makes it possible to iterate over all the objects at a lower level, while maintaining an iterator to objects at a higher level.</summary>
    public PageIterator(PageIterator src)
    {
        page_res_ = src.page_res_;
        tesseract_ = src.tesseract_;
        word_ = null;
        word_length_ = src.word_length_;
        blob_index_ = src.blob_index_;
        cblob_it_ = null;
        include_upper_dots_ = src.include_upper_dots_;
        include_lower_dots_ = src.include_lower_dots_;
        scale_ = src.scale_;
        scaled_yres_ = src.scaled_yres_;
        rect_left_ = src.rect_left_;
        rect_top_ = src.rect_top_;
        rect_width_ = src.rect_width_;
        rect_height_ = src.rect_height_;
        reduction_ = src.reduction_;
        it_ = new PAGE_RES_IT(src.it_);
        BeginWord(src.blob_index_);
    }

    /// <summary>Mirrors PageIterator::operator=.</summary>
    public PageIterator AssignFrom(PageIterator src)
    {
        page_res_ = src.page_res_;
        tesseract_ = src.tesseract_;
        include_upper_dots_ = src.include_upper_dots_;
        include_lower_dots_ = src.include_lower_dots_;
        scale_ = src.scale_;
        scaled_yres_ = src.scaled_yres_;
        rect_left_ = src.rect_left_;
        rect_top_ = src.rect_top_;
        rect_width_ = src.rect_width_;
        rect_height_ = src.rect_height_;
        reduction_ = src.reduction_;
        it_ = new PAGE_RES_IT(src.it_);
        BeginWord(src.blob_index_);
        return this;
    }

    // pageiterator.cpp: PageIterator::PositionedAtSameWord. Are we positioned at the same location as other?
    internal bool PositionedAtSameWord(PAGE_RES_IT? other)
    {
        return other != null && it_.operator_eq(other);
    }

    // ============= Moving around within the page ============.

    /// <summary>Mirrors PageIterator::Begin. Resets the iterator to point to the start of the page.</summary>
    public virtual void Begin()
    {
        PageIteratorBegin();
    }

    // pageiterator.cpp: PageIterator::Begin, called as PageIterator::Begin().
    internal void PageIteratorBegin()
    {
        it_.restart_page_with_empties();
        BeginWord(0);
    }

    /// <summary>Mirrors PageIterator::RestartParagraph. Moves the iterator to the beginning of the paragraph. This class implements this functionality by moving it to the zero indexed blob of the first (leftmost) word on the first row of the paragraph.</summary>
    public virtual void RestartParagraph()
    {
        if (it_.block() == null)
        {
            return; // At end of the document.
        }
        BLOCK_RES target_block = it_.block()!;
        PARA? target_para = it_.row() == null ? null : it_.row()!.row!.para();
        // Paragraphs do not span blocks, so the scan can start at the current block.
        var para = new PAGE_RES_IT(it_);
        para.start_block(true);
        // Paragraph and block identities are stable within PAGE_RES. Avoid cmp(), which searches the page and
        // makes this forward scan quadratic.
        while (para.block() != null &&
               (para.block() != target_block ||
                (para.row() != null && para.row()!.row!.para() != target_para)))
        {
            para.forward_paragraph();
        }
        if (para.block() != null)
        {
            it_ = para;
            BeginWord(0);
        }
    }

    /// <summary>Mirrors PageIterator::IsWithinFirstTextlineOfParagraph. Return whether this iterator points anywhere in the first textline of a paragraph.</summary>
    public bool IsWithinFirstTextlineOfParagraph()
    {
        var p_start = new PageIterator(this);
        p_start.RestartParagraph();
        return p_start.it_.row() == it_.row();
    }

    /// <summary>Mirrors PageIterator::RestartRow. Moves the iterator to the beginning of the text line. This class implements this functionality by moving it to the zero indexed blob of the first (leftmost) word of the row.</summary>
    public virtual void RestartRow()
    {
        PageIteratorRestartRow();
    }

    // pageiterator.cpp: PageIterator::RestartRow, called as PageIterator::RestartRow().
    internal void PageIteratorRestartRow()
    {
        it_.restart_row();
        BeginWord(0);
    }

    /// <summary>Mirrors PageIterator::Next. Moves to the start of the next object at the given level in the page hierarchy, and returns false if the end of the page was reached. NOTE (CHANGED!) that ALL PageIteratorLevel level values will visit each non-text block at least once. Think of non text blocks as containing a single para, with at least one line, with a single imaginary word, containing a single symbol. The bounding boxes mark out any polygonal nature of the block, and PTIsTextType(BLockType()) is false for non-text blocks. Calls to Next with different levels may be freely intermixed. This function iterates words in right-to-left scripts correctly, if the appropriate language has been loaded into Tesseract.</summary>
    public virtual bool Next(PageIteratorLevel level)
    {
        return PageIteratorNext(level);
    }

    // pageiterator.cpp: PageIterator::Next, called as PageIterator::Next(level).
    internal bool PageIteratorNext(PageIteratorLevel level)
    {
        if (it_.block() == null)
        {
            return false; // Already at the end!
        }
        if (it_.word() == null)
        {
            level = PageIteratorLevel.RIL_BLOCK;
        }

        switch (level)
        {
            case PageIteratorLevel.RIL_BLOCK:
                it_.forward_block();
                break;
            case PageIteratorLevel.RIL_PARA:
                it_.forward_paragraph();
                break;
            case PageIteratorLevel.RIL_TEXTLINE:
                for (it_.forward_with_empties(); it_.row() == it_.prev_row(); it_.forward_with_empties())
                {
                }
                break;
            case PageIteratorLevel.RIL_WORD:
                it_.forward_with_empties();
                break;
            case PageIteratorLevel.RIL_SYMBOL:
                if (cblob_it_ != null)
                {
                    cblob_it_.Forward();
                }
                ++blob_index_;
                if (blob_index_ >= word_length_)
                {
                    it_.forward_with_empties();
                }
                else
                {
                    return true;
                }
                break;
        }
        BeginWord(0);
        return it_.block() != null;
    }

    /// <summary>Mirrors PageIterator::IsAtBeginningOf. Returns true if the iterator is at the start of an object at the given level. Possible uses include determining if a call to Next(RIL_WORD) moved to the start of a RIL_PARA.</summary>
    public virtual bool IsAtBeginningOf(PageIteratorLevel level)
    {
        return PageIteratorIsAtBeginningOf(level);
    }

    // pageiterator.cpp: PageIterator::IsAtBeginningOf, called as PageIterator::IsAtBeginningOf(level).
    internal bool PageIteratorIsAtBeginningOf(PageIteratorLevel level)
    {
        if (it_.block() == null)
        {
            return false; // Already at the end!
        }
        if (it_.word() == null)
        {
            return true; // In an image block.
        }
        switch (level)
        {
            case PageIteratorLevel.RIL_BLOCK:
                return blob_index_ == 0 && it_.block() != it_.prev_block();
            case PageIteratorLevel.RIL_PARA:
                return blob_index_ == 0 &&
                       (it_.block() != it_.prev_block() ||
                        it_.row()!.row!.para() != it_.prev_row()!.row!.para());
            case PageIteratorLevel.RIL_TEXTLINE:
                return blob_index_ == 0 && it_.row() != it_.prev_row();
            case PageIteratorLevel.RIL_WORD:
                return blob_index_ == 0;
            case PageIteratorLevel.RIL_SYMBOL:
                return true;
        }
        return false;
    }

    /// <summary>Mirrors PageIterator::IsAtFinalElement. Returns whether the iterator is positioned at the last element in a given level. (e.g. the last word in a line, the last line in a block)</summary>
    public virtual bool IsAtFinalElement(PageIteratorLevel level, PageIteratorLevel element)
    {
        if (Empty(element))
        {
            return true; // Already at the end!
        }
        // The result is true if we step forward by element and find we are at the end of the page or at
        // beginning of *all* levels in: [level, element). When there is more than one level difference between
        // element and level, we could for instance move forward one symbol and still be at the first word on a
        // line, so we also have to be at the first symbol in a word.
        var next = new PageIterator(this);
        next.Next(element);
        if (next.Empty(element))
        {
            return true; // Reached the end of the page.
        }
        while (element > level)
        {
            element = (PageIteratorLevel)((int)element - 1);
            if (!next.IsAtBeginningOf(element))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Mirrors PageIterator::Cmp. Returns whether this iterator is positioned before other: -1, equal to other: 0, after other: 1.</summary>
    public int Cmp(PageIterator other)
    {
        int word_cmp = it_.cmp(other.it_);
        if (word_cmp != 0)
        {
            return word_cmp;
        }
        if (blob_index_ < other.blob_index_)
        {
            return -1;
        }
        if (blob_index_ == other.blob_index_)
        {
            return 0;
        }
        return 1;
    }

    /// <summary>Mirrors PageIterator::SetBoundingBoxComponents. Controls what to include in a bounding box. Bounding boxes of all levels between RIL_WORD and RIL_BLOCK can include or exclude potential diacritics. Between layout analysis and recognition, it isn't known where all diacritics belong, so this control is used to include or exclude some diacritics that are above or below the main body of the word. In most cases where the placement is obvious, and after recognition, it doesn't make as much difference, as the diacritics will already be included in the word.</summary>
    public void SetBoundingBoxComponents(bool include_upper_dots, bool include_lower_dots)
    {
        include_upper_dots_ = include_upper_dots;
        include_lower_dots_ = include_lower_dots;
    }

    // ============= Accessing data ==============.
    // Coordinate system:
    // Integer coordinates are at the cracks between the pixels.
    // The top-left corner of the top-left pixel in the image is at (0,0).
    // The bottom-right corner of the bottom-right pixel in the image is at (width, height).
    // Every bounding box goes from the top-left of the top-left contained pixel to the bottom-right of the
    // bottom-right contained pixel, so the bounding box of the single top-left pixel in the image is: (0,0)->(1,1).
    // If an image rectangle has been set in the API, then returned coordinates relate to the original (full)
    // image, rather than the rectangle.

    // pageiterator.cpp: PageIterator::BoundingBoxInternal.
    // Returns the bounding rectangle of the current object at the given level in the coordinates of the working
    // image that is pix_binary(). Returns false if there is no such object at the current position.
    internal bool BoundingBoxInternal(PageIteratorLevel level, out int left, out int top, out int right,
                                      out int bottom)
    {
        left = 0;
        top = 0;
        right = 0;
        bottom = 0;
        if (Empty(level))
        {
            return false;
        }
        var box = new TBOX();
        PARA? para = null;
        switch (level)
        {
            case PageIteratorLevel.RIL_BLOCK:
                box = it_.block()!.block!.restricted_bounding_box(include_upper_dots_, include_lower_dots_);
                break;
            case PageIteratorLevel.RIL_PARA:
                para = it_.row()!.row!.para();
                // For a paragraph the box is the union of the full bounding boxes of all its rows. Do not seed
                // with the current row's restricted box: the restricted box excludes upper/lower dots, so the
                // result would depend on which row the iterator currently sits on.
                break;
            case PageIteratorLevel.RIL_TEXTLINE:
                box = it_.row()!.row!.restricted_bounding_box(include_upper_dots_, include_lower_dots_);
                break;
            case PageIteratorLevel.RIL_WORD:
                box = it_.word()!.word!.restricted_bounding_box(include_upper_dots_, include_lower_dots_);
                break;
            case PageIteratorLevel.RIL_SYMBOL:
                if (cblob_it_ == null)
                {
                    box = it_.word()!.box_word!.BlobBox((uint)blob_index_);
                }
                else
                {
                    box = cblob_it_.Data().bounding_box();
                }
                break;
        }
        if (level == PageIteratorLevel.RIL_PARA)
        {
            var other = new PageIterator(this);
            other.PageIteratorBegin();
            do
            {
                if (other.it_.block() != null &&
                    other.it_.block()!.block == it_.block()!.block &&
                    other.it_.row() != null && other.it_.row()!.row != null &&
                    other.it_.row()!.row!.para() == para)
                {
                    box = box.bounding_union(other.it_.row()!.row!.bounding_box());
                }
            } while (other.PageIteratorNext(PageIteratorLevel.RIL_TEXTLINE));
        }
        if (level != PageIteratorLevel.RIL_SYMBOL || cblob_it_ != null)
        {
            box.rotate(it_.block()!.block!.re_rotation());
        }
        // Now we have a box in tesseract coordinates relative to the image rectangle, we have to convert the
        // coords to a top-down system.
        int pix_height = tesseract_.pix_binary()!.Pix!.Height;
        int pix_width = tesseract_.pix_binary()!.Pix!.Width;
        left = Helpers.ClipToRange((int)box.left(), 0, pix_width);
        top = Helpers.ClipToRange(pix_height - box.top(), 0, pix_height);
        right = Helpers.ClipToRange((int)box.right(), left, pix_width);
        bottom = Helpers.ClipToRange(pix_height - box.bottom(), top, pix_height);
        return true;
    }

    /// <summary>Mirrors PageIterator::BoundingBox(level, left, top, right, bottom). Returns the bounding rectangle of the current object at the given level in coordinates of the original image. Returns false if there is no such object at the current position.</summary>
    public bool BoundingBox(PageIteratorLevel level, out int left, out int top, out int right, out int bottom)
    {
        return BoundingBox(level, 0, out left, out top, out right, out bottom);
    }

    /// <summary>Mirrors PageIterator::BoundingBox(level, padding, left, top, right, bottom).</summary>
    public bool BoundingBox(PageIteratorLevel level, int padding, out int left, out int top, out int right,
                            out int bottom)
    {
        if (!BoundingBoxInternal(level, out left, out top, out right, out bottom))
        {
            return false;
        }
        // Convert to the coordinate system of the original image.
        left = Helpers.ClipToRange(left / scale_ + rect_left_ - padding, rect_left_, rect_left_ + rect_width_);
        top = Helpers.ClipToRange(top / scale_ + rect_top_ - padding, rect_top_, rect_top_ + rect_height_);
        right = Helpers.ClipToRange((right + scale_ - 1) / scale_ + rect_left_ + padding, left,
                                    rect_left_ + rect_width_);
        bottom = Helpers.ClipToRange((bottom + scale_ - 1) / scale_ + rect_top_ + padding, top,
                                     rect_top_ + rect_height_);
        if (reduction_ > 1)
        {
            left *= reduction_;
            top *= reduction_;
            right *= reduction_;
            bottom *= reduction_;
        }
        return true;
    }

    /// <summary>Mirrors PageIterator::Empty. Return that there is no such object at a given level.</summary>
    public bool Empty(PageIteratorLevel level)
    {
        if (it_.block() == null)
        {
            return true; // Already at the end!
        }
        if (it_.word() == null && level != PageIteratorLevel.RIL_BLOCK)
        {
            return true; // image block
        }
        if (level == PageIteratorLevel.RIL_SYMBOL && blob_index_ >= word_length_)
        {
            return true; // Zero length word, or already at the end of it.
        }
        return false;
    }

    /// <summary>Mirrors PageIterator::BlockType. Returns the type of the current block.</summary>
    public PolyBlockType BlockType()
    {
        if (it_.block() == null || it_.block()!.block == null)
        {
            return PolyBlockType.PT_UNKNOWN; // Already at the end!
        }
        if (it_.block()!.block!.pdblk.poly_block() == null)
        {
            return PolyBlockType.PT_FLOWING_TEXT; // No layout analysis used - assume text.
        }
        return it_.block()!.block!.pdblk.poly_block()!.isA();
    }

    /// <summary>Mirrors PageIterator::BlockPolygon. Returns the polygon outline of the current block. Null is returned if the iterator is at the end of the document or layout analysis was not used.</summary>
    public Pta? BlockPolygon()
    {
        if (it_.block() == null || it_.block()!.block == null)
        {
            return null; // Already at the end!
        }
        if (it_.block()!.block!.pdblk.poly_block() == null)
        {
            return null; // No layout analysis used - no polygon.
        }
        // Copy polygon, so we can unrotate it to image coordinates.
        POLY_BLOCK internal_poly = it_.block()!.block!.pdblk.poly_block()!;
        var vertices = new ICOORDELT_LIST();
        vertices.DeepCopy(internal_poly.points(), ICOORDELT.deep_copy);
        var poly = new POLY_BLOCK(vertices, internal_poly.isA());
        poly.rotate(it_.block()!.block!.re_rotation());
        var it = new ICOORDELT_IT(poly.points());
        Pta pta = Pta.Create(it.Length());
        int num_pts = 0;
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward(), ++num_pts)
        {
            var pt = it.Data();
            // Convert to top-down coords within the input image.
            int x = (int)((float)pt.x() / scale_ + rect_left_);
            int y = (int)(rect_top_ + rect_height_ - (float)pt.y() / scale_);
            x = Helpers.ClipToRange(x, rect_left_, rect_left_ + rect_width_);
            y = Helpers.ClipToRange(y, rect_top_, rect_top_ + rect_height_);
            pta.AddPt(x * reduction_, y * reduction_);
        }
        return pta;
    }

    /// <summary>Mirrors PageIterator::GetBinaryImage. Returns a binary image of the current object at the given level. The position and size match the return from BoundingBoxInternal, and so this could be upscaled with respect to the original input image.</summary>
    public Pix? GetBinaryImage(PageIteratorLevel level)
    {
        if (!BoundingBoxInternal(level, out int left, out int top, out int right, out int bottom))
        {
            return null;
        }
        if (level == PageIteratorLevel.RIL_SYMBOL && cblob_it_ != null && cblob_it_.Data().area() != 0)
        {
            return cblob_it_.Data().render().Pix;
        }
        Box box = Box.Create(left, top, right - left, bottom - top);
        // The result is not checked upstream: pixClipRectangle returns NULL and the NULL is returned.
        Pix? pix = LeptCompat.CallOrNull(() => tesseract_.pix_binary()!.Pix!.ClipRectangle(box, out _));
        if (level == PageIteratorLevel.RIL_BLOCK || level == PageIteratorLevel.RIL_PARA)
        {
            // Clip to the block polygon as well.
            Image mask = it_.block()!.block!.render_mask(out TBOX mask_box);
            int mask_x = left - mask_box.left();
            int mask_y = top - (tesseract_.ImageHeight() - mask_box.top());
            // AND the mask and pix, putting the result in pix. pixRasterop of a NULL pix is an error that is ignored.
            pix?.Rasterop(Math.Max(0, -mask_x), Math.Max(0, -mask_y), pix.Width, pix.Height,
                          L.PIX_SRC & L.PIX_DST, mask.Pix, Math.Max(0, mask_x), Math.Max(0, mask_y));
            mask.Destroy();
        }
        return pix;
    }

    /// <summary>Mirrors PageIterator::GetImage. Returns an image of the current object at the given level in greyscale if available in the input. To guarantee a binary image use BinaryImage. NOTE that in order to give the best possible image, the bounds are expanded slightly over the binary connected component, by the supplied padding, so the top-left position of the returned image is returned in (left,top). These will most likely not match the coordinates returned by BoundingBox. If you do not supply an original image, you will get a binary one.</summary>
    public Pix? GetImage(PageIteratorLevel level, int padding, Pix? original_img, out int left, out int top)
    {
        if (!BoundingBox(level, out left, out top, out int right, out int bottom))
        {
            return null;
        }
        if (original_img == null)
        {
            return GetBinaryImage(level);
        }

        // Expand the box.
        left = Math.Max(left - padding, 0);
        top = Math.Max(top - padding, 0);
        right = Math.Min(right + padding, rect_width_);
        bottom = Math.Min(bottom + padding, rect_height_);
        Box box = Box.Create(left, top, right - left, bottom - top);
        // The result is not checked upstream: with a NULL grey_pix every call below fails (pixCreate of a 0 x 0
        // image returns NULL and the others get a NULL argument), the mask is only destroyed and NULL is returned.
        Pix? grey_pix = LeptCompat.CallOrNull(() => original_img.ClipRectangle(box, out _));
        if (grey_pix == null)
        {
            return null;
        }
        if (level == PageIteratorLevel.RIL_BLOCK || level == PageIteratorLevel.RIL_PARA)
        {
            // Clip to the block polygon as well.
            Image mask = it_.block()!.block!.render_mask(out TBOX mask_box);
            // Copy the mask registered correctly into an image the size of grey_pix.
            int mask_x = left - mask_box.left();
            int mask_y = top - (original_img.Height - mask_box.top());
            int width = grey_pix!.Width;
            int height = grey_pix.Height;
            Pix resized_mask = Pix.Create(width, height, 1);
            resized_mask.Rasterop(Math.Max(0, -mask_x), Math.Max(0, -mask_y), width, height, L.PIX_SRC, mask.Pix,
                                  Math.Max(0, mask_x), Math.Max(0, mask_y));
            mask.Destroy();
            Pix.DilateBrick(resized_mask, resized_mask, 2 * padding + 1, 2 * padding + 1);
            Pix.Invert(resized_mask, resized_mask);
            grey_pix.SetMasked(resized_mask, uint.MaxValue);
        }
        return grey_pix;
    }

    /// <summary>Mirrors PageIterator::Baseline. Returns the baseline of the current object at the given level. The baseline is the line that passes through (x1, y1) and (x2, y2). WARNING: with vertical text, baselines may be vertical!</summary>
    public bool Baseline(PageIteratorLevel level, out int x1, out int y1, out int x2, out int y2)
    {
        x1 = 0;
        y1 = 0;
        x2 = 0;
        y2 = 0;
        if (it_.word() == null)
        {
            return false; // Already at the end!
        }
        ROW row = it_.row()!.row!;
        WERD word = it_.word()!.word!;
        TBOX box = (level == PageIteratorLevel.RIL_WORD || level == PageIteratorLevel.RIL_SYMBOL)
                       ? word.bounding_box()
                       : row.bounding_box();
        int left = box.left();
        var startpt = new ICOORD((short)left, (short)(row.base_line(left) + 0.5));
        int right = box.right();
        var endpt = new ICOORD((short)right, (short)(row.base_line(right) + 0.5));
        // Rotate to image coordinates and convert to global image coords.
        startpt.rotate(it_.block()!.block!.re_rotation());
        endpt.rotate(it_.block()!.block!.re_rotation());
        x1 = startpt.x() / scale_ + rect_left_;
        y1 = (rect_height_ - startpt.y()) / scale_ + rect_top_;
        x2 = endpt.x() / scale_ + rect_left_;
        y2 = (rect_height_ - endpt.y()) / scale_ + rect_top_;
        x1 *= reduction_;
        y1 *= reduction_;
        x2 *= reduction_;
        y2 *= reduction_;
        return true;
    }

    /// <summary>Mirrors PageIterator::RowAttributes.</summary>
    public void RowAttributes(out float row_height, out float descenders, out float ascenders)
    {
        row_height = it_.row()!.row!.x_height() + it_.row()!.row!.ascenders() - it_.row()!.row!.descenders();
        descenders = it_.row()!.row!.descenders();
        ascenders = it_.row()!.row!.ascenders();
    }

    /// <summary>Mirrors PageIterator::Orientation. Returns orientation for the block the iterator points to. deskew_angle: after rotating the block so the text orientation is upright, how many radians does one have to rotate the block anti-clockwise for it to be level? -Pi/4 &lt;= deskew_angle &lt;= Pi/4</summary>
    public void Orientation(out Orientation orientation, out WritingDirection writing_direction,
                            out TextlineOrder textline_order, out float deskew_angle)
    {
        BLOCK_RES? block_res = it_.block();
        if (block_res == null)
        {
            // Nothing can be done, so return default values.
            orientation = CCMain.Orientation.ORIENTATION_PAGE_UP;
            writing_direction = WritingDirection.WRITING_DIRECTION_LEFT_TO_RIGHT;
            textline_order = TextlineOrder.TEXTLINE_ORDER_TOP_TO_BOTTOM;
            deskew_angle = 0.0f;
            return;
        }
        BLOCK block = block_res.block!;

        // Orientation
        var up_in_image = new FCOORD(0.0f, 1.0f);
        up_in_image.unrotate(block.classify_rotation());
        up_in_image.rotate(block.re_rotation());

        if (up_in_image.x() == 0.0f)
        {
            if (up_in_image.y() > 0.0f)
            {
                orientation = CCMain.Orientation.ORIENTATION_PAGE_UP;
            }
            else
            {
                orientation = CCMain.Orientation.ORIENTATION_PAGE_DOWN;
            }
        }
        else if (up_in_image.x() > 0.0f)
        {
            orientation = CCMain.Orientation.ORIENTATION_PAGE_RIGHT;
        }
        else
        {
            orientation = CCMain.Orientation.ORIENTATION_PAGE_LEFT;
        }

        // Writing direction
        bool is_vertical_text = (block.classify_rotation().x() == 0.0);
        bool right_to_left = block.right_to_left();
        writing_direction = is_vertical_text
                                ? WritingDirection.WRITING_DIRECTION_TOP_TO_BOTTOM
                                : (right_to_left ? WritingDirection.WRITING_DIRECTION_RIGHT_TO_LEFT
                                                 : WritingDirection.WRITING_DIRECTION_LEFT_TO_RIGHT);

        // Textline Order
        bool is_mongolian = false; // TODO(eger): fix me
        textline_order = is_vertical_text
                             ? (is_mongolian ? TextlineOrder.TEXTLINE_ORDER_LEFT_TO_RIGHT
                                             : TextlineOrder.TEXTLINE_ORDER_RIGHT_TO_LEFT)
                             : TextlineOrder.TEXTLINE_ORDER_TOP_TO_BOTTOM;

        // Deskew angle
        FCOORD skew = block.skew(); // true horizontal for textlines
        deskew_angle = -skew.angle();
    }

    /// <summary>Mirrors PageIterator::ParagraphInfo. Returns information about the current paragraph, if available. See pageiterator.h for the meaning of the values.</summary>
    public void ParagraphInfo(out ParagraphJustification just, out bool is_list_item, out bool is_crown,
                              out int first_line_indent)
    {
        // Set default values first, so that every output is defined even when the current paragraph has no model.
        just = ParagraphJustification.JUSTIFICATION_UNKNOWN;
        is_list_item = false;
        is_crown = false;
        first_line_indent = 0;
        if (it_.row() == null || it_.row()!.row == null || it_.row()!.row!.para() == null ||
            it_.row()!.row!.para()!.model == null)
        {
            return;
        }

        PARA para = it_.row()!.row!.para()!;
        is_list_item = para.is_list_item;
        is_crown = para.is_very_first_or_continuation;
        first_line_indent = para.model!.first_indent() - para.model.body_indent();
        just = para.model.justification();
    }

    // pageiterator.cpp: PageIterator::BeginWord.
    // Sets up the internal data for iterating the blobs of a new word, then moves the iterator to the given
    // offset.
    internal void BeginWord(int offset)
    {
        WERD_RES? word_res = it_.word();
        if (word_res == null)
        {
            // This is a non-text block, so there is no word.
            word_length_ = 0;
            blob_index_ = 0;
            word_ = null;
            return;
        }
        if (word_res.best_choice != null)
        {
            // Recognition has been done, so we are using the box_word, which is already baseline denormalized.
            word_length_ = (int)word_res.best_choice.length();
            if (word_res.box_word != null)
            {
                if (word_res.box_word.length() != (uint)word_length_)
                {
                    TessLog.TPrintf("Corrupted word! best_choice[len=" + word_length_ + "] = " +
                                    System.Text.Encoding.UTF8.GetString(word_res.best_choice.unichar_string()) +
                                    ", box_word[len=" + word_res.box_word.length() + "]: ");
                }
                AssertHost(word_res.box_word.length() == (uint)word_length_,
                           "word_res->box_word->length() == static_cast<unsigned>(word_length_)");
            }
            word_ = null;
            // We will be iterating the box_word.
            cblob_it_ = null;
        }
        else
        {
            // No recognition yet, so a "symbol" is a cblob.
            word_ = word_res.word;
            AssertHost(word_!.cblob_list() != null, "word_->cblob_list() != nullptr");
            word_length_ = word_.cblob_list().Length();
            cblob_it_ ??= new C_BLOB_IT();
            cblob_it_.SetToList(word_.cblob_list());
        }
        for (blob_index_ = 0; blob_index_ < offset; ++blob_index_)
        {
            if (cblob_it_ != null)
            {
                cblob_it_.Forward();
            }
        }
    }

    // pageiterator.cpp: PageIterator::SetWordBlamerBundle.
    internal bool SetWordBlamerBundle(BlamerBundle? blamer_bundle)
    {
        if (it_.word() != null)
        {
            it_.word()!.blamer_bundle = blamer_bundle;
            return true;
        }
        else
        {
            return false;
        }
    }

    // globaldefs.h / errcode.h: ASSERT_HOST. A failure throws (upstream aborts the process).
    internal static void AssertHost(bool condition, string text)
    {
        if (!condition)
        {
            throw new TessErrorException("PageIterator: ASSERT_HOST(" + text + ") failed.");
        }
    }
}
