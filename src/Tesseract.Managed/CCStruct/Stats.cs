// Port of Tesseract 5.5.5 src/ccstruct/statistc.h and statistc.cpp: the STATS histogram.
//
// Not ported:
// - STATS::print and STATS::print_summary: debug output through tprintf.
// - STATS::plot and STATS::plotline: ScrollView drawing, compiled out with GRAPHICS_DISABLED.
// - The destructor: the managed array is collected.
// Everything else is ported, including the functions the corpus never executes.
//
// Notes on fidelity:
// - int32_t arithmetic wraps (the project builds unchecked), like the native release build.
// - Like upstream, a STATS made with the default constructor has no buckets; set_range on it
//   allocates only when the new width differs from the stored one (0), so set_range(x, x)
//   leaves it without buckets.
// - cluster() reads clusters[0].buckets_ without a null check, and top_n_modes() reads buckets_
//   without one: on a STATS without buckets (or a clusters array that does not match) upstream
//   is undefined behavior and this port throws NullReferenceException or
//   IndexOutOfRangeException.
// - ASSERT_HOST in ile() throws TessErrorException.

using System;
using System.Collections.Generic;
using Tesseract.CCUtil;

namespace Tesseract.CCStruct;

/// <summary>Simple histogram-based statistics for integer values in a known range.</summary>
internal sealed class STATS
{
    private int rangemin_;
    private int rangemax_;
    private int total_count_;
    private int[]? buckets_;

    // statistc.h: STATS::STATS() = default (empty for arrays).
    public STATS()
    {
    }

    // statistc.cpp: STATS::STATS(int32_t, int32_t).
    public STATS(int min_bucket_value, int max_bucket_value)
    {
        if (max_bucket_value < min_bucket_value)
        {
            min_bucket_value = 0;
            max_bucket_value = 1;
        }
        rangemin_ = min_bucket_value;
        rangemax_ = max_bucket_value;
        buckets_ = new int[1 + rangemax_ - rangemin_];
        clear();
    }

    // statistc.cpp: STATS::set_range.
    public bool set_range(int min_bucket_value, int max_bucket_value)
    {
        if (max_bucket_value < min_bucket_value)
        {
            return false;
        }
        if (rangemax_ - rangemin_ != max_bucket_value - min_bucket_value)
        {
            // The array is reused when it is long enough: every access is bounded by the range, not by the length.
            if (buckets_ == null || buckets_.Length < 1 + max_bucket_value - min_bucket_value)
            {
                buckets_ = new int[1 + max_bucket_value - min_bucket_value];
            }
        }
        rangemin_ = min_bucket_value;
        rangemax_ = max_bucket_value;
        clear();
        return true;
    }

    // statistc.cpp: STATS::clear.
    public void clear()
    {
        total_count_ = 0;
        if (buckets_ != null)
        {
            Array.Clear(buckets_, 0, 1 + rangemax_ - rangemin_);
        }
    }

    // statistc.cpp: STATS::add.
    public void add(int value, int count)
    {
        if (buckets_ != null)
        {
            value = Helpers.ClipToRange(value, rangemin_, rangemax_);
            buckets_[value - rangemin_] += count;
            total_count_ += count;
        }
    }

    // statistc.cpp: STATS::mode.
    public int mode()
    {
        if (buckets_ == null)
        {
            return rangemin_;
        }
        int max = buckets_[0];
        int maxindex = 0;
        for (int index = rangemax_ - rangemin_; index > 0; --index)
        {
            if (buckets_[index] > max)
            {
                max = buckets_[index];
                maxindex = index;
            }
        }
        return maxindex + rangemin_;
    }

    // statistc.cpp: STATS::mean.
    public double mean()
    {
        if (buckets_ == null || total_count_ <= 0)
        {
            return (double)rangemin_;
        }
        long sum = 0;
        for (int index = rangemax_ - rangemin_; index >= 0; --index)
        {
            sum += (long)index * buckets_[index];
        }
        return (double)sum / total_count_ + rangemin_;
    }

    // statistc.cpp: STATS::sd.
    public double sd()
    {
        if (buckets_ == null || total_count_ <= 0)
        {
            return 0.0;
        }
        long sum = 0;
        double sqsum = 0.0;
        for (int index = rangemax_ - rangemin_; index >= 0; --index)
        {
            sum += (long)index * buckets_[index];
            sqsum += (double)index * index * buckets_[index];
        }
        double variance = (double)sum / total_count_;
        variance = sqsum / total_count_ - variance * variance;
        if (variance > 0.0)
        {
            return Math.Sqrt(variance);
        }
        return 0.0;
    }

    // statistc.cpp: STATS::ile.
    public double ile(double frac)
    {
        if (buckets_ == null || total_count_ == 0)
        {
            return (double)rangemin_;
        }
        double target = frac * total_count_;
        target = Helpers.ClipToRange(target, 1.0, (double)total_count_);
        int sum = 0;
        int index = 0;
        while (index <= rangemax_ - rangemin_ && sum < target)
        {
            sum += buckets_[index++];
        }
        if (index > 0)
        {
            if (!(buckets_[index - 1] > 0))
            {
                throw new TessErrorException("STATS::ile: ASSERT_HOST(buckets_[index - 1] > 0) failed.");
            }
            return rangemin_ + index - (double)(sum - target) / buckets_[index - 1];
        }
        return (double)rangemin_;
    }

    // statistc.cpp: STATS::min_bucket.
    public int min_bucket()
    {
        if (buckets_ == null || total_count_ == 0)
        {
            return rangemin_;
        }
        int min;
        for (min = 0; min <= rangemax_ - rangemin_ && buckets_[min] == 0; min++)
        {
        }
        return rangemin_ + min;
    }

    // statistc.cpp: STATS::max_bucket.
    public int max_bucket()
    {
        if (buckets_ == null || total_count_ == 0)
        {
            return rangemin_;
        }
        int max;
        for (max = rangemax_ - rangemin_; max > 0 && buckets_[max] == 0; max--)
        {
        }
        return rangemin_ + max;
    }

    // statistc.cpp: STATS::median.
    public double median()
    {
        if (buckets_ == null)
        {
            return (double)rangemin_;
        }
        double median = ile(0.5);
        int median_pile = (int)Math.Floor(median);
        if (total_count_ > 1 && pile_count(median_pile) == 0)
        {
            int min_pile;
            int max_pile;
            // Find preceding non zero pile.
            for (min_pile = median_pile; pile_count(min_pile) == 0; min_pile--)
            {
            }
            // Find following non zero pile.
            for (max_pile = median_pile; pile_count(max_pile) == 0; max_pile++)
            {
            }
            median = (min_pile + max_pile) / 2.0;
        }
        return median;
    }

    // statistc.h: STATS::pile_count.
    public int pile_count(int value)
    {
        if (buckets_ == null)
        {
            return 0;
        }
        if (value <= rangemin_)
        {
            return buckets_[0];
        }
        if (value >= rangemax_)
        {
            return buckets_[rangemax_ - rangemin_];
        }
        return buckets_[value - rangemin_];
    }

    // statistc.h: STATS::get_total.
    public int get_total()
    {
        return total_count_;
    }

    // statistc.cpp: STATS::local_min.
    public bool local_min(int x)
    {
        if (buckets_ == null)
        {
            return false;
        }
        x = Helpers.ClipToRange(x, rangemin_, rangemax_) - rangemin_;
        if (buckets_[x] == 0)
        {
            return true;
        }
        int index;
        for (index = x - 1; index >= 0 && buckets_[index] == buckets_[x]; --index)
        {
        }
        if (index >= 0 && buckets_[index] < buckets_[x])
        {
            return false;
        }
        for (index = x + 1; index <= rangemax_ - rangemin_ && buckets_[index] == buckets_[x]; ++index)
        {
        }
        if (index <= rangemax_ - rangemin_ && buckets_[index] < buckets_[x])
        {
            return false;
        }
        return true;
    }

    // statistc.cpp: STATS::smooth.
    public void smooth(int factor)
    {
        if (buckets_ == null || factor < 2)
        {
            return;
        }
        STATS result = new STATS(rangemin_, rangemax_);
        int entrycount = 1 + rangemax_ - rangemin_;
        // Offsets beyond the last bucket contribute nothing.
        int maxoffset = Math.Min(factor, entrycount);
        for (int entry = 0; entry < entrycount; entry++)
        {
            // Centre weight.
            int count = buckets_[entry] * factor;
            for (int offset = 1; offset < maxoffset; offset++)
            {
                if (entry - offset >= 0)
                {
                    count += buckets_[entry - offset] * (factor - offset);
                }
                if (entry + offset < entrycount)
                {
                    count += buckets_[entry + offset] * (factor - offset);
                }
            }
            result.add(entry + rangemin_, count);
        }
        total_count_ = result.total_count_;
        Array.Copy(result.buckets_!, buckets_, entrycount);
    }

    // statistc.cpp: STATS::cluster.
    public int cluster(float lower, float upper, float multiple, int max_clusters, STATS[] clusters)
    {
        bool new_cluster;
        float[] centres;
        int entry;
        int cluster;
        int best_cluster;
        int new_centre = 0;
        int new_mode;
        int count;
        float dist;
        float min_dist;
        int cluster_count;

        if (buckets_ == null || max_clusters < 1)
        {
            return 0;
        }
        centres = new float[max_clusters + 1];
        for (cluster_count = 1;
             cluster_count <= max_clusters && clusters[cluster_count].buckets_ != null &&
             clusters[cluster_count].total_count_ > 0;
             cluster_count++)
        {
            centres[cluster_count] = (float)clusters[cluster_count].ile(0.5);
            new_centre = clusters[cluster_count].mode();
            for (entry = new_centre - 1; centres[cluster_count] - entry < lower && entry >= rangemin_ &&
                                         pile_count(entry) <= pile_count(entry + 1);
                 entry--)
            {
                count = pile_count(entry) - clusters[0].pile_count(entry);
                if (count > 0)
                {
                    clusters[cluster_count].add(entry, count);
                    clusters[0].add(entry, count);
                }
            }
            for (entry = new_centre + 1; entry - centres[cluster_count] < lower && entry <= rangemax_ &&
                                         pile_count(entry) <= pile_count(entry - 1);
                 entry++)
            {
                count = pile_count(entry) - clusters[0].pile_count(entry);
                if (count > 0)
                {
                    clusters[cluster_count].add(entry, count);
                    clusters[0].add(entry, count);
                }
            }
        }
        cluster_count--;

        if (cluster_count == 0)
        {
            clusters[0].set_range(rangemin_, rangemax_);
        }
        do
        {
            new_cluster = false;
            new_mode = 0;
            for (entry = 0; entry <= rangemax_ - rangemin_; entry++)
            {
                count = buckets_[entry] - clusters[0].buckets_![entry];
                // Remaining pile.
                if (count > 0)
                {
                    min_dist = (float)int.MaxValue;
                    best_cluster = 0;
                    for (cluster = 1; cluster <= cluster_count; cluster++)
                    {
                        dist = entry + rangemin_ - centres[cluster];
                        if (dist < 0)
                        {
                            dist = -dist;
                        }
                        if (dist < min_dist)
                        {
                            min_dist = dist;
                            best_cluster = cluster;
                        }
                    }
                    if (min_dist > upper &&
                        (best_cluster == 0 || entry + rangemin_ > centres[best_cluster] * multiple ||
                         entry + rangemin_ < centres[best_cluster] / multiple))
                    {
                        if (count > new_mode)
                        {
                            new_mode = count;
                            new_centre = entry + rangemin_;
                        }
                    }
                }
            }
            // Need new and room.
            if (new_mode > 0 && cluster_count < max_clusters)
            {
                cluster_count++;
                new_cluster = true;
                if (!clusters[cluster_count].set_range(rangemin_, rangemax_))
                {
                    return 0;
                }
                centres[cluster_count] = (float)new_centre;
                clusters[cluster_count].add(new_centre, new_mode);
                clusters[0].add(new_centre, new_mode);
                for (entry = new_centre - 1; centres[cluster_count] - entry < lower && entry >= rangemin_ &&
                                             pile_count(entry) <= pile_count(entry + 1);
                     entry--)
                {
                    count = pile_count(entry) - clusters[0].pile_count(entry);
                    if (count > 0)
                    {
                        clusters[cluster_count].add(entry, count);
                        clusters[0].add(entry, count);
                    }
                }
                for (entry = new_centre + 1; entry - centres[cluster_count] < lower && entry <= rangemax_ &&
                                             pile_count(entry) <= pile_count(entry - 1);
                     entry++)
                {
                    count = pile_count(entry) - clusters[0].pile_count(entry);
                    if (count > 0)
                    {
                        clusters[cluster_count].add(entry, count);
                        clusters[0].add(entry, count);
                    }
                }
                centres[cluster_count] = (float)clusters[cluster_count].ile(0.5);
            }
        }
        while (new_cluster && cluster_count < max_clusters);
        return cluster_count;
    }

    // statistc.cpp: GatherPeak (static helper of top_n_modes). Tests that the current index is
    // still part of the peak and gathers the data into the peak.
    private static bool GatherPeak(int index, int[] src_buckets, int[] used_buckets, ref int prev_count,
                                   ref int total_count, ref double total_value)
    {
        int pile_count = src_buckets[index] - used_buckets[index];
        if (pile_count <= prev_count && pile_count > 0)
        {
            // Accumulate count and index.count product.
            total_count += pile_count;
            total_value += index * pile_count;
            // Mark this index as used.
            used_buckets[index] = src_buckets[index];
            prev_count = pile_count;
            return true;
        }
        return false;
    }

    // statistc.cpp: STATS::top_n_modes.
    public int top_n_modes(int max_modes, List<KDPairInc<float, int>> modes)
    {
        if (max_modes <= 0)
        {
            return 0;
        }
        int src_count = 1 + rangemax_ - rangemin_;
        // Used copies the counts in buckets_ as they get used.
        STATS used = new STATS(rangemin_, rangemax_);
        int[] src = buckets_!;
        int[] usedBuckets = used.buckets_!;
        modes.Clear();
        // Total count of the smallest peak found so far.
        int least_count = 1;
        // The seed for each peak is the biggest unused pile (the first of equals). The non-empty
        // piles are stable-sorted once to give all the seeds in order.
        List<int> seeds = new List<int>();
        for (int src_index = 0; src_index < src_count; src_index++)
        {
            if (src[src_index] > 0)
            {
                seeds.Add(src_index);
            }
        }
        int[] seedArray = seeds.ToArray();
        StdAlgorithms.StableSort<int>(seedArray, (i1, i2) => src[i1] > src[i2]);
        foreach (int max_index in seedArray)
        {
            // Mode that is used as a seed for the peak, unless it is already used.
            int max_count = src[max_index] - usedBuckets[max_index];
            if (max_count > 0)
            {
                // Copy the bucket count to used so it doesn't get found again.
                usedBuckets[max_index] = max_count;
                // Get the entire peak.
                double total_value = max_index * max_count;
                int total_count = max_count;
                int prev_pile = max_count;
                for (int offset = 1; max_index + offset < src_count; ++offset)
                {
                    if (!GatherPeak(max_index + offset, src, usedBuckets, ref prev_pile, ref total_count,
                                    ref total_value))
                    {
                        break;
                    }
                }
                prev_pile = src[max_index];
                for (int offset = 1; max_index - offset >= 0; ++offset)
                {
                    if (!GatherPeak(max_index - offset, src, usedBuckets, ref prev_pile, ref total_count,
                                    ref total_value))
                    {
                        break;
                    }
                }
                if (total_count > least_count || modes.Count < max_modes)
                {
                    // We definitely want this mode, so if we have enough discard the least.
                    if (modes.Count == max_modes)
                    {
                        modes.RemoveRange(max_modes - 1, modes.Count - (max_modes - 1));
                    }
                    int target_index = 0;
                    // Linear search for the target insertion point.
                    while (target_index < modes.Count && modes[target_index].data() >= total_count)
                    {
                        ++target_index;
                    }
                    float peak_mean = (float)(total_value / total_count + rangemin_);
                    modes.Insert(target_index, new KDPairInc<float, int>(peak_mean, total_count));
                    least_count = modes[modes.Count - 1].data();
                }
            }
        }
        return modes.Count;
    }
}
