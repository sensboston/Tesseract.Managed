// Port of Tesseract 5.5.5 src/ccstruct/ocrrow.h and ocrrow.cpp: the text row (ROW).
//
// Not ported:
// - ROW::print: tprintf debug output.
// - ROW::plot (both overloads) and ROW::plot_baseline: ScrollView drawing, compiled out with
//   GRAPHICS_DISABLED.
// - The private deleted copy constructor and the destructor.
// Everything else is ported, including ROW::ROW(TO_ROW *row, int16_t kern, int16_t space).
//
// Notes on fidelity:
// - ROW_LIST is an ELIST (singly linked) upstream: IntrusiveForwardList here; the word list is an
//   ELIST2 (IntrusiveList).
// - ROW() = default zero initializes the members when the row is created with new ROW(); the
//   managed fields start at zero the same way, and the bound_box and baseline default
//   constructors run.
// - The friend tweak_row_baseline (textord) reads and writes baseline directly: internal here.
// - para_ is a reference to a PARA owned by the block's paragraph list.

using Tesseract.CCUtil;
using WERD_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.WERD>.Iterator;
using WERD_LIST = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.WERD>;

namespace Tesseract.CCStruct;

/// <summary>A row of words with its baseline spline.</summary>
internal sealed class ROW : IntrusiveForwardList<ROW>.Link
{
    private int kerning;                                  // inter char gap
    private int spacing;                                  // inter word gap
    private TBOX bound_box = new TBOX();                  // bounding box
    private float xheight;                                // height of line
    private float ascrise;                                // size of ascenders
    private float descdrop;                               //-size of descenders
    private float bodysize;                               // CJK character size. (equals to
                                                          // xheight+ascrise by default)
    private readonly WERD_LIST words = new WERD_LIST();   // words
    internal QSPLINE baseline = new QSPLINE();            // baseline spline

    // These get set after blocks have been determined.
    private bool has_drop_cap_;
    private short lmargin_; // Distance to left polyblock margin.
    private short rmargin_; // Distance to right polyblock margin.

    // This gets set during paragraph analysis.
    private PARA? para_; // Paragraph of which this row is part.

    // ocrrow.h: ROW::ROW() = default.
    internal ROW()
    {
    }

    // ocrrow.cpp: ROW::ROW(int32_t spline_size, int32_t *xstarts, double *coeffs, float x_height,
    //                      float ascenders, float descenders, int16_t kern, int16_t space).
    // Constructor to build a ROW. Only the stats stuff are given here. The words are added directly.
    internal ROW(int spline_size,   // no of segments
                 int[] xstarts,     // segment boundaries
                 double[] coeffs,   // coefficients
                 float x_height,    // line height
                 float ascenders,   // ascender size
                 float descenders,  // descender drop
                 short kern,        // char gap
                 short space)       // word gap
    {
        baseline = new QSPLINE(spline_size, xstarts, coeffs);
        para_ = null;
        kerning = kern; // just store stuff
        spacing = space;
        xheight = x_height;
        ascrise = ascenders;
        bodysize = 0.0f;
        descdrop = descenders;
        has_drop_cap_ = false;
        lmargin_ = 0;
        rmargin_ = 0;
    }

    // ocrrow.cpp: ROW::ROW(TO_ROW *to_row, int16_t kern, int16_t space).
    // Constructor to build a ROW. Only the stats stuff are given here. The words are added directly.
    internal ROW(TO_ROW to_row, // source row
                 short kern,    // char gap
                 short space)   // word gap
    {
        para_ = null;
        kerning = kern; // just store stuff
        spacing = space;
        xheight = to_row.xheight;
        bodysize = to_row.body_size;
        ascrise = to_row.ascrise;
        descdrop = to_row.descdrop;
        baseline.operator_assign(to_row.baseline);
        has_drop_cap_ = false;
        lmargin_ = 0;
        rmargin_ = 0;
    }

    // ocrrow.h: ROW::word_list. Get words.
    internal WERD_LIST word_list()
    {
        return words;
    }

    // ocrrow.h: ROW::base_line. Compute baseline at the position.
    internal float base_line(float xpos)
    {
        // get spline value
        return (float)baseline.y(xpos);
    }

    // ocrrow.h: ROW::x_height. Return x height.
    internal float x_height()
    {
        return xheight;
    }

    // ocrrow.h: ROW::set_x_height. Set x height.
    internal void set_x_height(float new_xheight)
    {
        xheight = new_xheight;
    }

    // ocrrow.h: ROW::kern. Return kerning.
    internal int kern()
    {
        return kerning;
    }

    // ocrrow.h: ROW::body_size. Return body size.
    internal float body_size()
    {
        return bodysize;
    }

    // ocrrow.h: ROW::set_body_size. Set body size.
    internal void set_body_size(float new_size)
    {
        bodysize = new_size;
    }

    // ocrrow.h: ROW::space. Return spacing.
    internal int space()
    {
        return spacing;
    }

    // ocrrow.h: ROW::ascenders. Return size.
    internal float ascenders()
    {
        return ascrise;
    }

    // ocrrow.h: ROW::descenders. Return size.
    internal float descenders()
    {
        return descdrop;
    }

    // ocrrow.h: ROW::bounding_box. Return bounding box.
    internal TBOX bounding_box()
    {
        return bound_box;
    }

    // ocrrow.cpp: ROW::restricted_bounding_box.
    // Returns the bounding box including the desired combination of upper and lower noise/diacritic
    // elements.
    internal TBOX restricted_bounding_box(bool upper_dots, bool lower_dots)
    {
        TBOX box = new TBOX();
        // This is a read-only iteration of the words in the row.
        WERD_IT it = new WERD_IT(words);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            box += it.Data().restricted_bounding_box(upper_dots, lower_dots);
        }
        return box;
    }

    // ocrrow.h: ROW::set_lmargin.
    internal void set_lmargin(short lmargin)
    {
        lmargin_ = lmargin;
    }

    // ocrrow.h: ROW::set_rmargin.
    internal void set_rmargin(short rmargin)
    {
        rmargin_ = rmargin;
    }

    // ocrrow.h: ROW::lmargin.
    internal short lmargin()
    {
        return lmargin_;
    }

    // ocrrow.h: ROW::rmargin.
    internal short rmargin()
    {
        return rmargin_;
    }

    // ocrrow.h: ROW::set_has_drop_cap.
    internal void set_has_drop_cap(bool has)
    {
        has_drop_cap_ = has;
    }

    // ocrrow.h: ROW::has_drop_cap.
    internal bool has_drop_cap()
    {
        return has_drop_cap_;
    }

    // ocrrow.h: ROW::set_para.
    internal void set_para(PARA? p)
    {
        para_ = p;
    }

    // ocrrow.h: ROW::para.
    internal PARA? para()
    {
        return para_;
    }

    // ocrrow.cpp: ROW::recalc_bounding_box. Set the bounding box correctly.
    internal void recalc_bounding_box()
    {
        WERD word;           // current word
        WERD_IT it = new WERD_IT(words); // words of ROW
        short left;          // of word
        short prev_left;     // old left

        if (!it.Empty())
        {
            word = it.Data();
            prev_left = word.bounding_box().left();
            it.Forward();
            while (!it.AtFirst())
            {
                word = it.Data();
                left = word.bounding_box().left();
                if (left < prev_left)
                {
                    it.MoveToFirst();
                    // words in BB order
                    it.Sort(WERD.word_comparator);
                    break;
                }
                prev_left = left;
                it.Forward();
            }
        }
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            word = it.Data();
            if (it.AtFirst())
            {
                word.set_flag(WERD_FLAGS.W_BOL, true);
            }
            else
            {
                // not start of line
                word.set_flag(WERD_FLAGS.W_BOL, false);
            }
            if (it.AtLast())
            {
                word.set_flag(WERD_FLAGS.W_EOL, true);
            }
            else
            {
                // not end of line
                word.set_flag(WERD_FLAGS.W_EOL, false);
            }
            // extend BB as reqd
            bound_box += word.bounding_box();
        }
    }

    // ocrrow.cpp: ROW::move. Reposition row by vector.
    internal void move(ICOORD vec)
    {
        WERD_IT it = new WERD_IT(words); // word iterator

        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            it.Data().move(vec);
        }

        bound_box.move(vec);
        baseline.move(vec);
    }

    // ocrrow.cpp: ROW::operator=.
    // Assign rows by duplicating the row structure but NOT the WERDLIST.
    internal ROW operator_assign(ROW source)
    {
        // this->ELIST<ROW>::LINK::operator=(source): the link of the target is reset.
        next = null;
        kerning = source.kerning;
        spacing = source.spacing;
        xheight = source.xheight;
        bodysize = source.bodysize;
        ascrise = source.ascrise;
        descdrop = source.descdrop;
        if (!words.Empty())
        {
            words.Clear();
        }
        baseline.operator_assign(source.baseline); // QSPLINES must do =
        bound_box = source.bound_box;
        has_drop_cap_ = source.has_drop_cap_;
        lmargin_ = source.lmargin_;
        rmargin_ = source.rmargin_;
        para_ = source.para_;
        return this;
    }
}
