// Port of Tesseract 5.5.5 src/textord/tabvector.h and tabvector.cpp, PARTIAL.
//
// M4.2 (alignedblob) needs the part of TabVector that AlignedBlob::FindVerticalAlignment calls, and
// it is ported here. M4.4 (tabvector) completes this file. Ported now:
// - TabAlignment (tabvector.h);
// - the constructor from a list of boxes, FitVector, Fit (both branches, as upstream);
// - BoxCount, IsLeftTab, IsRightTab, IsRagged, SortKey, XAtY (both overloads), the accessors used
//   by AlignedBlob and the tests (startpt, endpt, extended_ymin, sort_key, mean_width,
//   intersects_other_lines, boxes).
// Evaluate and FitAndEvaluateIfNeeded (tabvector.cpp, M4.5) are ported and use TabFind. Print,
// Debug and Display are debug output/drawing and are omitted. The ragged copy constructor,
// constraints, partner management, Delete, merge functions, ExtendToBox, SetYStart, SetYEnd,
// Rotate, ShallowCopy, Freeze, XYFlip and ReflectInYAxis are ported.
//
// Notes on fidelity:
// - BLOBNBOX_CLIST is ConsList<BLOBNBOX>; boxes_ is that list.
// - FitVector returns null when Fit fails. Upstream dereferences that pointer in
//   AlignedBlob::FindVerticalAlignment; the port checks it instead (see AlignedBlob.cs).

using System;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

namespace Tesseract.Textord;

// tabvector.h: TabAlignment. The alignment type that a tab vector represents.
// Keep this enum synced with kAlignmentNames in tabvector.cpp.
internal enum TabAlignment
{
    TA_LEFT_ALIGNED,
    TA_LEFT_RAGGED,
    TA_CENTER_JUSTIFIED,
    TA_RIGHT_ALIGNED,
    TA_RIGHT_RAGGED,
    TA_SEPARATOR,
    TA_COUNT,
}

// tabvector.h: TabVector (partial, see the header of this file).
// Class to hold information about a single vector that represents a tab stop or a rule line.
internal sealed class TabVector
{
    private ICOORD startpt_;
    private ICOORD endpt_;
    private int extended_ymin_;
    private int extended_ymax_;
    private int sort_key_;
    private int mean_width_;
    private bool intersects_other_lines_;
    private TabAlignment alignment_;
    private bool needs_refit_;
    private bool needs_evaluation_;
    internal bool needs_refit() => needs_refit_;
    internal bool needs_evaluation() => needs_evaluation_;
    private ConsList<TabConstraint>? top_constraints_;
    private ConsList<TabConstraint>? bottom_constraints_;
    private readonly ConsList<BLOBNBOX> boxes_ = new ConsList<BLOBNBOX>();
    private readonly ConsList<TabVector> partners_ = new ConsList<TabVector>();
    private int percent_score_;

    // tabvector.cpp: TabVector::TabVector(int extended_ymin, int extended_ymax,
    // TabAlignment alignment, BLOBNBOX_CLIST *boxes). The list of boxes is moved, not copied.
    private TabVector(int extended_ymin, int extended_ymax, TabAlignment alignment, ConsList<BLOBNBOX> boxes)
    {
        extended_ymin_ = extended_ymin;
        extended_ymax_ = extended_ymax;
        sort_key_ = 0;
        mean_width_ = 0;
        needs_refit_ = true;
        needs_evaluation_ = true;
        alignment_ = alignment;
        ConsList<BLOBNBOX>.Iterator it = new ConsList<BLOBNBOX>.Iterator(boxes_);
        it.AddListAfter(boxes);
    }

    // tabvector.h: TabVector::TabVector.
    internal TabVector()
    {
    }

    // tabvector.cpp: TabVector::TabVector(const TabVector&, TabAlignment, const ICOORD&, BLOBNBOX*).
    internal TabVector(TabVector src, TabAlignment alignment, ICOORD vertical_skew, BLOBNBOX blob)
    {
        extended_ymin_ = src.extended_ymin_;
        extended_ymax_ = src.extended_ymax_;
        needs_refit_ = true;
        needs_evaluation_ = true;
        alignment_ = alignment;
        ConsList<BLOBNBOX>.Iterator it = new ConsList<BLOBNBOX>.Iterator(boxes_);
        it.AddToEnd(blob);
        TBOX box = blob.bounding_box();
        if (IsLeftTab())
        {
            startpt_ = box.botleft();
            endpt_ = box.topleft();
        }
        else
        {
            startpt_ = box.botright();
            endpt_ = box.topright();
        }
        sort_key_ = SortKey(vertical_skew, (startpt_.x() + endpt_.x()) / 2,
                           (startpt_.y() + endpt_.y()) / 2);
    }

    // tabvector.cpp: TabVector::ShallowCopy.
    internal TabVector ShallowCopy()
    {
        TabVector copy = new TabVector();
        copy.startpt_ = startpt_;
        copy.endpt_ = endpt_;
        copy.alignment_ = alignment_;
        copy.extended_ymax_ = extended_ymax_;
        copy.extended_ymin_ = extended_ymin_;
        copy.intersects_other_lines_ = intersects_other_lines_;
        return copy;
    }

    // tabvector.cpp: TabVector::SetupConstraints.
    internal void SetupConstraints()
    {
        TabConstraint.CreateConstraint(this, false);
        TabConstraint.CreateConstraint(this, true);
    }

    // tabvector.cpp: TabVector::SetupPartnerConstraints.
    internal void SetupPartnerConstraints()
    {
        ConsList<TabVector>.Iterator it = new ConsList<TabVector>.Iterator(partners_);
        TabVector? prev_partner = null;
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            TabVector partner = it.Data();
            if (partner.top_constraints_ == null || partner.bottom_constraints_ == null)
            {
                continue;
            }
            if (prev_partner == null)
            {
                if (TabConstraint.CompatibleConstraints(bottom_constraints_, partner.bottom_constraints_))
                {
                    TabConstraint.MergeConstraints(bottom_constraints_!, partner.bottom_constraints_!);
                }
            }
            else if (TabConstraint.CompatibleConstraints(prev_partner.top_constraints_, partner.bottom_constraints_))
            {
                TabConstraint.MergeConstraints(prev_partner.top_constraints_!, partner.bottom_constraints_!);
            }
            prev_partner = partner;
            if (it.AtLast() && TabConstraint.CompatibleConstraints(top_constraints_, partner.top_constraints_))
            {
                TabConstraint.MergeConstraints(top_constraints_!, partner.top_constraints_!);
            }
        }
    }

    // tabvector.cpp: TabVector::SetupPartnerConstraints(TabVector*).
    internal void SetupPartnerConstraints(TabVector partner)
    {
        if (TabConstraint.CompatibleConstraints(bottom_constraints_, partner.bottom_constraints_))
        {
            TabConstraint.MergeConstraints(bottom_constraints_!, partner.bottom_constraints_!);
        }
        if (TabConstraint.CompatibleConstraints(top_constraints_, partner.top_constraints_))
        {
            TabConstraint.MergeConstraints(top_constraints_!, partner.top_constraints_!);
        }
    }

    // tabvector.cpp: TabVector::ApplyConstraints.
    internal void ApplyConstraints()
    {
        if (top_constraints_ != null)
        {
            TabConstraint.ApplyConstraints(top_constraints_);
        }
        if (bottom_constraints_ != null)
        {
            TabConstraint.ApplyConstraints(bottom_constraints_);
        }
    }

    // tabvector.cpp: TabVector::MergeSimilarTabVectors.
    internal static void MergeSimilarTabVectors(ICOORD vertical, ConsList<TabVector> vectors, BlobGrid? grid)
    {
        const int kSimilarVectorDist = 10;
        const int kSimilarRaggedDist = 50;
        ConsList<TabVector>.Iterator it1 = new ConsList<TabVector>.Iterator(vectors);
        for (it1.MarkCyclePt(); !it1.CycledList(); it1.Forward())
        {
            TabVector v1 = it1.Data();
            ConsList<TabVector>.Iterator it2 = new ConsList<TabVector>.Iterator(it1);
            it2.Forward();
            for (; !it2.AtFirst(); it2.Forward())
            {
                TabVector v2 = it2.Data();
                if (v2.SimilarTo(vertical, v1, grid, kSimilarVectorDist, kSimilarRaggedDist))
                {
                    v2.MergeWith(vertical, it1.Extract()!);
                    break;
                }
            }
        }
    }

    // tabvector.cpp: TabVector::SimilarTo.
    private bool SimilarTo(ICOORD vertical, TabVector other, BlobGrid? grid,
                           int similar_vector_dist, int similar_ragged_dist)
    {
        if ((IsRightTab() && other.IsRightTab()) || (IsLeftTab() && other.IsLeftTab()))
        {
            if (ExtendedOverlap(other.extended_ymax_, other.extended_ymin_) < 0)
            {
                return false;
            }
            int v_scale = Math.Abs(vertical.y());
            if (v_scale == 0)
            {
                v_scale = 1;
            }
            if (sort_key_ + similar_vector_dist * v_scale >= other.sort_key_ &&
                sort_key_ - similar_vector_dist * v_scale <= other.sort_key_)
            {
                return true;
            }
            if (!IsRagged() || !other.IsRagged() ||
                sort_key_ + similar_ragged_dist * v_scale < other.sort_key_ ||
                sort_key_ - similar_ragged_dist * v_scale > other.sort_key_)
            {
                return false;
            }
            if (grid == null)
            {
                return true;
            }
            TabVector mover = IsRightTab() && sort_key_ < other.sort_key_ ? this : other;
            int top_y = mover.endpt_.y();
            int bottom_y = mover.startpt_.y();
            int left = Math.Min(mover.XAtY(top_y), mover.XAtY(bottom_y));
            int right = Math.Max(mover.XAtY(top_y), mover.XAtY(bottom_y));
            int shift = Math.Abs(sort_key_ - other.sort_key_) / v_scale;
            if (IsRightTab())
            {
                right += shift;
            }
            else
            {
                left -= shift;
            }
            GridSearch<BLOBNBOX> vsearch = new GridSearch<BLOBNBOX>(grid);
            vsearch.StartVerticalSearch(left, right, top_y);
            BLOBNBOX? blob;
            while ((blob = vsearch.NextVerticalSearch(true)) != null)
            {
                TBOX box = blob.bounding_box();
                if (box.top() > bottom_y)
                {
                    return true;
                }
                if (box.bottom() < top_y)
                {
                    continue;
                }
                int left_at_box = XAtY(box.bottom());
                int right_at_box = left_at_box;
                if (IsRightTab())
                {
                    right_at_box += shift;
                }
                else
                {
                    left_at_box -= shift;
                }
                if (Math.Min(right_at_box, box.right()) > Math.Max(left_at_box, box.left()))
                {
                    return false;
                }
            }
            return true;
        }
        return false;
    }

    // tabvector.h: TabVector::ExtendedOverlap.
    internal int ExtendedOverlap(int top_y, int bottom_y)
    {
        return Math.Min(top_y, extended_ymax_) - Math.Max(bottom_y, extended_ymin_);
    }

    // tabvector.cpp: TabVector::MergeWith.
    private void MergeWith(ICOORD vertical, TabVector other)
    {
        extended_ymin_ = Math.Min(extended_ymin_, other.extended_ymin_);
        extended_ymax_ = Math.Max(extended_ymax_, other.extended_ymax_);
        if (other.IsRagged())
        {
            alignment_ = other.alignment_;
        }
        ConsList<BLOBNBOX>.Iterator it1 = new ConsList<BLOBNBOX>.Iterator(boxes_);
        ConsList<BLOBNBOX>.Iterator it2 = new ConsList<BLOBNBOX>.Iterator(other.boxes_);
        while (!it2.Empty())
        {
            BLOBNBOX bbox2 = it2.Extract()!;
            it2.Forward();
            TBOX box2 = bbox2.bounding_box();
            BLOBNBOX bbox1 = it1.Data();
            TBOX box1 = bbox1.bounding_box();
            while (box1.bottom() < box2.bottom() && !it1.AtLast())
            {
                it1.Forward();
                bbox1 = it1.Data();
                box1 = bbox1.bounding_box();
            }
            if (box1.bottom() < box2.bottom())
            {
                it1.AddToEnd(bbox2);
            }
            else if (bbox1 != bbox2)
            {
                it1.AddBeforeStayPut(bbox2);
            }
        }
        Fit(vertical, true);
        other.Delete(this);
    }

    // tabvector.cpp: TabVector::Delete.
    private void Delete(TabVector? replacement)
    {
        ConsList<TabVector>.Iterator it = new ConsList<TabVector>.Iterator(partners_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            TabVector partner = it.Data();
            TabVector? partner_replacement = replacement;
            if (partner_replacement != null && partner.IsAPartner(partner_replacement))
            {
                partner_replacement = null;
            }
            ConsList<TabVector>.Iterator partner_it = new ConsList<TabVector>.Iterator(partner.partners_);
            for (partner_it.MarkCyclePt(); !partner_it.CycledList();)
            {
                if (partner_it.Data() == this)
                {
                    partner_it.Extract();
                    if (partner_replacement != null)
                    {
                        partner_it.AddBeforeStayPut(partner_replacement);
                    }
                    partner_it.Forward();
                }
                else
                {
                    partner_it.Forward();
                }
            }
            if (partner_replacement != null)
            {
                partner_replacement.AddPartner(partner);
            }
        }
        partners_.ShallowClear();
        boxes_.ShallowClear();
    }

    // tabvector.h: TabVector::set_startpt.
    internal void set_startpt(ICOORD point)
    {
        startpt_ = point;
    }

    // tabvector.h: TabVector::set_endpt.
    internal void set_endpt(ICOORD point)
    {
        endpt_ = point;
    }

    // tabvector.h: TabVector::VOverlap(const TabVector&).
    internal int VOverlap(TabVector other)
    {
        return Math.Min(other.endpt_.y(), endpt_.y()) - Math.Max(other.startpt_.y(), startpt_.y());
    }

    // tabvector.h: TabVector::IsSeparator.
    internal bool IsSeparator()
    {
        return alignment_ == TabAlignment.TA_SEPARATOR;
    }

    // tabvector.h: TabVector::IsCenterTab.
    internal bool IsCenterTab()
    {
        return alignment_ == TabAlignment.TA_CENTER_JUSTIFIED;
    }

    // tabvector.h: TabVector::IsLeftOf.
    internal bool IsLeftOf(TabVector other)
    {
        return sort_key_ < other.sort_key_;
    }

    // tabvector.h: TabVector::Partnerless.
    internal bool Partnerless()
    {
        return partners_.Empty();
    }

    // tabvector.h: TabVector::partners.
    internal ConsList<TabVector> partners()
    {
        return partners_;
    }

    // tabvector.h: TabVector::SortVectorsByKey.
    internal static int SortVectorsByKey(TabVector tv1, TabVector tv2)
    {
        return tv1.sort_key_ - tv2.sort_key_;
    }

    // tabvector.cpp: TabVector::AddPartner.
    internal void AddPartner(TabVector partner)
    {
        if (IsSeparator() || partner.IsSeparator())
        {
            return;
        }
        ConsList<TabVector>.Iterator it = new ConsList<TabVector>.Iterator(partners_);
        if (!it.Empty())
        {
            it.MoveToLast();
            if (it.Data() == partner)
            {
                return;
            }
        }
        it.AddAfterThenMove(partner);
    }

    // tabvector.cpp: TabVector::IsAPartner.
    internal bool IsAPartner(TabVector other)
    {
        ConsList<TabVector>.Iterator it = new ConsList<TabVector>.Iterator(partners_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            if (it.Data() == other)
            {
                return true;
            }
        }
        return false;
    }

    // tabvector.cpp: TabVector::GetSinglePartner.
    internal TabVector? GetSinglePartner()
    {
        if (partners_.Length() != 1)
        {
            return null;
        }
        return new ConsList<TabVector>.Iterator(partners_).Data();
    }

    // tabvector.cpp: TabVector::VerticalTextlinePartner.
    internal TabVector? VerticalTextlinePartner(double vertical_gap_fraction = 0.5,
                                                double vertical_box_ratio = 0.5)
    {
        if (partners_.Length() != 1)
        {
            return null;
        }
        TabVector partner = new ConsList<TabVector>.Iterator(partners_).Data();
        ConsList<BLOBNBOX>.Iterator box_it1 = new ConsList<BLOBNBOX>.Iterator(boxes_);
        ConsList<BLOBNBOX>.Iterator box_it2 = new ConsList<BLOBNBOX>.Iterator(partner.boxes_);
        int width = startpt().x() - partner.startpt().x();
        if (width < 0)
        {
            width = -width;
        }
        STATS gaps = new STATS(0, width * 2 - 1);
        BLOBNBOX? prev_bbox = null;
        box_it2.MarkCyclePt();
        int num_matched = 0;
        int num_unmatched = 0;
        int total_widths = 0;
        for (box_it1.MarkCyclePt(); !box_it1.CycledList(); box_it1.Forward())
        {
            BLOBNBOX bbox = box_it1.Data();
            TBOX box = bbox.bounding_box();
            if (prev_bbox != null)
            {
                gaps.add(box.bottom() - prev_bbox.bounding_box().top(), 1);
            }
            while (!box_it2.CycledList() && box_it2.Data() != bbox &&
                   box_it2.Data().bounding_box().bottom() < box.bottom())
            {
                box_it2.Forward();
            }
            if (!box_it2.CycledList() && box_it2.Data() == bbox && bbox.region_type() >= BlobRegionType.BRT_UNKNOWN &&
                (prev_bbox == null || prev_bbox.region_type() >= BlobRegionType.BRT_UNKNOWN))
            {
                ++num_matched;
            }
            else
            {
                ++num_unmatched;
            }
            total_widths += box.width();
            prev_bbox = bbox;
        }
        if (num_unmatched + num_matched == 0)
        {
            return null;
        }
        double avg_width = total_widths * 1.0 / (num_unmatched + num_matched);
        double max_gap = vertical_gap_fraction * avg_width;
        int min_box_match = (int)((num_matched + num_unmatched) * vertical_box_ratio);
        bool is_vertical = gaps.get_total() > 0 && num_matched >= min_box_match && gaps.median() <= max_gap;
        return is_vertical ? partner : null;
    }

    // tabvector.h: TabVector::VOverlap.
    internal int VOverlap(int top_y, int bottom_y)
    {
        return Math.Min(top_y, endpt_.y()) - Math.Max(bottom_y, startpt_.y());
    }

    // tabvector.cpp: TabVector::SetYStart.
    internal void SetYStart(int start_y)
    {
        startpt_.set_x((short)XAtY(start_y));
        startpt_.set_y((short)start_y);
    }

    // tabvector.cpp: TabVector::SetYEnd.
    internal void SetYEnd(int end_y)
    {
        endpt_.set_x((short)XAtY(end_y));
        endpt_.set_y((short)end_y);
    }

    // tabvector.cpp: TabVector::Rotate.
    internal void Rotate(FCOORD rotation)
    {
        startpt_.rotate(rotation);
        endpt_.rotate(rotation);
        int dx = endpt_.x() - startpt_.x();
        int dy = endpt_.y() - startpt_.y();
        if ((dy < 0 && Math.Abs(dy) > Math.Abs(dx)) || (dx < 0 && Math.Abs(dx) > Math.Abs(dy)))
        {
            (startpt_, endpt_) = (endpt_, startpt_);
        }
    }

    // tabvector.h: TabVector::Freeze.
    internal void Freeze()
    {
        boxes_.ShallowClear();
    }

    // tabvector.h: TabVector::XYFlip.
    internal void XYFlip()
    {
        int x = startpt_.y();
        startpt_.set_y((short)startpt_.x());
        startpt_.set_x((short)x);
        x = endpt_.y();
        endpt_.set_y((short)endpt_.x());
        endpt_.set_x((short)x);
    }

    // tabvector.h: TabVector::ReflectInYAxis.
    internal void ReflectInYAxis()
    {
        startpt_.set_x((short)-startpt_.x());
        endpt_.set_x((short)-endpt_.x());
        sort_key_ = -sort_key_;
        if (alignment_ == TabAlignment.TA_LEFT_ALIGNED)
        {
            alignment_ = TabAlignment.TA_RIGHT_ALIGNED;
        }
        else if (alignment_ == TabAlignment.TA_RIGHT_ALIGNED)
        {
            alignment_ = TabAlignment.TA_LEFT_ALIGNED;
        }
        if (alignment_ == TabAlignment.TA_LEFT_RAGGED)
        {
            alignment_ = TabAlignment.TA_RIGHT_RAGGED;
        }
        else if (alignment_ == TabAlignment.TA_RIGHT_RAGGED)
        {
            alignment_ = TabAlignment.TA_LEFT_RAGGED;
        }
    }

    // tabvector.cpp: TabVector::ExtendToBox.
    internal void ExtendToBox(BLOBNBOX new_blob)
    {
        TBOX new_box = new_blob.bounding_box();
        ConsList<BLOBNBOX>.Iterator it = new ConsList<BLOBNBOX>.Iterator(boxes_);
        if (!it.Empty())
        {
            BLOBNBOX blob = it.Data();
            TBOX box = blob.bounding_box();
            while (!it.AtLast() && box.top() <= new_box.top())
            {
                if (blob == new_blob)
                {
                    return;
                }
                it.Forward();
                blob = it.Data();
                box = blob.bounding_box();
            }
            if (box.top() >= new_box.top())
            {
                it.AddBeforeStayPut(new_blob);
                needs_refit_ = true;
                return;
            }
        }
        needs_refit_ = true;
        it.AddAfterStayPut(new_blob);
    }

    // tabvector.cpp: TabVector::FitVector.
    // Public factory to build a TabVector from a list of boxes.
    // The TabVector will be of the given alignment type.
    // The input vertical vector is used in fitting, and the output
    // vertical_x, vertical_y have the resulting line vector added to them
    // if the alignment is not ragged.
    // The extended_start_y and extended_end_y are the maximum possible
    // extension to the line segment that can be used to align with others.
    // The input CLIST of BLOBNBOX good_points is consumed and taken over.
    internal static TabVector? FitVector(TabAlignment alignment, ICOORD vertical, int extended_start_y,
                                         int extended_end_y, ConsList<BLOBNBOX> good_points,
                                         ref int vertical_x, ref int vertical_y)
    {
        TabVector vector = new TabVector(extended_start_y, extended_end_y, alignment, good_points);
        if (!vector.Fit(vertical, false))
        {
            return null;
        }
        if (!vector.IsRagged())
        {
            vertical = vector.endpt_ - vector.startpt_;
            int weight = vector.BoxCount();
            // The totals only encode a direction, but a page with many long lines
            // made of many pieces can overflow them, so stop adding once they are
            // full. Otherwise a wrapped total could be scaled to a zero vertical.
            long total_x = vertical_x + (long)vertical.x() * weight;
            long total_y = vertical_y + (long)vertical.y() * weight;
            if (Math.Abs(total_x) <= int.MaxValue && Math.Abs(total_y) <= int.MaxValue)
            {
                vertical_x = (int)total_x;
                vertical_y = (int)total_y;
            }
        }
        return vector;
    }

    // tabvector.cpp: TabVector::Fit.
    // Fits the vector to the boxes. Returns false if the vector cannot be fitted.
    internal bool Fit(ICOORD vertical, bool force_parallel)
    {
        // tabvector.cpp: TabVector::Fit clears needs_refit_ first, before any early return.
        needs_refit_ = false;
        if (boxes_.Empty())
        {
            // Don't refit something with no boxes, as that only happens
            // in Evaluate, and we don't want to end up with a zero vector.
            if (!force_parallel)
            {
                return false;
            }
            // If we are forcing parallel, then we just need to set the sort_key_.
            ICOORD midpt = startpt_ + endpt_;
            midpt = midpt / 2;
            sort_key_ = SortKey(vertical, midpt.x(), midpt.y());
            return startpt_.y() != endpt_.y();
        }
        if (!force_parallel && !IsRagged())
        {
            // Use a fitted line as the vertical.
            DetLineFit linepoints = new DetLineFit();
            ConsList<BLOBNBOX>.Iterator fit_it = new ConsList<BLOBNBOX>.Iterator(boxes_);
            // Fit a line to all the boxes in the list.
            for (fit_it.MarkCyclePt(); !fit_it.CycledList(); fit_it.Forward())
            {
                BLOBNBOX bbox = fit_it.Data();
                TBOX box = bbox.bounding_box();
                int x1 = IsRightTab() ? box.right() : box.left();
                ICOORD boxpt = new ICOORD((short)x1, box.bottom());
                linepoints.Add(boxpt);
                if (fit_it.AtLast())
                {
                    ICOORD top_pt = new ICOORD((short)x1, box.top());
                    linepoints.Add(top_pt);
                }
            }
            linepoints.Fit(out startpt_, out endpt_);
            if (startpt_.y() != endpt_.y())
            {
                vertical = endpt_ - startpt_;
            }
        }
        int start_y = startpt_.y();
        int end_y = endpt_.y();
        sort_key_ = IsLeftTab() ? int.MaxValue : -int.MaxValue;
        ConsList<BLOBNBOX>.Iterator it = new ConsList<BLOBNBOX>.Iterator(boxes_);
        // Choose a line parallel to the vertical such that all boxes are on the
        // correct side of it.
        mean_width_ = 0;
        int width_count = 0;
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            BLOBNBOX bbox = it.Data();
            TBOX box = bbox.bounding_box();
            mean_width_ += box.width();
            ++width_count;
            int x1 = IsRightTab() ? box.right() : box.left();
            // Test both the bottom and the top, as one will be more extreme, depending
            // on the direction of skew.
            int bottom_y = box.bottom();
            int top_y = box.top();
            int key = SortKey(vertical, x1, bottom_y);
            if (IsLeftTab() == (key < sort_key_))
            {
                sort_key_ = key;
                startpt_ = new ICOORD((short)x1, (short)bottom_y);
            }
            key = SortKey(vertical, x1, top_y);
            if (IsLeftTab() == (key < sort_key_))
            {
                sort_key_ = key;
                startpt_ = new ICOORD((short)x1, (short)top_y);
            }
            if (it.AtFirst())
            {
                start_y = bottom_y;
            }
            if (it.AtLast())
            {
                end_y = top_y;
            }
        }
        if (width_count > 0)
        {
            mean_width_ = (mean_width_ + width_count - 1) / width_count;
        }
        endpt_ = startpt_ + vertical;
        needs_evaluation_ = true;
        if (start_y != end_y)
        {
            // Set the ends of the vector to fully include the first and last blobs.
            startpt_.set_x((short)XAtY(vertical, sort_key_, start_y));
            startpt_.set_y((short)start_y);
            endpt_.set_x((short)XAtY(vertical, sort_key_, end_y));
            endpt_.set_y((short)end_y);
            return true;
        }
        return false;
    }

    // tabvector.cpp: kGutterMultiple. Multiple of the mean box height for the largest gutter searched.
    private const int kGutterMultiple = 4;

    // tabvector.cpp: kGutterToNeighbourRatio. Ratio of gutter width to neighbour gap for a good box.
    private const int kGutterToNeighbourRatio = 3;

    // tabvector.cpp: kMaxFillinMultiple. Multiple of the smaller box size up to which a gap between
    // two good boxes counts as good length.
    private const int kMaxFillinMultiple = 11;

    // tabvector.cpp: kMinGutterFraction. Minimum fraction of the median gutter for a box to be kept
    // in the second pass of Evaluate.
    private const double kMinGutterFraction = 0.5;

    // tabvector.cpp: kLineCountReciprocal. Numerator for the line-count term of the minimum gutter.
    private const double kLineCountReciprocal = 4.0;

    // tabvector.cpp: kMinAlignedGutter. Minimum gutter, as a multiple of the mean box height, for
    // aligned tabs.
    private const double kMinAlignedGutter = 0.25;

    // tabvector.cpp: kMinRaggedGutter. Minimum gutter, as a multiple of the mean box height, for
    // ragged tabs.
    private const double kMinRaggedGutter = 1.5;

    // tabvector.h: TabVector::percent_score. Percentage of the vector length covered by good boxes.
    internal int percent_score()
    {
        return percent_score_;
    }

    // tabvector.cpp: TabVector::FitAndEvaluateIfNeeded. Refits the vector if it needs a refit, and
    // evaluates it if it needs evaluation.
    internal void FitAndEvaluateIfNeeded(ICOORD vertical, TabFind finder)
    {
        if (needs_refit_)
        {
            Fit(vertical, true);
        }
        if (needs_evaluation_)
        {
            Evaluate(vertical, finder);
        }
    }

    // tabvector.cpp: TabVector::Evaluate. Evaluate the vector in terms of coverage of its length by
    // good-looking box edges. A good looking box is one where its nearest neighbour on the inside is
    // nearer than half the distance its nearest neighbour on the outside of the putative column. Bad
    // boxes are removed from the line. A second pass then further filters boxes by requiring that the
    // gutter width be a minimum fraction of the mean gutter along the line.
    internal void Evaluate(ICOORD vertical, TabFind finder)
    {
        needs_evaluation_ = false;
        int length = endpt_.y() - startpt_.y();
        if (length == 0 || boxes_.Empty())
        {
            percent_score_ = 0;
            return;
        }
        // Compute the mean box height.
        ConsList<BLOBNBOX>.Iterator it = new ConsList<BLOBNBOX>.Iterator(boxes_);
        int mean_height = 0;
        int height_count = 0;
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            BLOBNBOX bbox = it.Data();
            TBOX box = bbox.bounding_box();
            int height = box.height();
            mean_height += height;
            ++height_count;
        }
        if (height_count > 0)
        {
            mean_height /= height_count;
        }
        int max_gutter = kGutterMultiple * mean_height;
        if (IsRagged())
        {
            // Ragged edges face a tougher test in that the gap must always be within
            // the height of the blob.
            max_gutter = kGutterToNeighbourRatio * mean_height;
        }
        STATS gutters = new STATS(0, max_gutter);
        // Evaluate the boxes for their goodness, calculating the coverage as we go.
        // Remove boxes that are not good and shorten the list to the first and
        // last good boxes.
        int num_deleted_boxes = 0;
        bool text_on_image = false;
        int good_length = 0;
        TBOX? prev_good_box = null;
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            BLOBNBOX bbox = it.Data();
            TBOX box = bbox.bounding_box();
            // A good box is one where the nearest neighbour on the inside is closer
            // than half the distance to the nearest neighbour on the outside
            // (of the putative column).
            bool left = IsLeftTab();
            int mid_y = (box.top() + box.bottom()) / 2;
            int tab_x = XAtY(mid_y);
            int gutter_width;
            int neighbour_gap;
            finder.GutterWidthAndNeighbourGap(tab_x, max_gutter, left, bbox, out gutter_width, out neighbour_gap);
            // Now we can make the test.
            if (neighbour_gap * kGutterToNeighbourRatio <= gutter_width)
            {
                // A good box contributes its height to the good_length.
                good_length += box.top() - box.bottom();
                gutters.add(gutter_width, 1);
                // Two good boxes together contribute the gap between them
                // to the good_length as well, as long as the gap is not
                // too big.
                if (prev_good_box != null)
                {
                    int vertical_gap = box.bottom() - prev_good_box.Value.top();
                    double size1 = Math.Sqrt((double)prev_good_box.Value.area());
                    double size2 = Math.Sqrt((double)box.area());
                    if (vertical_gap < kMaxFillinMultiple * Math.Min(size1, size2))
                    {
                        good_length += vertical_gap;
                    }
                }
                else
                {
                    // Adjust the start to the first good box.
                    SetYStart(box.bottom());
                }
                prev_good_box = box;
                if (bbox.flow() == BlobTextFlowType.BTFT_TEXT_ON_IMAGE)
                {
                    text_on_image = true;
                }
            }
            else
            {
                // Get rid of boxes that are not good.
                it.Extract();
                ++num_deleted_boxes;
            }
        }
        // If there are any good boxes, do it again, except this time get rid of
        // boxes that have a gutter that is a small fraction of the mean gutter.
        // This filters out ends that run into a coincidental gap in the text.
        int search_top = endpt_.y();
        int search_bottom = startpt_.y();
        int median_gutter = Helpers.IntCastRounded(gutters.median());
        if (gutters.get_total() > 0)
        {
            prev_good_box = null;
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                BLOBNBOX bbox = it.Data();
                TBOX box = bbox.bounding_box();
                int mid_y = (box.top() + box.bottom()) / 2;
                bool left = IsLeftTab();
                int tab_x = XAtY(mid_y);
                max_gutter = kGutterMultiple * mean_height;
                if (IsRagged())
                {
                    // Ragged edges face a tougher test in that the gap must always be
                    // within the height of the blob.
                    max_gutter = kGutterToNeighbourRatio * mean_height;
                }
                int gutter_width;
                int neighbour_gap;
                finder.GutterWidthAndNeighbourGap(tab_x, max_gutter, left, bbox, out gutter_width, out neighbour_gap);
                // Now we can make the test.
                if (gutter_width >= median_gutter * kMinGutterFraction)
                {
                    if (prev_good_box == null)
                    {
                        // Adjust the start to the first good box.
                        SetYStart(box.bottom());
                        search_bottom = box.top();
                    }
                    prev_good_box = box;
                    search_top = box.bottom();
                }
                else
                {
                    // Get rid of boxes that are not good.
                    it.Extract();
                    ++num_deleted_boxes;
                }
            }
        }
        // If there has been a good box, adjust the end.
        if (prev_good_box != null)
        {
            SetYEnd(prev_good_box.Value.top());
            // Compute the percentage of the vector that is occupied by good boxes.
            length = endpt_.y() - startpt_.y();
            percent_score_ = 100 * good_length / length;
            if (num_deleted_boxes > 0)
            {
                needs_refit_ = true;
                FitAndEvaluateIfNeeded(vertical, finder);
                if (boxes_.Empty())
                {
                    return;
                }
            }
            // Test the gutter over the whole vector, instead of just at the boxes.
            int required_shift;
            if (search_bottom > search_top)
            {
                search_bottom = startpt_.y();
                search_top = endpt_.y();
            }
            double min_gutter_width = kLineCountReciprocal / boxes_.Length();
            min_gutter_width += IsRagged() ? kMinRaggedGutter : kMinAlignedGutter;
            min_gutter_width *= mean_height;
            int max_gutter_width = Helpers.IntCastRounded(min_gutter_width) + 1;
            if (median_gutter > max_gutter_width)
            {
                max_gutter_width = median_gutter;
            }
            int line_gutter_width = finder.GutterWidth(search_bottom, search_top, this, text_on_image,
                                                       max_gutter_width, out required_shift);
            if (line_gutter_width < min_gutter_width)
            {
                boxes_.ShallowClear();
                percent_score_ = 0;
            }
        }
        else
        {
            // There are no good boxes left, so score is 0.
            percent_score_ = 0;
        }
    }

    // tabvector.h: TabVector::BoxCount.
    internal int BoxCount()
    {
        return boxes_.Length();
    }

    // tabvector.h: TabVector::IsLeftTab.
    internal bool IsLeftTab()
    {
        return alignment_ == TabAlignment.TA_LEFT_ALIGNED || alignment_ == TabAlignment.TA_LEFT_RAGGED;
    }

    // tabvector.h: TabVector::IsRightTab.
    internal bool IsRightTab()
    {
        return alignment_ == TabAlignment.TA_RIGHT_ALIGNED || alignment_ == TabAlignment.TA_RIGHT_RAGGED;
    }

    // tabvector.h: TabVector::IsRagged.
    internal bool IsRagged()
    {
        return alignment_ == TabAlignment.TA_LEFT_RAGGED || alignment_ == TabAlignment.TA_RIGHT_RAGGED;
    }

    // tabvector.h: TabVector::XAtY (member version).
    internal int XAtY(int y)
    {
        int height = endpt_.y() - startpt_.y();
        if (height != 0)
        {
            return (y - startpt_.y()) * (endpt_.x() - startpt_.x()) / height + startpt_.x();
        }
        return startpt_.x();
    }

    // tabvector.h: TabVector::SortKey.
    internal static int SortKey(ICOORD vertical, int x, int y)
    {
        ICOORD pt = new ICOORD((short)x, (short)y);
        return pt * vertical;
    }

    // tabvector.h: TabVector::XAtY (static version).
    internal static int XAtY(ICOORD vertical, int sort_key, int y)
    {
        if (vertical.y() != 0)
        {
            return (vertical.x() * y + sort_key) / vertical.y();
        }
        return sort_key;
    }

    // Accessors (tabvector.h). The boxes accessor is used by the tests; upstream reads boxes_ directly.
    internal ICOORD startpt()
    {
        return startpt_;
    }

    internal ICOORD endpt()
    {
        return endpt_;
    }

    internal int extended_ymin()
    {
        return extended_ymin_;
    }

    internal int extended_ymax()
    {
        return extended_ymax_;
    }

    internal int sort_key()
    {
        return sort_key_;
    }

    internal int mean_width()
    {
        return mean_width_;
    }

    internal bool intersects_other_lines()
    {
        return intersects_other_lines_;
    }

    internal void set_intersects_other_lines(bool value)
    {
        intersects_other_lines_ = value;
    }

    // tabvector.h: TabVector::set_top_constraints.
    internal void set_top_constraints(ConsList<TabConstraint>? constraints)
    {
        top_constraints_ = constraints;
    }

    // tabvector.h: TabVector::set_bottom_constraints.
    internal void set_bottom_constraints(ConsList<TabConstraint>? constraints)
    {
        bottom_constraints_ = constraints;
    }

    internal ConsList<BLOBNBOX> boxes()
    {
        return boxes_;
    }
}

/// <summary>Maintains a shared set of vertical bounds for related tab vectors.</summary>
internal sealed class TabConstraint
{
    private readonly TabVector vector_;
    private readonly bool is_top_;
    private readonly int y_min_;
    private readonly int y_max_;

    // tabvector.cpp: TabConstraint::TabConstraint.
    private TabConstraint(TabVector vector, bool is_top)
    {
        vector_ = vector;
        is_top_ = is_top;
        if (is_top)
        {
            y_min_ = vector.endpt().y();
            y_max_ = vector.extended_ymax();
        }
        else
        {
            y_max_ = vector.startpt().y();
            y_min_ = vector.extended_ymin();
        }
    }

    // tabvector.cpp: TabConstraint::CreateConstraint.
    internal static void CreateConstraint(TabVector vector, bool is_top)
    {
        ConsList<TabConstraint> constraints = new ConsList<TabConstraint>();
        ConsList<TabConstraint>.Iterator it = new ConsList<TabConstraint>.Iterator(constraints);
        it.AddToEnd(new TabConstraint(vector, is_top));
        if (is_top)
        {
            vector.set_top_constraints(constraints);
        }
        else
        {
            vector.set_bottom_constraints(constraints);
        }
    }

    // tabvector.cpp: TabConstraint::CompatibleConstraints.
    internal static bool CompatibleConstraints(ConsList<TabConstraint>? list1,
                                               ConsList<TabConstraint>? list2)
    {
        if (ReferenceEquals(list1, list2) || list1 == null || list2 == null)
        {
            return false;
        }
        int y_min = -int.MaxValue;
        int y_max = int.MaxValue;
        GetConstraints(list1, ref y_min, ref y_max);
        GetConstraints(list2, ref y_min, ref y_max);
        return y_max >= y_min;
    }

    // tabvector.cpp: TabConstraint::MergeConstraints.
    internal static void MergeConstraints(ConsList<TabConstraint> list1, ConsList<TabConstraint> list2)
    {
        if (ReferenceEquals(list1, list2))
        {
            return;
        }
        ConsList<TabConstraint>.Iterator it = new ConsList<TabConstraint>.Iterator(list2);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            TabConstraint constraint = it.Data();
            if (constraint.is_top_)
            {
                constraint.vector_.set_top_constraints(list1);
            }
            else
            {
                constraint.vector_.set_bottom_constraints(list1);
            }
        }
        ConsList<TabConstraint>.Iterator list1_it = new ConsList<TabConstraint>.Iterator(list1);
        list1_it.AddListBefore(list2);
    }

    // tabvector.cpp: TabConstraint::ApplyConstraints.
    internal static void ApplyConstraints(ConsList<TabConstraint> constraints)
    {
        int y_min = -int.MaxValue;
        int y_max = int.MaxValue;
        GetConstraints(constraints, ref y_min, ref y_max);
        int y = (y_min + y_max) / 2;
        ConsList<TabConstraint>.Iterator it = new ConsList<TabConstraint>.Iterator(constraints);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            TabConstraint constraint = it.Data();
            if (constraint.is_top_)
            {
                constraint.vector_.SetYEnd(y);
                constraint.vector_.set_top_constraints(null);
            }
            else
            {
                constraint.vector_.SetYStart(y);
                constraint.vector_.set_bottom_constraints(null);
            }
        }
        constraints.ShallowClear();
    }

    // tabvector.cpp: TabConstraint::GetConstraints.
    private static void GetConstraints(ConsList<TabConstraint> constraints, ref int y_min, ref int y_max)
    {
        ConsList<TabConstraint>.Iterator it = new ConsList<TabConstraint>.Iterator(constraints);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            TabConstraint constraint = it.Data();
            y_min = Math.Max(y_min, constraint.y_min_);
            y_max = Math.Min(y_max, constraint.y_max_);
        }
    }
}
