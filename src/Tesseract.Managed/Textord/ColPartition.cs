// Port of Tesseract 5.5.5 src/textord/colpartition.h and colpartition.cpp, part 1 (M4.8): the class
// ColPartition, its constructors, box management, limits, types, tab keys, special blob densities,
// partner lists, Absorb, the overlap tests, the splits, the monospace leader test and the copies.
// Part 2 (ColPartition.Blocks.cs) holds the spacing, block and partner refinement code. The
// file-level constants and static functions are split the same way.
//
// Not ported:
// - Debug output: Print, PrintColors, BoxColor (ScrollView), every tprintf, the textord_debug_* and
//   TabFind::WithinTestRegion branches that only print. The debug parameters of OKMergeOverlap,
//   OKDiacriticMerge, CompatibleColumns and AddToColumnSetsIfUnique are dropped with them.
// - The destructor: it unlinks the partition from its partners' lists. Every upstream delete of a
//   partition happens with empty partner lists (Absorb moves them out first, SplitAt copies have
//   none), so the port does not need it and the garbage collector does the rest.
// - ColPartitionGrid is the M4.10 placeholder (ColPartitionGrid.cs): RefinePartners reaches it
//   through RefineTextPartnersByMerge only.
// - WidthCallback and TabFind::DifferentSizes come from TabFind.cs, a placeholder for M4.5.
//
// Notes on fidelity:
// - C++ int32 limits (INT32_MAX) are int.MaxValue. Coordinates that upstream stores as int16_t
//   (TBOX, ICOORD) are short here, and every narrowing is an explicit cast.
// - The C++ local `good_blob_score_` in SetRegionAndFlowTypesFromProjectionValue shadows the member
//   of the same name. The port keeps the shadow: the member is not updated by that function.
// - ASSERT_HOST failures throw TessErrorException (upstream aborts the process).
// - The partition owns its boxes only when owns_blobs_ is set; the flag is copied by ShallowCopy
//   as false, as upstream does.

using System;
using Leptonica;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_C_IT = Tesseract.CCUtil.ConsList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_CLIST = Tesseract.CCUtil.ConsList<Tesseract.CCStruct.BLOBNBOX>;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;
using C_OUTLINE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>;
using ICOORDELT_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>.Iterator;
using ICOORDELT_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>;
using ColPartition_C_IT = Tesseract.CCUtil.ConsList<Tesseract.Textord.ColPartition>.Iterator;
using ColPartition_CLIST = Tesseract.CCUtil.ConsList<Tesseract.Textord.ColPartition>;
using ColPartition_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.Textord.ColPartition>.Iterator;
using ColPartition_LIST = Tesseract.CCUtil.IntrusiveList<Tesseract.Textord.ColPartition>;
using BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>;
using BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>.Iterator;
using TO_BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>;
using TO_BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>.Iterator;
using WorkingPartSet_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.WorkingPartSet>;

namespace Tesseract.Textord;

// colpartition.h: kRGBRMSColors. Number of colors in the color1, color2 arrays.
// (Declared here with the class; the constant is used by ColPartitionSet as well.)

// colpartition.h: ColumnSpanningType. An enum to indicate how a partition sits on the columns.
// The order of flowing/heading/pullout must be kept consistent with PolyBlockType.
internal enum ColumnSpanningType
{
    CST_NOISE,   // Strictly between columns.
    CST_FLOWING, // Strictly within a single column.
    CST_HEADING, // Spans multiple columns.
    CST_PULLOUT, // Touches multiple columns, but doesn't span them.
    CST_COUNT,   // Number of entries.
}

/// <summary>
/// A partition of a horizontal slice of the page (colpartition.h: ColPartition). It starts out as a
/// collection of blobs at a particular y-coord in the grid, but ends up (after merging and uniquing)
/// as an approximate text line. ColPartitions are also used to hold a partitioning of the page into
/// columns.
/// </summary>
internal sealed partial class ColPartition : IntrusiveList<ColPartition>.Link, IBBox
{
    // colpartition.h: kRGBRMSColors.
    internal const int kRGBRMSColors = 4;

    // colpartition.cpp: kMaxSpacingDrift.
    private const double kMaxSpacingDrift = 1.0 / 72;
    // colpartition.cpp: kMaxTopSpacingFraction.
    private const double kMaxTopSpacingFraction = 0.25;
    // colpartition.cpp: kMaxSameBlockLineSpacing.
    private const double kMaxSameBlockLineSpacing = 3;
    // colpartition.cpp: kMaxSizeRatio.
    private const double kMaxSizeRatio = 1.5;
    // colpartition.cpp: kMaxLeaderGapFractionOfMax.
    private const double kMaxLeaderGapFractionOfMax = 0.25;
    // colpartition.cpp: kMaxLeaderGapFractionOfMin.
    private const double kMaxLeaderGapFractionOfMin = 0.5;
    // colpartition.cpp: kMinLeaderCount.
    private const int kMinLeaderCount = 5;
    // colpartition.cpp: kMinStrongTextValue.
    private const int kMinStrongTextValue = 6;
    // colpartition.cpp: kMinChainTextValue.
    private const int kMinChainTextValue = 3;
    // colpartition.cpp: kHorzStrongTextlineCount.
    private const int kHorzStrongTextlineCount = 8;
    // colpartition.cpp: kHorzStrongTextlineHeight.
    private const int kHorzStrongTextlineHeight = 10;
    // colpartition.cpp: kHorzStrongTextlineAspect.
    private const int kHorzStrongTextlineAspect = 5;
    // colpartition.cpp: kMaxBaselineError.
    private const double kMaxBaselineError = 0.4375;
    // colpartition.cpp: kMinBaselineCoverage.
    private const double kMinBaselineCoverage = 0.5;
    // colpartition.cpp: kMaxRMSColorNoise.
    private const int kMaxRMSColorNoise = 128;
    // colpartition.cpp: kMaxColorDistance.
    private const int kMaxColorDistance = 900;

    private int left_margin_ = 0;
    private int right_margin_ = 0;
    private TBOX bounding_box_ = new TBOX();
    private int median_bottom_ = 0;
    private int median_top_ = 0;
    private int median_height_ = 0;
    private int median_left_ = 0;
    private int median_right_ = 0;
    private int median_width_ = 0;
    private BlobRegionType blob_type_ = BlobRegionType.BRT_UNKNOWN;
    private BlobTextFlowType flow_ = BlobTextFlowType.BTFT_NONE; // Quality of text flow.
    private int good_blob_score_ = 0;
    private bool good_width_ = false;
    private bool good_column_ = false;
    private bool left_key_tab_ = false;
    private bool right_key_tab_ = false;
    private int left_key_ = 0;
    private int right_key_ = 0;
    private PolyBlockType type_ = PolyBlockType.PT_UNKNOWN;
    private ICOORD vertical_ = new ICOORD(0, 0);
    private readonly BLOBNBOX_CLIST boxes_ = new BLOBNBOX_CLIST();
    private readonly ColPartition_CLIST upper_partners_ = new ColPartition_CLIST();
    private readonly ColPartition_CLIST lower_partners_ = new ColPartition_CLIST();
    private WorkingPartSet? working_set_ = null;
    private ColPartitionSet? column_set_ = null;
    private bool last_add_was_vertical_ = false;
    private bool block_owned_ = false;
    private bool desperately_merged_ = false;
    private bool owns_blobs_ = true;
    private int first_column_ = -1;
    private int last_column_ = -1;
    private int side_step_ = 0;
    private int top_spacing_ = 0;
    private int bottom_spacing_ = 0;
    private ColPartition? nearest_neighbor_above_ = null;
    private ColPartition? nearest_neighbor_below_ = null;
    private int space_above_ = 0;
    private int space_below_ = 0;
    private int space_to_left_ = 0;
    private int space_to_right_ = 0;
    private readonly byte[] color1_ = new byte[kRGBRMSColors];
    private readonly byte[] color2_ = new byte[kRGBRMSColors];
    private readonly float[] special_blobs_densities_ = new float[(int)BlobSpecialTextType.BSTT_COUNT];
    private PolyBlockType type_before_table_ = PolyBlockType.PT_UNKNOWN;
    private bool inside_table_column_ = false;

    // colpartition.h: ColPartition::ColPartition() (only so that the class can be ELISTIZED).
    internal ColPartition()
    {
    }

    // colpartition.cpp: ColPartition::ColPartition.
    internal ColPartition(BlobRegionType blob_type, ICOORD vertical)
    {
        left_margin_ = -int.MaxValue;
        right_margin_ = int.MaxValue;
        median_bottom_ = int.MaxValue;
        median_top_ = -int.MaxValue;
        median_left_ = int.MaxValue;
        median_right_ = -int.MaxValue;
        blob_type_ = blob_type;
        vertical_ = vertical;
    }

    // colpartition.cpp: ColPartition::MakeLinePartition.
    internal static ColPartition MakeLinePartition(BlobRegionType blob_type, ICOORD vertical, int left,
                                                   int bottom, int right, int top)
    {
        ColPartition part = new ColPartition(blob_type, vertical);
        part.bounding_box_ = new TBOX((short)left, (short)bottom, (short)right, (short)top);
        part.median_bottom_ = bottom;
        part.median_top_ = top;
        part.median_height_ = top - bottom;
        part.median_left_ = left;
        part.median_right_ = right;
        part.median_width_ = right - left;
        part.left_key_ = part.BoxLeftKey();
        part.right_key_ = part.BoxRightKey();
        return part;
    }

    // colpartition.cpp: ColPartition::FakePartition.
    internal static ColPartition FakePartition(TBOX box, PolyBlockType block_type, BlobRegionType blob_type,
                                               BlobTextFlowType flow)
    {
        ColPartition part = new ColPartition(blob_type, new ICOORD(0, 1));
        part.set_type(block_type);
        part.set_flow(flow);
        part.AddBox(new BLOBNBOX(C_BLOB.FakeBlob(box)));
        part.set_left_margin(box.left());
        part.set_right_margin(box.right());
        part.SetBlobTypes();
        part.ComputeLimits();
        part.ClaimBoxes();
        return part;
    }

    // colpartition.cpp: ColPartition::MakeBigPartition.
    internal static ColPartition MakeBigPartition(BLOBNBOX box, ColPartition_LIST? big_part_list)
    {
        box.set_owner(null);
        ColPartition single = new ColPartition(BlobRegionType.BRT_UNKNOWN, new ICOORD(0, 1));
        single.set_flow(BlobTextFlowType.BTFT_NONE);
        single.AddBox(box);
        single.ComputeLimits();
        single.ClaimBoxes();
        single.SetBlobTypes();
        single.set_block_owned(true);
        if (big_part_list != null)
        {
            ColPartition_IT part_it = new ColPartition_IT(big_part_list);
            part_it.AddToEnd(single);
        }
        return single;
    }

    // Simple accessors (colpartition.h).
    public TBOX bounding_box() => bounding_box_;

    internal int left_margin() => left_margin_;

    internal void set_left_margin(int margin) => left_margin_ = margin;

    internal int right_margin() => right_margin_;

    internal void set_right_margin(int margin) => right_margin_ = margin;

    internal int median_top() => median_top_;

    internal int median_bottom() => median_bottom_;

    internal int median_left() => median_left_;

    internal int median_right() => median_right_;

    internal int median_height() => median_height_;

    internal void set_median_height(int height) => median_height_ = height;

    internal int median_width() => median_width_;

    internal void set_median_width(int width) => median_width_ = width;

    internal BlobRegionType blob_type() => blob_type_;

    internal void set_blob_type(BlobRegionType t) => blob_type_ = t;

    internal BlobTextFlowType flow() => flow_;

    internal void set_flow(BlobTextFlowType f) => flow_ = f;

    internal int good_blob_score() => good_blob_score_;

    internal bool good_width() => good_width_;

    internal bool good_column() => good_column_;

    internal bool left_key_tab() => left_key_tab_;

    internal int left_key() => left_key_;

    internal bool right_key_tab() => right_key_tab_;

    internal int right_key() => right_key_;

    internal PolyBlockType type() => type_;

    internal void set_type(PolyBlockType t) => type_ = t;

    internal BLOBNBOX_CLIST boxes() => boxes_;

    internal int boxes_count() => boxes_.Length();

    internal void set_vertical(ICOORD v) => vertical_ = v;

    internal ColPartition_CLIST upper_partners() => upper_partners_;

    internal ColPartition_CLIST lower_partners() => lower_partners_;

    internal void set_working_set(WorkingPartSet? working_set) => working_set_ = working_set;

    internal bool block_owned() => block_owned_;

    internal void set_block_owned(bool owned) => block_owned_ = owned;

    internal bool desperately_merged() => desperately_merged_;

    internal ColPartitionSet? column_set() => column_set_;

    internal void set_side_step(int step) => side_step_ = step;

    internal int bottom_spacing() => bottom_spacing_;

    internal void set_bottom_spacing(int spacing) => bottom_spacing_ = spacing;

    internal int top_spacing() => top_spacing_;

    internal void set_top_spacing(int spacing) => top_spacing_ = spacing;

    internal void set_table_type()
    {
        if (type_ != PolyBlockType.PT_TABLE)
        {
            type_before_table_ = type_;
            type_ = PolyBlockType.PT_TABLE;
        }
    }

    internal void clear_table_type()
    {
        if (type_ == PolyBlockType.PT_TABLE)
        {
            type_ = type_before_table_;
        }
    }

    internal bool inside_table_column() => inside_table_column_;

    internal void set_inside_table_column(bool val) => inside_table_column_ = val;

    internal ColPartition? nearest_neighbor_above() => nearest_neighbor_above_;

    internal void set_nearest_neighbor_above(ColPartition? part) => nearest_neighbor_above_ = part;

    internal ColPartition? nearest_neighbor_below() => nearest_neighbor_below_;

    internal void set_nearest_neighbor_below(ColPartition? part) => nearest_neighbor_below_ = part;

    internal int space_above() => space_above_;

    internal void set_space_above(int space) => space_above_ = space;

    internal int space_below() => space_below_;

    internal void set_space_below(int space) => space_below_ = space;

    internal int space_to_left() => space_to_left_;

    internal void set_space_to_left(int space) => space_to_left_ = space;

    internal int space_to_right() => space_to_right_;

    internal void set_space_to_right(int space) => space_to_right_ = space;

    internal byte[] color1() => color1_;

    internal byte[] color2() => color2_;

    internal bool owns_blobs() => owns_blobs_;

    // colpartition.h: ColPartition::set_owns_blobs.
    internal void set_owns_blobs(bool owns_blobs)
    {
        // Do NOT change ownership flag when there are blobs in the list.
        // Immediately set the ownership flag when creating copies.
        AssertHost(boxes_.Empty());
        owns_blobs_ = owns_blobs;
    }

    // colpartition.h: ColPartition::MidY.
    internal int MidY() => (bounding_box_.top() + bounding_box_.bottom()) / 2;

    // colpartition.h: ColPartition::MedianY.
    internal int MedianY() => (median_top_ + median_bottom_) / 2;

    // colpartition.h: ColPartition::MidX.
    internal int MidX() => (bounding_box_.left() + bounding_box_.right()) / 2;

    // colpartition.h: ColPartition::SortKey.
    internal int SortKey(int x, int y) => TabVector.SortKey(vertical_, x, y);

    // colpartition.h: ColPartition::XAtY.
    internal int XAtY(int sort_key, int y) => TabVector.XAtY(vertical_, sort_key, y);

    // colpartition.h: ColPartition::KeyWidth.
    internal int KeyWidth(int left_key, int right_key) => (right_key - left_key) / vertical_.y();

    // colpartition.h: ColPartition::ColumnWidth.
    internal int ColumnWidth() => KeyWidth(left_key_, right_key_);

    // colpartition.h: ColPartition::BoxLeftKey.
    internal int BoxLeftKey() => SortKey(bounding_box_.left(), MidY());

    // colpartition.h: ColPartition::BoxRightKey.
    internal int BoxRightKey() => SortKey(bounding_box_.right(), MidY());

    // colpartition.h: ColPartition::LeftAtY.
    internal int LeftAtY(int y) => XAtY(left_key_, y);

    // colpartition.h: ColPartition::RightAtY.
    internal int RightAtY(int y) => XAtY(right_key_, y);

    // colpartition.h: ColPartition::IsLeftOf.
    internal bool IsLeftOf(ColPartition other) => bounding_box_.right() < other.bounding_box_.right();

    // colpartition.h: ColPartition::ColumnContains.
    internal bool ColumnContains(int x, int y) => LeftAtY(y) - 1 <= x && x <= RightAtY(y) + 1;

    // colpartition.h: ColPartition::IsEmpty.
    internal bool IsEmpty() => boxes_.Empty();

    // colpartition.h: ColPartition::IsSingleton.
    internal bool IsSingleton() => boxes_.Singleton();

    // colpartition.h: ColPartition::HOverlaps.
    internal bool HOverlaps(ColPartition other) => bounding_box_.x_overlap(other.bounding_box_);

    // colpartition.h: ColPartition::VOverlaps.
    internal bool VOverlaps(ColPartition other) => bounding_box_.y_gap(other.bounding_box_) < 0;

    // colpartition.h: ColPartition::VCoreOverlap.
    // WARNING! Only makes sense on horizontal partitions!
    internal int VCoreOverlap(ColPartition other)
    {
        if (median_bottom_ == int.MaxValue || other.median_bottom_ == int.MaxValue)
        {
            return 0;
        }
        return Math.Min(median_top_, other.median_top_) - Math.Max(median_bottom_, other.median_bottom_);
    }

    // colpartition.h: ColPartition::HCoreOverlap.
    // WARNING! Only makes sense on vertical partitions!
    internal int HCoreOverlap(ColPartition other)
    {
        return Math.Min(median_right_, other.median_right_) - Math.Max(median_left_, other.median_left_);
    }

    // colpartition.h: ColPartition::VSignificantCoreOverlap.
    // WARNING! Only makes sense on horizontal partitions!
    internal bool VSignificantCoreOverlap(ColPartition other)
    {
        if (median_bottom_ == int.MaxValue || other.median_bottom_ == int.MaxValue)
        {
            return false;
        }
        int overlap = VCoreOverlap(other);
        int height = Math.Min(median_top_ - median_bottom_, other.median_top_ - other.median_bottom_);
        return overlap * 3 > height;
    }

    // colpartition.h: ColPartition::WithinSameMargins.
    internal bool WithinSameMargins(ColPartition other)
    {
        return left_margin_ <= other.bounding_box_.left() && bounding_box_.left() >= other.left_margin_ &&
               bounding_box_.right() <= other.right_margin_ && right_margin_ >= other.bounding_box_.right();
    }

    // colpartition.h: ColPartition::TypesMatch.
    // Lines never match anything, as they should never be merged or chained.
    internal bool TypesMatch(ColPartition other) => TypesMatch(blob_type_, other.blob_type_);

    // colpartition.h: ColPartition::TypesMatch (static).
    internal static bool TypesMatch(BlobRegionType type1, BlobRegionType type2)
    {
        return (type1 == type2 || type1 == BlobRegionType.BRT_UNKNOWN || type2 == BlobRegionType.BRT_UNKNOWN) &&
               !BLOBNBOX.IsLineType(type1) && !BLOBNBOX.IsLineType(type2);
    }

    // colpartition.h: ColPartition::TypesSimilar.
    // Returns true if the types are similar to each other.
    internal static bool TypesSimilar(PolyBlockType type1, PolyBlockType type2)
    {
        return type1 == type2 || (type1 == PolyBlockType.PT_FLOWING_TEXT && type2 == PolyBlockType.PT_INLINE_EQUATION) ||
               (type2 == PolyBlockType.PT_FLOWING_TEXT && type1 == PolyBlockType.PT_INLINE_EQUATION);
    }

    // colpartition.h: ColPartition::IsLineType.
    internal bool IsLineType() => PolyBlockTypes.PTIsLineType(type_);

    // colpartition.h: ColPartition::IsImageType.
    internal bool IsImageType() => PolyBlockTypes.PTIsImageType(type_);

    // colpartition.h: ColPartition::IsTextType.
    internal bool IsTextType() => PolyBlockTypes.PTIsTextType(type_);

    // colpartition.h: ColPartition::IsPulloutType.
    internal bool IsPulloutType() => PolyBlockTypes.PTIsPulloutType(type_);

    // colpartition.h: ColPartition::IsVerticalType.
    internal bool IsVerticalType() => blob_type_ == BlobRegionType.BRT_VERT_TEXT || blob_type_ == BlobRegionType.BRT_VLINE;

    // colpartition.h: ColPartition::IsHorizontalType.
    internal bool IsHorizontalType() => blob_type_ == BlobRegionType.BRT_TEXT || blob_type_ == BlobRegionType.BRT_HLINE;

    // colpartition.h: ColPartition::IsUnMergeableType.
    internal bool IsUnMergeableType() => BLOBNBOX.UnMergeableType(blob_type_) || type_ == PolyBlockType.PT_NOISE;

    // colpartition.h: ColPartition::IsVerticalLine.
    internal bool IsVerticalLine() => IsVerticalType() && IsLineType();

    // colpartition.h: ColPartition::IsHorizontalLine.
    internal bool IsHorizontalLine() => IsHorizontalType() && IsLineType();

    // colpartition.cpp: ColPartition::AddBox.
    internal void AddBox(BLOBNBOX bbox)
    {
        TBOX box = bbox.bounding_box();
        if (boxes_.Empty())
        {
            bounding_box_ = box;
        }
        else
        {
            bounding_box_ += box;
        }
        if (IsVerticalType())
        {
            if (!last_add_was_vertical_)
            {
                boxes_.Sort(BBGridSorts.SortByBoxBottom<BLOBNBOX>);
                last_add_was_vertical_ = true;
            }
            boxes_.AddSorted(BBGridSorts.SortByBoxBottom<BLOBNBOX>, true, bbox);
        }
        else
        {
            if (last_add_was_vertical_)
            {
                boxes_.Sort(BBGridSorts.SortByBoxLeft<BLOBNBOX>);
                last_add_was_vertical_ = false;
            }
            boxes_.AddSorted(BBGridSorts.SortByBoxLeft<BLOBNBOX>, true, bbox);
        }
        if (!left_key_tab_)
        {
            left_key_ = BoxLeftKey();
        }
        if (!right_key_tab_)
        {
            right_key_ = BoxRightKey();
        }
    }

    // colpartition.cpp: ColPartition::RemoveBox.
    internal void RemoveBox(BLOBNBOX box)
    {
        BLOBNBOX_C_IT bb_it = new BLOBNBOX_C_IT(boxes_);
        for (bb_it.MarkCyclePt(); !bb_it.CycledList(); bb_it.Forward())
        {
            if (box == bb_it.Data())
            {
                bb_it.Extract();
                ComputeLimits();
                return;
            }
        }
    }

    // colpartition.cpp: ColPartition::BiggestBox.
    internal BLOBNBOX? BiggestBox()
    {
        BLOBNBOX? biggest = null;
        BLOBNBOX_C_IT bb_it = new BLOBNBOX_C_IT(boxes_);
        for (bb_it.MarkCyclePt(); !bb_it.CycledList(); bb_it.Forward())
        {
            BLOBNBOX bbox = bb_it.Data();
            if (IsVerticalType())
            {
                if (biggest == null || bbox.bounding_box().width() > biggest.bounding_box().width())
                {
                    biggest = bbox;
                }
            }
            else
            {
                if (biggest == null || bbox.bounding_box().height() > biggest.bounding_box().height())
                {
                    biggest = bbox;
                }
            }
        }
        return biggest;
    }

    // colpartition.cpp: ColPartition::BoundsWithoutBox.
    internal TBOX BoundsWithoutBox(BLOBNBOX box)
    {
        TBOX result = new TBOX();
        BLOBNBOX_C_IT bb_it = new BLOBNBOX_C_IT(boxes_);
        for (bb_it.MarkCyclePt(); !bb_it.CycledList(); bb_it.Forward())
        {
            if (box != bb_it.Data())
            {
                result += bb_it.Data().bounding_box();
            }
        }
        return result;
    }

    // colpartition.cpp: ColPartition::ClaimBoxes.
    internal void ClaimBoxes()
    {
        BLOBNBOX_C_IT bb_it = new BLOBNBOX_C_IT(boxes_);
        for (bb_it.MarkCyclePt(); !bb_it.CycledList(); bb_it.Forward())
        {
            BLOBNBOX bblob = bb_it.Data();
            ColPartition? other = bblob.owner();
            if (other == null)
            {
                bblob.set_owner(this);
            }
            else
            {
                AssertHost(other == this);
            }
        }
    }

    // colpartition.cpp: ColPartition::~ColPartition. The visible part of "delete part": the
    // partition is removed from the partner lists of all its partners. The garbage collector
    // releases the object itself.
    internal void Destroy()
    {
        ColPartition_C_IT it = new ColPartition_C_IT(upper_partners_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            it.Data().RemovePartner(false, this);
        }
        it = new ColPartition_C_IT(lower_partners_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            it.Data().RemovePartner(true, this);
        }
    }

    // colpartition.cpp: ColPartition::DisownBoxes.
    internal void DisownBoxes()
    {
        BLOBNBOX_C_IT bb_it = new BLOBNBOX_C_IT(boxes_);
        for (bb_it.MarkCyclePt(); !bb_it.CycledList(); bb_it.Forward())
        {
            BLOBNBOX bblob = bb_it.Data();
            AssertHost(bblob.owner() == this || bblob.owner() == null);
            bblob.set_owner(null);
        }
    }

    // colpartition.cpp: ColPartition::DisownBoxesNoAssert.
    internal void DisownBoxesNoAssert()
    {
        BLOBNBOX_C_IT bb_it = new BLOBNBOX_C_IT(boxes_);
        for (bb_it.MarkCyclePt(); !bb_it.CycledList(); bb_it.Forward())
        {
            BLOBNBOX bblob = bb_it.Data();
            if (bblob.owner() == this)
            {
                bblob.set_owner(null);
            }
        }
    }

    // colpartition.cpp: ColPartition::ReleaseNonLeaderBoxes.
    internal bool ReleaseNonLeaderBoxes()
    {
        BLOBNBOX_C_IT bb_it = new BLOBNBOX_C_IT(boxes_);
        for (bb_it.MarkCyclePt(); !bb_it.CycledList(); bb_it.Forward())
        {
            BLOBNBOX bblob = bb_it.Data();
            if (bblob.flow() != BlobTextFlowType.BTFT_LEADER)
            {
                if (bblob.owner() == this)
                {
                    bblob.set_owner(null);
                }
                bb_it.Extract();
            }
        }
        if (bb_it.Empty())
        {
            return false;
        }
        flow_ = BlobTextFlowType.BTFT_LEADER;
        ComputeLimits();
        return true;
    }

    // colpartition.cpp: ColPartition::DeleteBoxes.
    internal void DeleteBoxes()
    {
        for (BLOBNBOX_C_IT bb_it = new BLOBNBOX_C_IT(boxes_); !bb_it.Empty(); bb_it.Forward())
        {
            BLOBNBOX bblob = bb_it.Extract()!;
            bblob.remove_cblob();
        }
    }

    // colpartition.cpp: ColPartition::ReflectInYAxis.
    internal void ReflectInYAxis()
    {
        BLOBNBOX_CLIST reversed_boxes = new BLOBNBOX_CLIST();
        BLOBNBOX_C_IT reversed_it = new BLOBNBOX_C_IT(reversed_boxes);
        BLOBNBOX_C_IT bb_it = new BLOBNBOX_C_IT(boxes_);
        for (bb_it.MarkCyclePt(); !bb_it.CycledList(); bb_it.Forward())
        {
            reversed_it.AddBeforeThenMove(bb_it.Extract()!);
        }
        bb_it.AddListAfter(reversed_boxes);
        AssertHost(!left_key_tab_ && !right_key_tab_);
        int tmp = left_margin_;
        left_margin_ = -right_margin_;
        right_margin_ = -tmp;
        ComputeLimits();
    }

    // colpartition.cpp: ColPartition::IsLegal.
    internal bool IsLegal()
    {
        if (bounding_box_.left() > bounding_box_.right())
        {
            return false;
        }
        if (left_margin_ > bounding_box_.left() || right_margin_ < bounding_box_.right())
        {
            return false;
        }
        if (left_key_ > BoxLeftKey() || right_key_ < BoxRightKey())
        {
            return false;
        }
        return true;
    }

    // colpartition.cpp: kColumnWidthFactor is tabfind.h (used by MatchingColumns).
    private const int kColumnWidthFactor = 20;

    // colpartition.cpp: ColPartition::MatchingColumns.
    internal bool MatchingColumns(ColPartition other)
    {
        int y = (MidY() + other.MidY()) / 2;
        if (!NearlyEqual(other.LeftAtY(y) / kColumnWidthFactor, LeftAtY(y) / kColumnWidthFactor, 1))
        {
            return false;
        }
        if (!NearlyEqual(other.RightAtY(y) / kColumnWidthFactor, RightAtY(y) / kColumnWidthFactor, 1))
        {
            return false;
        }
        return true;
    }

    // colpartition.cpp: ColPartition::MatchingTextColor.
    internal bool MatchingTextColor(ColPartition other)
    {
        if (color1_[L.L_ALPHA_CHANNEL] > kMaxRMSColorNoise && other.color1_[L.L_ALPHA_CHANNEL] > kMaxRMSColorNoise)
        {
            return false;
        }
        double d_this1_o = ImageFind.ColorDistanceFromLine(other.color1_, other.color2_, color1_);
        double d_this2_o = ImageFind.ColorDistanceFromLine(other.color1_, other.color2_, color2_);
        double d_o1_this = ImageFind.ColorDistanceFromLine(color1_, color2_, other.color1_);
        double d_o2_this = ImageFind.ColorDistanceFromLine(color1_, color2_, other.color2_);
        return d_this1_o < kMaxColorDistance && d_this2_o < kMaxColorDistance && d_o1_this < kMaxColorDistance &&
               d_o2_this < kMaxColorDistance;
    }

    // colpartition.cpp: ColPartition::MatchingSizes.
    internal bool MatchingSizes(ColPartition other)
    {
        if (blob_type_ == BlobRegionType.BRT_VERT_TEXT || other.blob_type_ == BlobRegionType.BRT_VERT_TEXT)
        {
            return !TabFind.DifferentSizes(median_width_, other.median_width_);
        }
        else
        {
            return !TabFind.DifferentSizes(median_height_, other.median_height_);
        }
    }

    // colpartition.cpp: ColPartition::ConfirmNoTabViolation.
    internal bool ConfirmNoTabViolation(ColPartition other)
    {
        if (bounding_box_.right() < other.bounding_box_.left() && bounding_box_.right() < other.LeftBlobRule())
        {
            return false;
        }
        if (other.bounding_box_.right() < bounding_box_.left() && other.bounding_box_.right() < LeftBlobRule())
        {
            return false;
        }
        if (bounding_box_.left() > other.bounding_box_.right() && bounding_box_.left() > other.RightBlobRule())
        {
            return false;
        }
        if (other.bounding_box_.left() > bounding_box_.right() && other.bounding_box_.left() > RightBlobRule())
        {
            return false;
        }
        return true;
    }

    // colpartition.cpp: ColPartition::MatchingStrokeWidth.
    internal bool MatchingStrokeWidth(ColPartition other, double fractional_tolerance, double constant_tolerance)
    {
        int match_count = 0;
        int nonmatch_count = 0;
        BLOBNBOX_C_IT box_it = new BLOBNBOX_C_IT(boxes_);
        BLOBNBOX_C_IT other_it = new BLOBNBOX_C_IT(other.boxes_);
        box_it.MarkCyclePt();
        other_it.MarkCyclePt();
        while (!box_it.CycledList() && !other_it.CycledList())
        {
            if (box_it.Data().MatchingStrokeWidth(other_it.Data(), fractional_tolerance, constant_tolerance))
            {
                ++match_count;
            }
            else
            {
                ++nonmatch_count;
            }
            box_it.Forward();
            other_it.Forward();
        }
        return match_count > nonmatch_count;
    }

    // colpartition.cpp: ColPartition::OKDiacriticMerge.
    internal bool OKDiacriticMerge(ColPartition candidate)
    {
        BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(boxes_);
        int min_top = int.MaxValue;
        int max_bottom = -int.MaxValue;
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            BLOBNBOX blob = it.Data();
            if (!blob.IsDiacritic())
            {
                return false;
            }
            if (blob.base_char_top() < min_top)
            {
                min_top = blob.base_char_top();
            }
            if (blob.base_char_bottom() > max_bottom)
            {
                max_bottom = blob.base_char_bottom();
            }
        }
        return min_top > candidate.median_bottom_ && max_bottom < candidate.median_top_;
    }

    // colpartition.cpp: ColPartition::SetLeftTab.
    internal void SetLeftTab(TabVector? tab_vector)
    {
        if (tab_vector != null)
        {
            left_key_ = tab_vector.sort_key();
            left_key_tab_ = left_key_ <= BoxLeftKey();
        }
        else
        {
            left_key_tab_ = false;
        }
        if (!left_key_tab_)
        {
            left_key_ = BoxLeftKey();
        }
    }

    // colpartition.cpp: ColPartition::SetRightTab.
    internal void SetRightTab(TabVector? tab_vector)
    {
        if (tab_vector != null)
        {
            right_key_ = tab_vector.sort_key();
            right_key_tab_ = right_key_ >= BoxRightKey();
        }
        else
        {
            right_key_tab_ = false;
        }
        if (!right_key_tab_)
        {
            right_key_ = BoxRightKey();
        }
    }

    // colpartition.cpp: ColPartition::CopyLeftTab.
    internal void CopyLeftTab(ColPartition src, bool take_box)
    {
        left_key_tab_ = take_box ? false : src.left_key_tab_;
        if (left_key_tab_)
        {
            left_key_ = src.left_key_;
        }
        else
        {
            bounding_box_.set_left(XAtY(src.BoxLeftKey(), MidY()));
            left_key_ = BoxLeftKey();
        }
        if (left_margin_ > bounding_box_.left())
        {
            left_margin_ = src.left_margin_;
        }
    }

    // colpartition.cpp: ColPartition::CopyRightTab.
    internal void CopyRightTab(ColPartition src, bool take_box)
    {
        right_key_tab_ = take_box ? false : src.right_key_tab_;
        if (right_key_tab_)
        {
            right_key_ = src.right_key_;
        }
        else
        {
            bounding_box_.set_right(XAtY(src.BoxRightKey(), MidY()));
            right_key_ = BoxRightKey();
        }
        if (right_margin_ < bounding_box_.right())
        {
            right_margin_ = src.right_margin_;
        }
    }

    // colpartition.cpp: ColPartition::LeftBlobRule.
    internal int LeftBlobRule()
    {
        BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(boxes_);
        return it.Data().left_rule();
    }

    // colpartition.cpp: ColPartition::RightBlobRule.
    internal int RightBlobRule()
    {
        BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(boxes_);
        it.MoveToLast();
        return it.Data().right_rule();
    }

    // colpartition.cpp: ColPartition::SpecialBlobsDensity.
    internal float SpecialBlobsDensity(BlobSpecialTextType type)
    {
        AssertHost((int)type < (int)BlobSpecialTextType.BSTT_COUNT);
        return special_blobs_densities_[(int)type];
    }

    // colpartition.cpp: ColPartition::SpecialBlobsCount.
    internal int SpecialBlobsCount(BlobSpecialTextType type)
    {
        AssertHost((int)type < (int)BlobSpecialTextType.BSTT_COUNT);
        BLOBNBOX_C_IT blob_it = new BLOBNBOX_C_IT(boxes_);
        int count = 0;
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            BlobSpecialTextType blob_type = blob.special_text_type();
            if (blob_type == type)
            {
                count++;
            }
        }
        return count;
    }

    // colpartition.cpp: ColPartition::SetSpecialBlobsDensity.
    internal void SetSpecialBlobsDensity(BlobSpecialTextType type, float density)
    {
        AssertHost((int)type < (int)BlobSpecialTextType.BSTT_COUNT);
        special_blobs_densities_[(int)type] = density;
    }

    // colpartition.cpp: ColPartition::ComputeSpecialBlobsDensity.
    internal void ComputeSpecialBlobsDensity()
    {
        Array.Clear(special_blobs_densities_, 0, special_blobs_densities_.Length);
        if (boxes_.Empty())
        {
            return;
        }
        BLOBNBOX_C_IT blob_it = new BLOBNBOX_C_IT(boxes_);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            BlobSpecialTextType type = blob.special_text_type();
            special_blobs_densities_[(int)type]++;
        }
        for (int i = 0; i < special_blobs_densities_.Length; ++i)
        {
            special_blobs_densities_[i] /= boxes_.Length();
        }
    }

    // colpartition.cpp: ColPartition::AddPartner.
    internal void AddPartner(bool upper, ColPartition partner)
    {
        if (upper)
        {
            partner.lower_partners_.AddSorted(BBGridSorts.SortByBoxLeft<ColPartition>, true, this);
            upper_partners_.AddSorted(BBGridSorts.SortByBoxLeft<ColPartition>, true, partner);
        }
        else
        {
            partner.upper_partners_.AddSorted(BBGridSorts.SortByBoxLeft<ColPartition>, true, this);
            lower_partners_.AddSorted(BBGridSorts.SortByBoxLeft<ColPartition>, true, partner);
        }
    }

    // colpartition.cpp: ColPartition::RemovePartner.
    internal void RemovePartner(bool upper, ColPartition partner)
    {
        ColPartition_C_IT it = new ColPartition_C_IT(upper ? upper_partners_ : lower_partners_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            if (it.Data() == partner)
            {
                it.Extract();
                break;
            }
        }
    }

    // colpartition.cpp: ColPartition::SingletonPartner.
    internal ColPartition? SingletonPartner(bool upper)
    {
        ColPartition_CLIST partners = upper ? upper_partners_ : lower_partners_;
        if (!partners.Singleton())
        {
            return null;
        }
        ColPartition_C_IT it = new ColPartition_C_IT(partners);
        return it.Data();
    }

    // colpartition.cpp: ColPartition::Absorb.
    // The width callback may be null, as in the upstream call from RefineTextPartnersByMerge.
    internal void Absorb(ColPartition other, WidthCallback? cb)
    {
        AssertHost(owns_blobs() == other.owns_blobs());
        Array.Clear(special_blobs_densities_, 0, special_blobs_densities_.Length);
        for (int type = 0; type < (int)BlobSpecialTextType.BSTT_COUNT; ++type)
        {
            int w1 = boxes_.Length();
            int w2 = other.boxes_.Length();
            float new_val = special_blobs_densities_[type] * (float)w1 +
                            other.special_blobs_densities_[type] * (float)w2;
            if (w1 == 0 || w2 == 0)
            {
                AssertHost(w1 + w2 > 0);
                special_blobs_densities_[type] = new_val / (float)(w1 + w2);
            }
        }
        BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(boxes_);
        BLOBNBOX_C_IT it2 = new BLOBNBOX_C_IT(other.boxes_);
        for (; !it2.Empty(); it2.Forward())
        {
            BLOBNBOX bbox2 = it2.Extract()!;
            ColPartition? prev_owner = bbox2.owner();
            if (prev_owner != other && prev_owner != null)
            {
                continue;
            }
            AssertHost(prev_owner == other || prev_owner == null);
            if (prev_owner == other)
            {
                bbox2.set_owner(this);
            }
            it.AddToEnd(bbox2);
        }
        left_margin_ = Math.Min(left_margin_, other.left_margin_);
        right_margin_ = Math.Max(right_margin_, other.right_margin_);
        if (other.left_key_ < left_key_)
        {
            left_key_ = other.left_key_;
            left_key_tab_ = other.left_key_tab_;
        }
        if (other.right_key_ > right_key_)
        {
            right_key_ = other.right_key_;
            right_key_tab_ = other.right_key_tab_;
        }
        if (!BlobBoxFunctions.DominatesInMerge(flow_, other.flow_))
        {
            flow_ = other.flow_;
            blob_type_ = other.blob_type_;
        }
        SetBlobTypes();
        if (IsVerticalType())
        {
            boxes_.Sort(BBGridSorts.SortByBoxBottom<BLOBNBOX>);
            last_add_was_vertical_ = true;
        }
        else
        {
            boxes_.Sort(BBGridSorts.SortByBoxLeft<BLOBNBOX>);
            last_add_was_vertical_ = false;
        }
        ComputeLimits();
        for (int upper = 0; upper < 2; ++upper)
        {
            ColPartition_CLIST partners = new ColPartition_CLIST();
            ColPartition_C_IT part_it = new ColPartition_C_IT(partners);
            part_it.AddListAfter(upper != 0 ? other.upper_partners_ : other.lower_partners_);
            for (part_it.MoveToFirst(); !part_it.Empty(); part_it.Forward())
            {
                ColPartition partner = part_it.Extract()!;
                partner.RemovePartner(upper == 0, other);
                partner.RemovePartner(upper == 0, this);
                partner.AddPartner(upper == 0, this);
            }
        }
        if (cb != null)
        {
            SetColumnGoodness(cb);
        }
    }

    // colpartition.cpp: ColPartition::OKMergeOverlap.
    internal bool OKMergeOverlap(ColPartition merge1, ColPartition merge2, int ok_box_overlap)
    {
        if (IsVerticalType() || merge1.IsVerticalType() || merge2.IsVerticalType())
        {
            return false;
        }
        if (!merge1.VSignificantCoreOverlap(merge2))
        {
            return false;
        }
        TBOX merged_box = merge1.bounding_box();
        merged_box += merge2.bounding_box();
        if (merged_box.bottom() < median_top_ && merged_box.top() > median_bottom_ &&
            merged_box.bottom() < bounding_box_.top() - ok_box_overlap &&
            merged_box.top() > bounding_box_.bottom() + ok_box_overlap)
        {
            return false;
        }
        return true;
    }

    // colpartition.cpp: ColPartition::OverlapSplitBlob.
    internal BLOBNBOX? OverlapSplitBlob(TBOX box)
    {
        if (boxes_.Empty() || boxes_.Singleton())
        {
            return null;
        }
        BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(boxes_);
        TBOX left_box = it.Data().bounding_box();
        for (it.Forward(); !it.AtFirst(); it.Forward())
        {
            BLOBNBOX bbox = it.Data();
            left_box += bbox.bounding_box();
            if (left_box.overlap(box))
            {
                return bbox;
            }
        }
        return null;
    }

    // colpartition.cpp: ColPartition::SplitAtBlob.
    internal ColPartition? SplitAtBlob(BLOBNBOX split_blob)
    {
        ColPartition split_part = ShallowCopy();
        split_part.set_owns_blobs(owns_blobs());
        BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(boxes_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            BLOBNBOX bbox = it.Data();
            ColPartition? prev_owner = bbox.owner();
            AssertHost(!owns_blobs() || prev_owner == this || prev_owner == null);
            if (bbox == split_blob || !split_part.boxes_.Empty())
            {
                split_part.AddBox(it.Extract()!);
                if (owns_blobs() && prev_owner != null)
                {
                    bbox.set_owner(split_part);
                }
            }
        }
        AssertHost(!it.Empty());
        if (split_part.IsEmpty())
        {
            return null;
        }
        right_key_tab_ = false;
        split_part.left_key_tab_ = false;
        ComputeLimits();
        split_part.ComputeLimits();
        return split_part;
    }

    // colpartition.cpp: ColPartition::SplitAt.
    internal ColPartition? SplitAt(int split_x)
    {
        if (split_x <= bounding_box_.left() || split_x >= bounding_box_.right())
        {
            return null;
        }
        ColPartition split_part = ShallowCopy();
        split_part.set_owns_blobs(owns_blobs());
        BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(boxes_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            BLOBNBOX bbox = it.Data();
            ColPartition? prev_owner = bbox.owner();
            AssertHost(!owns_blobs() || prev_owner == this || prev_owner == null);
            TBOX box = bbox.bounding_box();
            if (box.left() >= split_x)
            {
                split_part.AddBox(it.Extract()!);
                if (owns_blobs() && prev_owner != null)
                {
                    bbox.set_owner(split_part);
                }
            }
        }
        if (it.Empty())
        {
            it.AddListAfter(split_part.boxes_);
        }
        AssertHost(!it.Empty());
        if (split_part.IsEmpty())
        {
            return null;
        }
        right_key_tab_ = false;
        split_part.left_key_tab_ = false;
        right_margin_ = split_x;
        split_part.left_margin_ = split_x;
        ComputeLimits();
        split_part.ComputeLimits();
        return split_part;
    }

    // colpartition.cpp: ColPartition::ComputeLimits.
    internal void ComputeLimits()
    {
        bounding_box_ = new TBOX();
        BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(boxes_);
        BLOBNBOX? bbox = null;
        int non_leader_count = 0;
        if (it.Empty())
        {
            bounding_box_.set_left(left_margin_);
            bounding_box_.set_right(right_margin_);
            bounding_box_.set_bottom(0);
            bounding_box_.set_top(0);
        }
        else
        {
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                bbox = it.Data();
                bounding_box_ += bbox.bounding_box();
                if (bbox.flow() != BlobTextFlowType.BTFT_LEADER)
                {
                    ++non_leader_count;
                }
            }
        }
        if (!left_key_tab_)
        {
            left_key_ = BoxLeftKey();
        }
        if (!right_key_tab_)
        {
            right_key_ = BoxRightKey();
        }
        if (it.Empty())
        {
            return;
        }
        if (IsImageType() || blob_type() == BlobRegionType.BRT_RECTIMAGE || blob_type() == BlobRegionType.BRT_POLYIMAGE)
        {
            median_top_ = bounding_box_.top();
            median_bottom_ = bounding_box_.bottom();
            median_height_ = bounding_box_.height();
            median_left_ = bounding_box_.left();
            median_right_ = bounding_box_.right();
            median_width_ = bounding_box_.width();
        }
        else
        {
            STATS top_stats = new STATS(bounding_box_.bottom(), bounding_box_.top());
            STATS bottom_stats = new STATS(bounding_box_.bottom(), bounding_box_.top());
            STATS height_stats = new STATS(0, bounding_box_.height());
            STATS left_stats = new STATS(bounding_box_.left(), bounding_box_.right());
            STATS right_stats = new STATS(bounding_box_.left(), bounding_box_.right());
            STATS width_stats = new STATS(0, bounding_box_.width());
            long total_area = 0;
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                total_area += it.Data().bounding_box().area();
            }
            int area_divisor = (int)(total_area / int.MaxValue) + 1;
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                bbox = it.Data();
                if (non_leader_count == 0 || bbox.flow() != BlobTextFlowType.BTFT_LEADER)
                {
                    TBOX box = bbox.bounding_box();
                    int area = box.area() / area_divisor;
                    top_stats.add(box.top(), area);
                    bottom_stats.add(box.bottom(), area);
                    height_stats.add(box.height(), area);
                    left_stats.add(box.left(), area);
                    right_stats.add(box.right(), area);
                    width_stats.add(box.width(), area);
                }
            }
            median_top_ = (int)(top_stats.median() + 0.5);
            median_bottom_ = (int)(bottom_stats.median() + 0.5);
            median_height_ = (int)(height_stats.median() + 0.5);
            median_left_ = (int)(left_stats.median() + 0.5);
            median_right_ = (int)(right_stats.median() + 0.5);
            median_width_ = (int)(width_stats.median() + 0.5);
        }
        for (int upper = 0; upper < 2; ++upper)
        {
            ColPartition_CLIST partners = new ColPartition_CLIST();
            ColPartition_C_IT part_it = new ColPartition_C_IT(partners);
            part_it.AddListAfter(upper != 0 ? upper_partners_ : lower_partners_);
            for (part_it.MoveToFirst(); !part_it.Empty(); part_it.Forward())
            {
                ColPartition partner = part_it.Extract()!;
                partner.RemovePartner(upper == 0, this);
                partner.AddPartner(upper == 0, this);
            }
        }
    }

    // colpartition.cpp: ColPartition::CountOverlappingBoxes.
    internal int CountOverlappingBoxes(TBOX box)
    {
        BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(boxes_);
        int overlap_count = 0;
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            BLOBNBOX bbox = it.Data();
            if (box.overlap(bbox.bounding_box()))
            {
                ++overlap_count;
            }
        }
        return overlap_count;
    }

    // colpartition.cpp: ColPartition::SetPartitionType.
    internal void SetPartitionType(int resolution, ColPartitionSet columns)
    {
        int first_spanned_col = -1;
        ColumnSpanningType span_type = columns.SpanningType(resolution, bounding_box_.left(), bounding_box_.right(),
                                                            Math.Min(bounding_box_.height(), bounding_box_.width()),
                                                            MidY(), left_margin_, right_margin_, out first_column_,
                                                            out last_column_, out first_spanned_col);
        column_set_ = columns;
        if (first_column_ < last_column_ && span_type == ColumnSpanningType.CST_PULLOUT && !IsLineType())
        {
            if (first_spanned_col >= 0)
            {
                first_column_ = first_spanned_col;
                last_column_ = first_spanned_col;
            }
            else
            {
                if ((first_column_ & 1) == 0)
                {
                    last_column_ = first_column_;
                }
                else if ((last_column_ & 1) == 0)
                {
                    first_column_ = last_column_;
                }
                else
                {
                    first_column_ = last_column_ = (first_column_ + last_column_) / 2;
                }
            }
        }
        type_ = PartitionType(span_type);
    }

    // colpartition.cpp: ColPartition::PartitionType.
    internal PolyBlockType PartitionType(ColumnSpanningType flow)
    {
        if (flow == ColumnSpanningType.CST_NOISE)
        {
            if (blob_type_ != BlobRegionType.BRT_HLINE && blob_type_ != BlobRegionType.BRT_VLINE &&
                blob_type_ != BlobRegionType.BRT_RECTIMAGE && blob_type_ != BlobRegionType.BRT_VERT_TEXT)
            {
                return PolyBlockType.PT_NOISE;
            }
            flow = ColumnSpanningType.CST_FLOWING;
        }
        switch (blob_type_)
        {
            case BlobRegionType.BRT_NOISE:
                return PolyBlockType.PT_NOISE;
            case BlobRegionType.BRT_HLINE:
                return PolyBlockType.PT_HORZ_LINE;
            case BlobRegionType.BRT_VLINE:
                return PolyBlockType.PT_VERT_LINE;
            case BlobRegionType.BRT_RECTIMAGE:
            case BlobRegionType.BRT_POLYIMAGE:
                switch (flow)
                {
                    case ColumnSpanningType.CST_FLOWING:
                        return PolyBlockType.PT_FLOWING_IMAGE;
                    case ColumnSpanningType.CST_HEADING:
                        return PolyBlockType.PT_HEADING_IMAGE;
                    case ColumnSpanningType.CST_PULLOUT:
                        return PolyBlockType.PT_PULLOUT_IMAGE;
                    default:
                        AssertHost(false);
                        break;
                }
                break;
            case BlobRegionType.BRT_VERT_TEXT:
                return PolyBlockType.PT_VERTICAL_TEXT;
            case BlobRegionType.BRT_TEXT:
            case BlobRegionType.BRT_UNKNOWN:
            default:
                switch (flow)
                {
                    case ColumnSpanningType.CST_FLOWING:
                        return PolyBlockType.PT_FLOWING_TEXT;
                    case ColumnSpanningType.CST_HEADING:
                        return PolyBlockType.PT_HEADING_TEXT;
                    case ColumnSpanningType.CST_PULLOUT:
                        return PolyBlockType.PT_PULLOUT_TEXT;
                    default:
                        AssertHost(false);
                        break;
                }
                break;
        }
        AssertHost(false);
        return PolyBlockType.PT_NOISE;
    }

    // colpartition.cpp: ColPartition::ColumnRange.
    internal void ColumnRange(int resolution, ColPartitionSet columns, out int first_col, out int last_col)
    {
        int first_spanned_col = -1;
        ColumnSpanningType span_type = columns.SpanningType(resolution, bounding_box_.left(), bounding_box_.right(),
                                                            Math.Min(bounding_box_.height(), bounding_box_.width()),
                                                            MidY(), left_margin_, right_margin_, out first_col,
                                                            out last_col, out first_spanned_col);
        type_ = PartitionType(span_type);
    }

    // colpartition.cpp: ColPartition::SetColumnGoodness.
    internal void SetColumnGoodness(WidthCallback cb)
    {
        int y = MidY();
        int width = RightAtY(y) - LeftAtY(y);
        good_width_ = cb(width);
        good_column_ = blob_type_ == BlobRegionType.BRT_TEXT && left_key_tab_ && right_key_tab_;
    }

    // colpartition.cpp: ColPartition::MarkAsLeaderIfMonospaced.
    internal bool MarkAsLeaderIfMonospaced()
    {
        bool result = false;
        int part_width = bounding_box_.width();
        STATS gap_stats = new STATS(0, part_width - 1);
        STATS width_stats = new STATS(0, part_width - 1);
        BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(boxes_);
        BLOBNBOX prev_blob = it.Data();
        prev_blob.set_flow(BlobTextFlowType.BTFT_NEIGHBOURS);
        width_stats.add(prev_blob.bounding_box().width(), 1);
        int blob_count = 1;
        for (it.Forward(); !it.AtFirst(); it.Forward())
        {
            BLOBNBOX blob = it.Data();
            int left = blob.bounding_box().left();
            int right = blob.bounding_box().right();
            gap_stats.add(left - prev_blob.bounding_box().right(), 1);
            width_stats.add(right - left, 1);
            blob.set_flow(BlobTextFlowType.BTFT_NEIGHBOURS);
            prev_blob = blob;
            ++blob_count;
        }
        double median_gap = gap_stats.median();
        double median_width = width_stats.median();
        double max_width = Math.Max(median_gap, median_width);
        double min_width = Math.Min(median_gap, median_width);
        double gap_iqr = gap_stats.ile(0.75f) - gap_stats.ile(0.25f);
        if (gap_iqr < max_width * kMaxLeaderGapFractionOfMax && gap_iqr < min_width * kMaxLeaderGapFractionOfMin &&
            blob_count >= kMinLeaderCount)
        {
            int offset = (int)Math.Ceiling(gap_iqr * 2);
            int min_step = (int)(median_gap + median_width + 0.5);
            int max_step = min_step + offset;
            min_step -= offset;
            int part_left = bounding_box_.left() - min_step / 2;
            part_width += min_step;
            DPPoint[] projection = new DPPoint[part_width];
            for (int i = 0; i < part_width; ++i)
            {
                projection[i] = new DPPoint();
            }
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                BLOBNBOX blob = it.Data();
                int left = blob.bounding_box().left();
                int right = blob.bounding_box().right();
                int height = blob.bounding_box().height();
                for (int x = left; x < right; ++x)
                {
                    projection[left - part_left].AddLocalCost(height);
                }
            }
            DPPoint? best_end = DPPoint.Solve(min_step, max_step, false, (point, previous) => point.CostWithVariance(previous),
                                              part_width, projection);
            if (best_end != null && best_end.total_cost() < blob_count)
            {
                result = true;
                bool modified_blob_list = false;
                for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
                {
                    BLOBNBOX blob = it.Data();
                    if (it.AtFirst())
                    {
                        int gap = it.DataRelative(1).bounding_box().left() - blob.bounding_box().right();
                        if (blob.bounding_box().width() + gap > max_step)
                        {
                            it.Extract();
                            modified_blob_list = true;
                            continue;
                        }
                    }
                    if (it.AtLast())
                    {
                        int gap = blob.bounding_box().left() - it.DataRelative(-1).bounding_box().right();
                        if (blob.bounding_box().width() + gap > max_step)
                        {
                            it.Extract();
                            modified_blob_list = true;
                            break;
                        }
                    }
                    blob.set_region_type(BlobRegionType.BRT_TEXT);
                    blob.set_flow(BlobTextFlowType.BTFT_LEADER);
                }
                if (modified_blob_list)
                {
                    ComputeLimits();
                }
                blob_type_ = BlobRegionType.BRT_TEXT;
                flow_ = BlobTextFlowType.BTFT_LEADER;
            }
        }
        return result;
    }

    // colpartition.cpp: ColPartition::SetRegionAndFlowTypesFromProjectionValue.
    internal void SetRegionAndFlowTypesFromProjectionValue(int value)
    {
        int blob_count = 0;
        // The upstream local shadows the member good_blob_score_; see the header note.
        int good_blob_score = 0;
        int noisy_count = 0;
        int hline_count = 0;
        int vline_count = 0;
        BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(boxes_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            BLOBNBOX blob = it.Data();
            ++blob_count;
            noisy_count += blob.NoisyNeighbours();
            good_blob_score += blob.GoodTextBlob();
            if (blob.region_type() == BlobRegionType.BRT_HLINE)
            {
                ++hline_count;
            }
            if (blob.region_type() == BlobRegionType.BRT_VLINE)
            {
                ++vline_count;
            }
        }
        flow_ = BlobTextFlowType.BTFT_NEIGHBOURS;
        blob_type_ = BlobRegionType.BRT_UNKNOWN;
        if (hline_count > vline_count)
        {
            flow_ = BlobTextFlowType.BTFT_NONE;
            blob_type_ = BlobRegionType.BRT_HLINE;
        }
        else if (vline_count > hline_count)
        {
            flow_ = BlobTextFlowType.BTFT_NONE;
            blob_type_ = BlobRegionType.BRT_VLINE;
        }
        else if (value < -1 || 1 < value)
        {
            int long_side;
            int short_side;
            if (value > 0)
            {
                long_side = bounding_box_.width();
                short_side = bounding_box_.height();
                blob_type_ = BlobRegionType.BRT_TEXT;
            }
            else
            {
                long_side = bounding_box_.height();
                short_side = bounding_box_.width();
                blob_type_ = BlobRegionType.BRT_VERT_TEXT;
            }
            int strong_score = blob_count >= kHorzStrongTextlineCount ? 1 : 0;
            if (short_side > kHorzStrongTextlineHeight)
            {
                ++strong_score;
            }
            if (short_side * kHorzStrongTextlineAspect < long_side)
            {
                ++strong_score;
            }
            if (Math.Abs(value) >= kMinStrongTextValue)
            {
                flow_ = BlobTextFlowType.BTFT_STRONG_CHAIN;
            }
            else if (Math.Abs(value) >= kMinChainTextValue)
            {
                flow_ = BlobTextFlowType.BTFT_CHAIN;
            }
            else
            {
                flow_ = BlobTextFlowType.BTFT_NEIGHBOURS;
            }
            if (flow_ == BlobTextFlowType.BTFT_CHAIN && strong_score == 3)
            {
                flow_ = BlobTextFlowType.BTFT_STRONG_CHAIN;
            }
            if (flow_ == BlobTextFlowType.BTFT_STRONG_CHAIN && value < 0 && strong_score < 2)
            {
                flow_ = BlobTextFlowType.BTFT_CHAIN;
            }
        }
        if (flow_ == BlobTextFlowType.BTFT_NEIGHBOURS)
        {
            if (noisy_count >= blob_count)
            {
                flow_ = BlobTextFlowType.BTFT_NONTEXT;
                blob_type_ = BlobRegionType.BRT_NOISE;
            }
        }
        SetBlobTypes();
    }

    // colpartition.cpp: ColPartition::SetBlobTypes.
    internal void SetBlobTypes()
    {
        if (!owns_blobs())
        {
            return;
        }
        BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(boxes_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            BLOBNBOX blob = it.Data();
            if (blob.flow() != BlobTextFlowType.BTFT_LEADER)
            {
                blob.set_flow(flow_);
            }
            blob.set_region_type(blob_type_);
            AssertHost(blob.owner() == null || blob.owner() == this);
        }
    }

    // colpartition.cpp: ColPartition::HasGoodBaseline.
    internal bool HasGoodBaseline()
    {
        DetLineFit linepoints = new DetLineFit();
        int total_height = 0;
        int coverage = 0;
        int height_count = 0;
        int width = 0;
        BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(boxes_);
        TBOX box = it.Data().bounding_box();
        if (IsVerticalType())
        {
            ICOORD first_pt = new ICOORD(box.right(), box.bottom());
            linepoints.Add(first_pt);
            for (it.Forward(); !it.AtLast(); it.Forward())
            {
                BLOBNBOX blob = it.Data();
                box = blob.bounding_box();
                ICOORD box_pt = new ICOORD(box.right(), (short)((box.top() + box.bottom()) / 2));
                linepoints.Add(box_pt);
                total_height += box.width();
                coverage += box.height();
                ++height_count;
            }
            box = it.Data().bounding_box();
            ICOORD last_pt = new ICOORD(box.right(), box.top());
            linepoints.Add(last_pt);
            width = last_pt.y() - first_pt.y();
        }
        else
        {
            ICOORD first_pt = new ICOORD(box.left(), box.bottom());
            linepoints.Add(first_pt);
            for (it.Forward(); !it.AtLast(); it.Forward())
            {
                BLOBNBOX blob = it.Data();
                box = blob.bounding_box();
                ICOORD box_pt = new ICOORD((short)((box.left() + box.right()) / 2), box.bottom());
                linepoints.Add(box_pt);
                total_height += box.height();
                coverage += box.width();
                ++height_count;
            }
            box = it.Data().bounding_box();
            ICOORD last_pt = new ICOORD(box.right(), box.bottom());
            linepoints.Add(last_pt);
            width = last_pt.x() - first_pt.x();
        }
        if (height_count == 0)
        {
            return false;
        }
        double max_error = kMaxBaselineError * total_height / height_count;
        double error = linepoints.Fit(out ICOORD start_pt, out ICOORD end_pt);
        return error < max_error && coverage >= kMinBaselineCoverage * width;
    }

    // colpartition.cpp: ColPartition::MakeToRow.
    internal TO_ROW? MakeToRow()
    {
        BLOBNBOX_C_IT blob_it = new BLOBNBOX_C_IT(boxes_);
        TO_ROW? row = null;
        int line_size = IsVerticalType() ? median_width_ : median_height_;
        for (; !blob_it.Empty(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Extract()!;
            int top = blob.bounding_box().top();
            int bottom = blob.bounding_box().bottom();
            if (row == null)
            {
                row = new TO_ROW(blob, top, bottom, line_size);
            }
            else
            {
                row.add_blob(blob, top, bottom, line_size);
            }
        }
        return row;
    }

    // colpartition.cpp: ColPartition::ShallowCopy.
    internal ColPartition ShallowCopy()
    {
        ColPartition part = new ColPartition(blob_type_, vertical_);
        part.left_margin_ = left_margin_;
        part.right_margin_ = right_margin_;
        part.bounding_box_ = bounding_box_;
        Array.Copy(special_blobs_densities_, part.special_blobs_densities_, special_blobs_densities_.Length);
        part.median_bottom_ = median_bottom_;
        part.median_top_ = median_top_;
        part.median_height_ = median_height_;
        part.median_left_ = median_left_;
        part.median_right_ = median_right_;
        part.median_width_ = median_width_;
        part.good_width_ = good_width_;
        part.good_column_ = good_column_;
        part.left_key_tab_ = left_key_tab_;
        part.right_key_tab_ = right_key_tab_;
        part.type_ = type_;
        part.flow_ = flow_;
        part.left_key_ = left_key_;
        part.right_key_ = right_key_;
        part.first_column_ = first_column_;
        part.last_column_ = last_column_;
        part.owns_blobs_ = false;
        return part;
    }

    // colpartition.cpp: ColPartition::CopyButDontOwnBlobs.
    internal ColPartition CopyButDontOwnBlobs()
    {
        ColPartition copy = ShallowCopy();
        copy.set_owns_blobs(false);
        BLOBNBOX_C_IT inserter = new BLOBNBOX_C_IT(copy.boxes());
        BLOBNBOX_C_IT traverser = new BLOBNBOX_C_IT(boxes());
        for (traverser.MarkCyclePt(); !traverser.CycledList(); traverser.Forward())
        {
            inserter.AddAfterThenMove(traverser.Data());
        }
        return copy;
    }

    // colpartition.cpp: ColPartition::SmoothPartnerRun.
    internal void SmoothPartnerRun(int working_set_count)
    {
        PolyBlockType max_type = type_;
        ColPartition? partner;
        for (partner = SingletonPartner(false); partner != null; partner = partner.SingletonPartner(false))
        {
            if (partner.type_ > max_type)
            {
                max_type = partner.type_;
            }
        }
        type_ = max_type;
        for (partner = SingletonPartner(false); partner != null; partner = partner.SingletonPartner(false))
        {
            partner.type_ = max_type;
        }
    }

    // colpartition.cpp: ColPartition::IsInSameColumnAs.
    internal bool IsInSameColumnAs(ColPartition part)
    {
        return last_column_ >= part.first_column_ && first_column_ <= part.last_column_;
    }

    // colpartition.h: ColPartition::SortByBBox.
    internal static int SortByBBox(ColPartition part1, ColPartition part2)
    {
        int mid_y1 = part1.bounding_box_.y_middle();
        int mid_y2 = part2.bounding_box_.y_middle();
        if ((part2.bounding_box_.bottom() <= mid_y1 && mid_y1 <= part2.bounding_box_.top()) ||
            (part1.bounding_box_.bottom() <= mid_y2 && mid_y2 <= part1.bounding_box_.top()))
        {
            return part1.bounding_box_.x_middle() - part2.bounding_box_.x_middle();
        }
        return mid_y2 - mid_y1;
    }

    // colpartition.h: ColPartition::set_first_column.
    internal void set_first_column(int column) => first_column_ = column;

    // colpartition.h: ColPartition::set_last_column.
    internal void set_last_column(int column) => last_column_ = column;

    // colpartition.h: ColPartition::first_column.
    internal int first_column() => first_column_;

    // colpartition.h: ColPartition::last_column.
    internal int last_column() => last_column_;

    // colpartition.h: ColPartition::side_step.
    internal int side_step() => side_step_;

    // colpartition.h: ColPartition::working_set.
    internal WorkingPartSet? working_set() => working_set_;

    // colpartition.cpp: NearlyEqual, host.h (int overload).
    private static bool NearlyEqual(int x, int y, int tolerance)
    {
        int diff = x - y;
        return diff <= tolerance && -diff <= tolerance;
    }

    // host.h: ASSERT_HOST, failures throw TessErrorException.
    private static void AssertHost(bool condition)
    {
        if (!condition)
        {
            throw new TessErrorException("ColPartition: ASSERT_HOST failed.");
        }
    }
}
