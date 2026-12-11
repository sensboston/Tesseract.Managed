// Port of Tesseract 5.5.5 SquishedDawg from src/dict/dawg.h and src/dict/dawg.cpp: a read-only
// compacted dawg stored as a contiguous array of edge records.
//
// Not ported (not called on the LSTM recognition path; they build or write dawgs for the
// training tools):
//   - the constructor from an edge array (called only by Trie::trie_to_dawg),
//   - write_squished_dawg, build_node_map, print_all and the clear/set helpers that only the
//     writer uses (set_next_node, set_empty_edge, clear_all_edges, clear_marker_flag,
//     backward_edge).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

namespace Tesseract.Dict;

/// <summary>
/// Concrete class that can operate on a compacted (squished) Dawg. This class is read-only in
/// the sense that new words cannot be added to an instance of SquishedDawg. The underlying
/// representation of the nodes and edges is stored as a contiguous EDGE_ARRAY read from file
/// (dawg.h: class SquishedDawg).
/// </summary>
internal sealed class SquishedDawg : Dawg
{
    // dawg.h: SquishedDawg::edges_, num_edges_ and num_forward_edges_in_node0.
    private ulong[]? edges_;
    private uint num_edges_;
    private int num_forward_edges_in_node0;

    // dawg.h: SquishedDawg(DawgType, const std::string &lang, PermuterType, int debug_level).
    internal SquishedDawg(DawgType type, string lang, PermuterType perm, int debug_level)
        : base(type, lang, perm, debug_level)
    {
    }

    // dawg.h: SquishedDawg(const char *filename, DawgType, ...). ASSERT_HOST failures throw.
    internal SquishedDawg(string filename, DawgType type, string lang, PermuterType perm, int debug_level)
        : base(type, lang, perm, debug_level)
    {
        var file = new TFile();
        if (!file.Open(filename))
        {
            throw new TessErrorException("SquishedDawg: cannot open " + filename);
        }
        if (!read_squished_dawg(file))
        {
            throw new TessErrorException("SquishedDawg: cannot read " + filename);
        }
        num_forward_edges_in_node0 = num_forward_edges(0);
    }

    // dawg.h: SquishedDawg::Load. Loads using the given TFile. Returns false on failure.
    internal bool Load(TFile fp)
    {
        if (!read_squished_dawg(fp))
        {
            return false;
        }
        num_forward_edges_in_node0 = num_forward_edges(0);
        return true;
    }

    // dawg.h: SquishedDawg::NumEdges.
    internal uint NumEdges()
    {
        return num_edges_;
    }

    // dawg.cpp: SquishedDawg::edge_char_of. Returns the edge that corresponds to the letter
    // out of this node.
    internal override long edge_char_of(long node, int unichar_id, bool word_end)
    {
        var edge = node;
        if (node == 0)
        {
            // binary search
            long start = 0;
            long end = num_forward_edges_in_node0 - 1;
            int compare;
            while (start <= end)
            {
                edge = (start + end) >> 1; // (start + end) / 2
                compare = given_greater_than_edge_rec(NO_EDGE, word_end, unichar_id, edges_![edge]);
                if (compare == 0)
                {
                    // given == vec[k]
                    return edge;
                }
                else if (compare == 1)
                {
                    // given > vec[k]
                    start = edge + 1;
                }
                else
                {
                    // given < vec[k]
                    end = edge - 1;
                }
            }
        }
        else
        {
            // linear search
            if (edge != NO_EDGE && edge_occupied(edge))
            {
                do
                {
                    if (unichar_id_from_edge_rec(edges_![edge]) == unichar_id &&
                        (!word_end || end_of_word_from_edge_rec(edges_![edge])))
                    {
                        return edge;
                    }
                    if (last_edge(edge))
                    {
                        break;
                    }
                    ++edge;
                }
                while (edge < num_edges_);
            }
        }
        return NO_EDGE; // not found
    }

    // dawg.h: SquishedDawg::unichar_ids_of. Fills the given list with all the unichar ids (and
    // the corresponding EDGE_REFs) for which there is an edge out of this node. The NO_EDGE
    // test comes first here: upstream reads edges_[NO_EDGE] before it.
    internal override void unichar_ids_of(long node, List<NodeChild> vec, bool word_end)
    {
        var edge = node;
        if (edge == NO_EDGE || !edge_occupied(edge))
        {
            return;
        }
        // We don't expect any backward edges to be present when this function is called.
        do
        {
            if (!word_end || end_of_word_from_edge_rec(edges_![edge]))
            {
                vec.Add(new NodeChild(unichar_id_from_edge_rec(edges_![edge]), edge));
            }
            if (last_edge(edge))
            {
                break;
            }
            ++edge;
        }
        while (edge < num_edges_);
    }

    // dawg.h: SquishedDawg::next_node.
    internal override long next_node(long edge)
    {
        return next_node_from_edge_rec(edges_![edge]);
    }

    // dawg.h: SquishedDawg::end_of_word.
    internal override bool end_of_word(long edge_ref)
    {
        return end_of_word_from_edge_rec(edges_![edge_ref]);
    }

    // dawg.h: SquishedDawg::edge_letter.
    internal override int edge_letter(long edge_ref)
    {
        return unichar_id_from_edge_rec(edges_![edge_ref]);
    }

    // dawg.h: SquishedDawg::forward_edge. Returns true if this edge is in the forward direction.
    private bool forward_edge(long edge_ref)
    {
        return edge_occupied(edge_ref) && FORWARD_EDGE == direction_from_edge_rec(edges_![edge_ref]);
    }

    // dawg.h: SquishedDawg::backward_edge. Returns true if this edge is in the backward direction.
    private bool backward_edge(long edge_ref)
    {
        return edge_occupied(edge_ref) && BACKWARD_EDGE == direction_from_edge_rec(edges_![edge_ref]);
    }

    // dawg.h: SquishedDawg::edge_occupied. Returns true if the edge spot in this location is occupied.
    private bool edge_occupied(long edge_ref)
    {
        return edges_![edge_ref] != next_node_mask_;
    }

    // dawg.h: SquishedDawg::last_edge. Returns true if this edge is the last edge in a sequence.
    private bool last_edge(long edge_ref)
    {
        return (edges_![edge_ref] & (MARKER_FLAG << flag_start_bit_)) != 0;
    }

    // dawg.cpp: SquishedDawg::num_forward_edges. Counts and returns the number of forward
    // edges in this node.
    private int num_forward_edges(long node)
    {
        var edge = node;
        var num = 0;

        if (forward_edge(edge))
        {
            do
            {
                num++;
                if (last_edge(edge))
                {
                    break;
                }
                ++edge;
            }
            while (edge < num_edges_);
        }

        return num;
    }

    // dawg.cpp: SquishedDawg::print_node. Prints the contents of the node indicated by the
    // given NODE_REF. At most max_num_edges will be printed.
    internal override void print_node(long node, int max_num_edges)
    {
        if (node == NO_EDGE)
        {
            return; // nothing to print
        }

        var edge = node;
        const string forward_string = "FORWARD";
        const string backward_string = "       ";

        const string last_string = "LAST";
        const string not_last_string = "    ";

        const string eow_string = "EOW";
        const string not_eow_string = "   ";

        if (edge_occupied(edge))
        {
            do
            {
                var direction = forward_edge(edge) ? forward_string : backward_string;
                var is_last = last_edge(edge) ? last_string : not_last_string;
                var eow = end_of_word(edge) ? eow_string : not_eow_string;

                var unichar_id = edge_letter(edge);
                TessLog.TPrintf(Format(edge) + " : next = " + Format(next_node(edge)) + ", unichar_id = " +
                                unichar_id.ToString(CultureInfo.InvariantCulture) + ", " + direction + " " + is_last + " " + eow + "\n");

                if (edge - node > max_num_edges)
                {
                    return;
                }
                if (last_edge(edge))
                {
                    ++edge; // Advance past the last forward edge.
                    break;
                }
                ++edge;
            }
            while (edge < num_edges_);

            if (edge < num_edges_ && edge_occupied(edge) && backward_edge(edge))
            {
                do
                {
                    var direction = forward_edge(edge) ? forward_string : backward_string;
                    var is_last = last_edge(edge) ? last_string : not_last_string;
                    var eow = end_of_word(edge) ? eow_string : not_eow_string;

                    var unichar_id = edge_letter(edge);
                    TessLog.TPrintf(Format(edge) + " : next = " + Format(next_node(edge)) + ", unichar_id = " +
                                    unichar_id.ToString(CultureInfo.InvariantCulture) + ", " + direction + " " + is_last + " " + eow + "\n");

                    if (edge - node > MAX_NODE_EDGES_DISPLAY)
                    {
                        return;
                    }
                    if (last_edge(edge))
                    {
                        break;
                    }
                    ++edge;
                }
                while (edge < num_edges_);
            }
        }
        else
        {
            TessLog.TPrintf(Format(node) + " : no edges in this node\n");
        }
        TessLog.TPrintf("\n");
    }

    // dawg.cpp: SquishedDawg::print_edge. Prints the contents of an edge indicated by the
    // given EDGE_REF.
    private void print_edge(long edge)
    {
        if (edge == NO_EDGE)
        {
            TessLog.TPrintf("NO_EDGE\n");
        }
        else
        {
            TessLog.TPrintf(Format(edge) + " : next = " + Format(next_node(edge)) + ", unichar_id = '" +
                            edge_letter(edge).ToString(CultureInfo.InvariantCulture) + "', " +
                            (forward_edge(edge) ? "FORWARD" : "       ") + " " +
                            (last_edge(edge) ? "LAST" : "    ") + " " +
                            (end_of_word(edge) ? "EOW" : string.Empty) + "\n");
        }
    }

    // REFFORMAT ("%" PRId64).
    private static string Format(long value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    // Releases the edges after a failed read (upstream: delete[] edges_; edges_ = nullptr;
    // num_edges_ = 0;).
    private bool read_failed()
    {
        edges_ = null;
        num_edges_ = 0;
        return false;
    }

    // dawg.cpp: SquishedDawg::read_squished_dawg. Reads SquishedDawg from a file.
    private bool read_squished_dawg(TFile file)
    {
        if (debug_level_ != 0)
        {
            TessLog.TPrintf("Reading squished dawg\n");
        }

        // Read the magic number and check that it matches kDawgMagicNumber, as auto-endian
        // fixing should make sure it is always correct.
        if (!file.DeSerialize(out short magic))
        {
            return false;
        }
        if (magic != kDawgMagicNumber)
        {
            TessLog.TPrintf("Bad magic number on dawg: " + magic.ToString(CultureInfo.InvariantCulture) + " vs " +
                            kDawgMagicNumber.ToString(CultureInfo.InvariantCulture) + "\n");
            return false;
        }

        if (!file.DeSerialize(out uint unicharset_size))
        {
            return false;
        }
        // No unicharset is larger than MAX_NUM_CLASSES (see UNICHARSET::load_via_fgets), and
        // the node length check below relies on it.
        if (unicharset_size == 0 || unicharset_size > MatchDefs.MAX_NUM_CLASSES)
        {
            TessLog.TPrintf("Bad dawg unicharset_size " + unicharset_size.ToString(CultureInfo.InvariantCulture) + "\n");
            return false;
        }
        if (!file.DeSerialize(out num_edges_))
        {
            return false;
        }
        if (num_edges_ == 0)
        {
            TessLog.TPrintf("Empty dawg: num_edges is 0\n");
            return false;
        }
        // Hard upper bound to prevent resource-exhaustion DoS.
        if (num_edges_ > 50000000)
        {
            TessLog.TPrintf("Dawg num_edges " + num_edges_.ToString(CultureInfo.InvariantCulture) + " exceeds hard limit\n");
            return false;
        }
        // Reject if the declared edge count exceeds the remaining component bytes.
        if (num_edges_ > (ulong)file.RemainingBytes / sizeof(ulong))
        {
            TessLog.TPrintf("Dawg num_edges " + num_edges_.ToString(CultureInfo.InvariantCulture) + " exceeds remaining data\n");
            return false;
        }
        init((int)unicharset_size);

        edges_ = new ulong[num_edges_];
        if (!file.DeSerialize(edges_.AsSpan(0, (int)num_edges_)))
        {
            return read_failed();
        }
        // A node has at most one edge per unichar id (0..unicharset_size), and
        // edge_char_of() searches it linearly from wherever next_node points up to the next
        // marker flag, so limit the distance between two marker flags.
        uint run_length = 0;
        for (uint i = 0; i < num_edges_; ++i)
        {
            if (++run_length > unicharset_size + 1)
            {
                TessLog.TPrintf("Dawg node run at edge " + i.ToString(CultureInfo.InvariantCulture) + " exceeds unicharset_size " +
                                unicharset_size.ToString(CultureInfo.InvariantCulture) + "\n");
                return read_failed();
            }
            if (last_edge(i))
            {
                run_length = 0;
            }
        }
        // Validate the loaded edge structure: check that next_node values are in bounds and
        // that forward edge runs are properly terminated.
        for (uint i = 0; i < num_edges_; ++i)
        {
            if (edges_[i] == next_node_mask_)
            {
                continue; // Empty slot.
            }
            if (forward_edge(i))
            {
                // Validate the entire forward-edge run and skip to its terminator.
                var terminated = false;
                var j = i;
                do
                {
                    var nj = next_node_from_edge_rec(edges_[j]);
                    if (nj != 0 && (uint)nj >= num_edges_)
                    {
                        TessLog.TPrintf("Dawg edge " + j.ToString(CultureInfo.InvariantCulture) + " has out-of-bounds next_node\n");
                        return read_failed();
                    }
                    if (last_edge(j))
                    {
                        terminated = true;
                        i = j; // Advance outer loop past the terminator.
                        break;
                    }
                    ++j;
                }
                while (j < num_edges_);
                if (!terminated)
                {
                    TessLog.TPrintf("Dawg forward edge run starting at " + i.ToString(CultureInfo.InvariantCulture) + " is not terminated\n");
                    return read_failed();
                }
            }
            else
            {
                var next = next_node_from_edge_rec(edges_[i]);
                if (next != 0 && (uint)next >= num_edges_)
                {
                    TessLog.TPrintf("Dawg edge " + i.ToString(CultureInfo.InvariantCulture) + " has out-of-bounds next_node\n");
                    return read_failed();
                }
            }
        }
        if (debug_level_ > 2)
        {
            TessLog.TPrintf("type: " + ((int)type_).ToString(CultureInfo.InvariantCulture) + " lang: " + lang_ + " perm: " +
                            ((int)perm_).ToString(CultureInfo.InvariantCulture) + " unicharset_size: " +
                            unicharset_size_.ToString(CultureInfo.InvariantCulture) + " num_edges: " +
                            num_edges_.ToString(CultureInfo.InvariantCulture) + "\n");
            for (long edge = 0; edge < num_edges_; ++edge)
            {
                print_edge(edge);
            }
        }
        return true;
    }
}
