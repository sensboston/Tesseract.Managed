// Port of Tesseract 5.5.5 src/lstm/recodebeam.h and src/lstm/recodebeam.cpp (M2.6).
//
// Ported: NodeContinuation, TopNState, RecodeNode, RecodePair, RecodeHeap, RecodeBeamSearch
// (the constructor, Decode for NetworkIO and for a float array, DecodeSecondaryBeams,
// ExtractBestPathAsLabels, ExtractBestPathAsUnicharIds, extractSymbolChoices,
// segmentTimestepsByCharacters, combineSegmentedTimesteps, calculateCharBoundaries,
// ExtractPathAsUnicharIds, ComputeTopN, ComputeSecTopN, DecodeStep, DecodeSecondaryStep,
// SaveMostCertainChoices, ContinueContext, ContinueUnichar, ContinueDawg,
// PushInitialDawgIfBetter, PushDupOrNoDawgIfBetter, both PushHeapIfBetter, UpdateHeapIfMatched,
// ComputeCodeHash, ExtractBestPaths, both ExtractPath, ExtractBestPathAsWords, InitializeWord).
// ExtractBestPathAsWordsFront is the part of ExtractBestPathAsWords before the first WERD_RES; it is
// kept for the tests of the beam search alone.
//
// Not ported:
// - The debug printing: RecodeNode::Print, PrintBeam2, DebugBeams, DebugBeamPos, DebugPath,
//   DebugUnicharPath and the debug branches of DecodeStep and DecodeSecondaryStep (the "debug"
//   argument of ExtractBestPathAsUnicharIds is accepted and ignored).
//
// Differences that follow from managed memory, none of them changes a result:
// - RecodeNode is a class. Upstream keeps nodes by value inside the heaps and moves the
//   DawgPositionVector from node to node (the copy constructor and operator= of RecodeNode move
//   "dawgs"). Here the heaps hold references to nodes, and a node pool and a pool of
//   DawgPositionVector give the same ownership: a node that leaves a heap (pop, replace, Clear) is
//   returned to the pool together with its dawgs, so a decode makes no allocations per time step
//   once the pools are warm.
// - prefix and full_code of ContinueContext, the DawgArgs and the initial_dawgs vector of ContinueDawg
//   are members that are reset before every use.
// - DecodeStep and DecodeSecondaryStep share one private method (they differ only in the list of beams
//   and in beam_size_).
using System;
using System.Collections.Generic;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using Tesseract.Dict;
using DictClass = Tesseract.Dict.Dict;
using BLOB_CHOICE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOB_CHOICE>.Iterator;
using BLOB_CHOICE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOB_CHOICE>;
using C_BLOB_IT =Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>.Iterator;
using C_BLOB_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>;

namespace Tesseract.Lstm;

/// <summary>recodebeam.h: NodeContinuation. What can follow the current node.</summary>
internal enum NodeContinuation
{
    NC_ANYTHING, // This node used just its own score, so anything can follow.
    NC_ONLY_DUP, // The current node combined another score with the score for itself, without a
                 // stand-alone duplicate before, so must be followed by a stand-alone duplicate.
    NC_NO_DUP,   // The current node combined another score with the score for itself, after a
                 // stand-alone, so can only be followed by something other than a duplicate.
    NC_COUNT
}

/// <summary>recodebeam.h: TopNState. The top-n status of a code.</summary>
internal enum TopNState
{
    TN_TOP2,     // Winner or 2nd.
    TN_TOPN,     // Runner up in top-n, but not 1st or 2nd.
    TN_ALSO_RAN, // Not in the top-n.
    TN_COUNT
}

/// <summary>recodebeam.h: struct RecodeNode. Lattice element for the re-encode beam search.</summary>
internal sealed class RecodeNode
{
    // The re-encoded code here = index to network output.
    internal int code;

    // The decoded unichar_id is only valid for the final code of a sequence.
    internal int unichar_id;

    // The type of permuter active at this point. Intervals between start_of_word and end_of_word
    // make valid words of type given by permuter where end_of_word is true.
    internal PermuterType permuter;

    // True if this is the initial dawg state.
    internal bool start_of_dawg;

    // True if this is the first node in a dictionary word.
    internal bool start_of_word;

    // True if this represents a valid candidate end of word position.
    internal bool end_of_word;

    // True if this->code is a duplicate of prev->code.
    internal bool duplicate;

    // Certainty (log prob) of (just) this position.
    internal float certainty;

    // Total certainty of the path to this position.
    internal float score;

    // The previous node in this chain.
    internal RecodeNode? prev;

    // The currently active dawgs at this position. Owned (given back to the pool of the search).
    internal DawgPositionVector? dawgs;

    // A hash of all codes in the prefix and this->code as well. Used for duplicate path removal.
    internal ulong code_hash;

    // recodebeam.h: RecodeNode::RecodeNode().
    internal RecodeNode()
    {
        code = -1;
        unichar_id = UNICHAR.INVALID_UNICHAR_ID;
        permuter = PermuterType.TOP_CHOICE_PERM;
        start_of_dawg = false;
        start_of_word = false;
        end_of_word = false;
        duplicate = false;
        certainty = 0.0f;
        score = 0.0f;
        prev = null;
        dawgs = null;
        code_hash = 0;
    }

    // recodebeam.h: RecodeNode::RecodeNode(int c, int uni_id, ...). Sets all members; the previous dawgs
    // are not released here (the caller does that through RecodeBeamSearch).
    internal void Set(int c, int uni_id, PermuterType perm, bool dawg_start, bool word_start, bool end,
                      bool dup, float cert, float s, RecodeNode? p, DawgPositionVector? d, ulong hash)
    {
        code = c;
        unichar_id = uni_id;
        permuter = perm;
        start_of_dawg = dawg_start;
        start_of_word = word_start;
        end_of_word = end;
        duplicate = dup;
        certainty = cert;
        score = s;
        prev = p;
        dawgs = d;
        code_hash = hash;
    }

    // recodebeam.h: RecodeNode::operator= (and the copy constructor). Copies every member and moves the
    // dawgs from src: src.dawgs is null afterwards. The dawgs this node held before must have been
    // released by the caller (RecodeBeamSearch.MoveNode does it).
    internal void TakeFrom(RecodeNode src)
    {
        code = src.code;
        unichar_id = src.unichar_id;
        permuter = src.permuter;
        start_of_dawg = src.start_of_dawg;
        start_of_word = src.start_of_word;
        end_of_word = src.end_of_word;
        duplicate = src.duplicate;
        certainty = src.certainty;
        score = src.score;
        prev = src.prev;
        dawgs = src.dawgs;
        code_hash = src.code_hash;
        src.dawgs = null;
    }
}

/// <summary>
/// Holds the entire beam search for the recognition of a text line (recodebeam.h: class
/// RecodeBeamSearch).
/// </summary>
internal sealed class RecodeBeamSearch
{
    // The beam width at each code position (recodebeam.cpp: kBeamWidths).
    private static readonly int[] kBeamWidths = { 5, 10, 16, 16, 16, 16, 16, 16, 16, 16 };

    // Clipping value for certainty inside Tesseract. Reflects the minimum value of certainty that will
    // be returned by ExtractBestPathAsUnicharIds.
    internal const float kMinCertainty = -20.0f;

    // Number of different code lengths for which we have a separate beam.
    internal const int kNumLengths = RecodedCharID.kMaxCodeLen + 1;

    // Total number of beams: dawg/nodawg * number of NodeContinuation * number of different lengths.
    internal const int kNumBeams = 2 * (int)NodeContinuation.NC_COUNT * kNumLengths;

    // recodebeam.h: LengthFromBeamsIndex.
    internal static int LengthFromBeamsIndex(int index)
    {
        return index % kNumLengths;
    }

    // recodebeam.h: ContinuationFromBeamsIndex.
    internal static NodeContinuation ContinuationFromBeamsIndex(int index)
    {
        return (NodeContinuation)((index / kNumLengths) % (int)NodeContinuation.NC_COUNT);
    }

    // recodebeam.h: IsDawgFromBeamsIndex.
    internal static bool IsDawgFromBeamsIndex(int index)
    {
        return index / (kNumLengths * (int)NodeContinuation.NC_COUNT) > 0;
    }

    // recodebeam.h: BeamIndex. Computes a beams_ index from the given factors.
    internal static int BeamIndex(bool is_dawg, NodeContinuation cont, int length)
    {
        return ((is_dawg ? 1 : 0) * (int)NodeContinuation.NC_COUNT + (int)cont) * kNumLengths + length;
    }

    // The comparator of the segmented-beam candidate sort as a value type: the generic sort calls it directly,
    // not through a Func (NativeAOT cannot inline a delegate call).
    private readonly struct RecodeNodeScoreGreater : ILessThan<RecodeNode>
    {
        public bool Less(RecodeNode first, RecodeNode second) => first.score > second.score;
    }

    // One entry of the timesteps, segmentedTimesteps and ctc_choices vectors: the character as UTF-8
    // bytes (upstream const char *) and the probability or rating.
    internal readonly struct Choice
    {
        internal readonly byte[] Character;
        internal readonly float Value;

        internal Choice(byte[] character, float value)
        {
            Character = character;
            Value = value;
        }
    }

    // recodebeam.h: struct RecodeBeam. The data for a single time-step position of the output.
    private sealed class RecodeBeam
    {
        // A separate beam for each combination of code length, NodeContinuation, and dictionary flag.
        // Each heap is stored with the WORST result at the top, so we can quickly get the top-n values.
        internal readonly GenericHeap<KDPairInc<double, RecodeNode>>[] beams_ =
            new GenericHeap<KDPairInc<double, RecodeNode>>[kNumBeams];

        // While the language model is only a single word dictionary, we can use word starts as a choke
        // point in the beam, and keep only a single dict start node at each step (for each
        // NodeContinuation type).
        internal readonly RecodeNode[] best_initial_dawgs_ = new RecodeNode[(int)NodeContinuation.NC_COUNT];

        internal RecodeBeam()
        {
            for (int i = 0; i < beams_.Length; ++i)
            {
                beams_[i] = new GenericHeap<KDPairInc<double, RecodeNode>>();
            }
            for (int i = 0; i < best_initial_dawgs_.Length; ++i)
            {
                best_initial_dawgs_[i] = new RecodeNode();
            }
        }

        // recodebeam.h: RecodeBeam::Clear. Resets to the initial state without deleting all the memory.
        internal void Clear(RecodeBeamSearch owner)
        {
            foreach (var beam in beams_)
            {
                List<KDPairInc<double, RecodeNode>> items = beam.heap();
                for (int i = 0; i < items.Count; ++i)
                {
                    owner.ReleaseNode(items[i].Data);
                }
                beam.clear();
            }
            foreach (var best_initial_dawg in best_initial_dawgs_)
            {
                owner.ResetNode(best_initial_dawg);
            }
        }
    }

    // The encoder/decoder that we will be using.
    private readonly UnicharCompress recoder_;

    // The beam for each timestep in the output.
    private readonly List<RecodeBeam> beam_ = new List<RecodeBeam>();

    // Secondary Beam for Results with less Probability.
    private readonly List<RecodeBeam> secondary_beam_ = new List<RecodeBeam>();

    // The number of timesteps valid in beam_.
    private int beam_size_;

    // A flag to indicate which outputs are the top-n choices. Current timestep only.
    private TopNState[] top_n_flags_ = Array.Empty<TopNState>();

    // A record of the highest and second scoring codes.
    private int top_code_;
    private int second_code_;

    // Heap used to compute the top_n_flags_.
    private readonly GenericHeap<KDPairInc<float, int>> top_heap_ = new GenericHeap<KDPairInc<float, int>>();

    // Borrowed pointer to the dictionary to use in the search.
    private readonly DictClass? dict_;

    // True if the language is space-delimited, which is true for most languages except chi*, jpn, tha.
    private readonly bool space_delimited_;

    // True if the input is simple text, ie adjacent equal chars are not to be eliminated.
    private readonly bool is_simple_text_;

    // The encoded (class label) of the null/reject character.
    private readonly int null_char_;

    // Pools (see the header of the file).
    private readonly Stack<RecodeNode> node_pool_ = new Stack<RecodeNode>();
    private readonly Stack<DawgPositionVector> dawgs_pool_ = new Stack<DawgPositionVector>();

    // Scratch objects of ContinueContext and ContinueDawg.
    private readonly RecodedCharID prefix_ = new RecodedCharID();
    private readonly RecodedCharID full_code_ = new RecodedCharID();
    private readonly DawgPositionVector initial_dawgs_ = new DawgPositionVector();
    private readonly DawgArgs dawg_args_ = new DawgArgs(new DawgPositionVector(), new DawgPositionVector(),
                                                        PermuterType.NO_PERM);

    // Stores the alternative characters of every timestep together with their probability.
    internal List<List<Choice>> timesteps = new List<List<Choice>>();
    internal List<List<List<Choice>>> segmentedTimesteps = new List<List<List<Choice>>>();

    // Stores the character choices found in the ctc algorithm.
    internal List<List<Choice>> ctc_choices = new List<List<Choice>>();

    // Stores all unicharids which are excluded for future iterations.
    internal List<HashSet<int>> excludedUnichars = new List<HashSet<int>>();

    // Stores the character boundaries regarding timesteps.
    internal List<int> character_boundaries_ = new List<int>();

    // recodebeam.cpp: RecodeBeamSearch::RecodeBeamSearch. Borrows the dictionary, which is expected to
    // survive until this is deleted.
    internal RecodeBeamSearch(UnicharCompress recoder, int null_char, bool simple_text, DictClass? dict)
    {
        recoder_ = recoder;
        beam_size_ = 0;
        top_code_ = -1;
        second_code_ = -1;
        dict_ = dict;
        space_delimited_ = true;
        is_simple_text_ = simple_text;
        null_char_ = null_char;
        if (dict_ != null && !dict_.IsSpaceDelimitedLang())
        {
            space_delimited_ = false;
        }
    }

    // ---- read access to the lattice, for the tests ---------------------------------------------

    // The number of timesteps valid in beam_ (beam_size_).
    internal int BeamSize => beam_size_;

    // The number of steps of secondary_beam_.
    internal int SecondaryBeamSize => secondary_beam_.Count;

    // The entries of the heap with the given beams_ index at step t of beam_ or secondary_beam_, in heap order.
    internal List<KDPairInc<double, RecodeNode>> BeamHeap(bool secondary, int t, int index)
    {
        return (secondary ? secondary_beam_ : beam_)[t].beams_[index].heap();
    }

    // ---- node and dawgs pools -----------------------------------------------------------------

    private RecodeNode RentNode()
    {
        return node_pool_.Count > 0 ? node_pool_.Pop() : new RecodeNode();
    }

    private DawgPositionVector RentDawgs()
    {
        return dawgs_pool_.Count > 0 ? dawgs_pool_.Pop() : new DawgPositionVector();
    }

    // The destructor of RecodeNode (delete dawgs) and the return of the node to the pool.
    private void ReleaseDawgs(DawgPositionVector? dawgs)
    {
        if (dawgs != null)
        {
            dawgs.Clear();
            dawgs_pool_.Push(dawgs);
        }
    }

    internal void ReleaseNode(RecodeNode node)
    {
        ReleaseDawgs(node.dawgs);
        node.dawgs = null;
        node.prev = null;
        node_pool_.Push(node);
    }

    // RecodeNode::operator=(RecodeNode()) of RecodeBeam::Clear: the node gets the default state and its
    // dawgs are deleted.
    internal void ResetNode(RecodeNode node)
    {
        ReleaseDawgs(node.dawgs);
        node.Set(-1, UNICHAR.INVALID_UNICHAR_ID, PermuterType.TOP_CHOICE_PERM, false, false, false, false, 0.0f,
                 0.0f, null, null, 0);
    }

    // RecodeNode::operator=(const RecodeNode &src): dest drops its dawgs and takes everything from src,
    // including its dawgs.
    private void MoveNode(RecodeNode dest, RecodeNode src)
    {
        ReleaseDawgs(dest.dawgs);
        dest.dawgs = null;
        dest.TakeFrom(src);
    }

    // ---- Decode ---------------------------------------------------------------------------------

    // recodebeam.cpp: RecodeBeamSearch::Decode(const NetworkIO &...). Decodes the set of network outputs,
    // storing the lattice internally. If charset is not null, it enables the disabled-unichar check
    // (and the debugging of upstream, which is not ported).
    internal void Decode(NetworkIO output, double dict_ratio, double cert_offset, double worst_dict_cert,
                         UNICHARSET? charset, int lstm_choice_mode = 0)
    {
        beam_size_ = 0;
        int width = output.Width();
        if (lstm_choice_mode != 0)
        {
            timesteps.Clear();
        }
        for (int t = 0; t < width; ++t)
        {
            ComputeTopN(output.f(t), output.NumFeatures(), kBeamWidths[0]);
            DecodeStep(output.f(t), t, dict_ratio, cert_offset, worst_dict_cert, charset);
            if (lstm_choice_mode != 0)
            {
                SaveMostCertainChoices(output.f(t), output.NumFeatures(), charset);
            }
        }
    }

    // recodebeam.cpp: RecodeBeamSearch::Decode(const GENERIC_2D_ARRAY<float> &...).
    internal void Decode(Generic2DArray<float> output, double dict_ratio, double cert_offset,
                         double worst_dict_cert, UNICHARSET? charset)
    {
        beam_size_ = 0;
        int width = output.Dim1;
        for (int t = 0; t < width; ++t)
        {
            ComputeTopN(output[t], output.Dim2, kBeamWidths[0]);
            DecodeStep(output[t], t, dict_ratio, cert_offset, worst_dict_cert, charset);
        }
    }

    // recodebeam.cpp: RecodeBeamSearch::DecodeSecondaryBeams.
    internal void DecodeSecondaryBeams(NetworkIO output, double dict_ratio, double cert_offset,
                                       double worst_dict_cert, UNICHARSET? charset)
    {
        ClearSecondaryBeams();
        if (character_boundaries_.Count < 2)
        {
            return;
        }
        int width = output.Width();
        int bucketNumber = 0;
        for (int t = 0; t < width; ++t)
        {
            while ((bucketNumber + 1) < character_boundaries_.Count && t >= character_boundaries_[bucketNumber + 1])
            {
                ++bucketNumber;
            }
            ComputeSecTopN(excludedUnichars[bucketNumber], output.f(t), output.NumFeatures(), kBeamWidths[0]);
            DecodeSecondaryStep(output.f(t), t, dict_ratio, cert_offset, worst_dict_cert, charset);
        }
    }

    // The loops "for (auto data : secondary_beam_) delete data; secondary_beam_.clear();".
    private void ClearSecondaryBeams()
    {
        foreach (RecodeBeam data in secondary_beam_)
        {
            data.Clear(this);
        }
        secondary_beam_.Clear();
    }

    // recodebeam.cpp: RecodeBeamSearch::SaveMostCertainChoices. Saves the most certain choices for the
    // current time-step.
    private void SaveMostCertainChoices(ReadOnlySpan<float> outputs, int num_outputs, UNICHARSET? charset)
    {
        // The outputs of a softmax add up to 1, so at most 100 of them can reach 0.01. A model whose last
        // layer is not a softmax has no such limit, and without a cap the sorted insertion below is
        // quadratic in num_outputs.
        const int kMaxChoices = 100;
        List<Choice> choices = new List<Choice>();
        for (int i = 0; i < num_outputs; ++i)
        {
            if (outputs[i] >= 0.01f)
            {
                byte[] character;
                if (i + 2 >= num_outputs)
                {
                    character = Array.Empty<byte>();
                }
                else if (i > 0)
                {
                    character = charset!.id_to_unichar_ext(i + 2);
                }
                else
                {
                    character = charset!.id_to_unichar_ext(i);
                }
                int pos = 0;
                // order the possible choices within one timestep beginning with the most likely
                while (choices.Count > pos && choices[pos].Value > outputs[i])
                {
                    pos++;
                }
                if (pos >= kMaxChoices)
                {
                    continue; // less likely than the kMaxChoices choices already kept
                }
                choices.Insert(pos, new Choice(character, outputs[i]));
                if (choices.Count > kMaxChoices)
                {
                    choices.RemoveAt(choices.Count - 1);
                }
            }
        }
        timesteps.Add(choices);
    }

    // recodebeam.cpp: RecodeBeamSearch::segmentTimestepsByCharacters. Segments the timestep bundle by the
    // character_boundaries.
    internal void segmentTimestepsByCharacters()
    {
        for (int i = 1; i < character_boundaries_.Count; ++i)
        {
            List<List<Choice>> segment = new List<List<Choice>>();
            for (int j = character_boundaries_[i - 1]; j < character_boundaries_[i]; ++j)
            {
                segment.Add(timesteps[j]);
            }
            segmentedTimesteps.Add(segment);
        }
    }

    // recodebeam.cpp: RecodeBeamSearch::combineSegmentedTimesteps. Unions the segmented timestep
    // character bundles to one big bundle.
    internal static List<List<Choice>> combineSegmentedTimesteps(List<List<List<Choice>>> segmentedTimesteps)
    {
        List<List<Choice>> combined_timesteps = new List<List<Choice>>();
        foreach (List<List<Choice>> segmentedTimestep in segmentedTimesteps)
        {
            foreach (List<Choice> j in segmentedTimestep)
            {
                combined_timesteps.Add(j);
            }
        }
        return combined_timesteps;
    }

    // recodebeam.cpp: RecodeBeamSearch::calculateCharBoundaries.
    private static void calculateCharBoundaries(List<int> starts, List<int> ends, List<int> char_bounds_,
                                                int maxWidth)
    {
        char_bounds_.Add(0);
        for (int i = 0; i < ends.Count; ++i)
        {
            int middle = (starts[i + 1] - ends[i]) / 2;
            char_bounds_.Add(ends[i] + middle);
        }
        char_bounds_.RemoveAt(char_bounds_.Count - 1);
        char_bounds_.Add(maxWidth);
    }

    // recodebeam.cpp: RecodeBeamSearch::ExtractBestPathAsLabels. Returns the best path as labels/scores/
    // xcoords similar to simple CTC.
    internal void ExtractBestPathAsLabels(List<int> labels, List<int> xcoords)
    {
        labels.Clear();
        xcoords.Clear();
        List<RecodeNode> best_nodes = new List<RecodeNode>();
        ExtractBestPaths(best_nodes, null);
        // Now just run CTC on the best nodes.
        int t = 0;
        int width = best_nodes.Count;
        while (t < width)
        {
            int label = best_nodes[t].code;
            if (label != null_char_)
            {
                labels.Add(label);
                xcoords.Add(t);
            }
            while (++t < width && !is_simple_text_ && best_nodes[t].code == label)
            {
            }
        }
        xcoords.Add(width);
    }

    // recodebeam.cpp: RecodeBeamSearch::ExtractBestPathAsUnicharIds. Returns the best path as
    // unichar-ids/certs/ratings/xcoords skipping duplicates, nulls and intermediate parts. The debug
    // output of upstream is not ported, debug is ignored.
    internal void ExtractBestPathAsUnicharIds(bool debug, UNICHARSET? unicharset, List<int> unichar_ids,
                                              List<float> certs, List<float> ratings, List<int> xcoords)
    {
        List<RecodeNode> best_nodes = new List<RecodeNode>();
        ExtractBestPaths(best_nodes, null);
        ExtractPathAsUnicharIds(best_nodes, unichar_ids, certs, ratings, xcoords, null);
    }

    // recodebeam.cpp: RecodeBeamSearch::ExtractBestPathAsWords, the part before the first WERD_RES:
    // clears character_boundaries_, extracts the best path and its unichar ids with the character
    // boundaries (the second best path is only used by the debug output). The words are cut from the
    // result by the rest of ExtractBestPathAsWords, which needs WERD_RES and is not ported yet.
    internal void ExtractBestPathAsWordsFront(List<int> unichar_ids, List<float> certs, List<float> ratings,
                                              List<int> xcoords, List<RecodeNode> best_nodes)
    {
        character_boundaries_.Clear();
        ExtractBestPaths(best_nodes, null);
        // If lstm choice mode is required in granularity level 2, it stores the x Coordinates of every
        // chosen character, to match the alternative choices to it.
        ExtractPathAsUnicharIds(best_nodes, unichar_ids, certs, ratings, xcoords, character_boundaries_);
    }

    // recodebeam.cpp: RecodeBeamSearch::ExtractBestPathAsWords. Returns the best path as a set of WERD_RES.
    internal void ExtractBestPathAsWords(TBOX line_box, float scale_factor, bool debug, UNICHARSET unicharset,
                                         PointerVector<WERD_RES> words)
    {
        words.truncate(0);
        List<int> unichar_ids = new List<int>();
        List<float> certs = new List<float>();
        List<float> ratings = new List<float>();
        List<int> xcoords = new List<int>();
        List<RecodeNode> best_nodes = new List<RecodeNode>();
        List<RecodeNode> second_nodes = new List<RecodeNode>();
        character_boundaries_.Clear();
        ExtractBestPaths(best_nodes, second_nodes);
        // If lstm choice mode is required in granularity level 2, it stores the x Coordinates of every
        // chosen character, to match the alternative choices to it.
        ExtractPathAsUnicharIds(best_nodes, unichar_ids, certs, ratings, xcoords, character_boundaries_);
        int num_ids = unichar_ids.Count;
        // Convert labels to unichar-ids.
        int word_end = 0;
        float prev_space_cert = 0.0f;
        for (int word_start = 0; word_start < num_ids; word_start = word_end)
        {
            for (word_end = word_start + 1; word_end < num_ids; ++word_end)
            {
                // A word is terminated when a space character or start_of_word flag is hit. We also want to
                // force a separate word for every non space-delimited character when not in a dictionary
                // context.
                if (unichar_ids[word_end] == (int)SpecialUnicharCodes.UNICHAR_SPACE)
                {
                    break;
                }
                int index = xcoords[word_end];
                if (best_nodes[index].start_of_word)
                {
                    break;
                }
                if (best_nodes[index].permuter == PermuterType.TOP_CHOICE_PERM &&
                    (!unicharset.IsSpaceDelimited(unichar_ids[word_end]) ||
                     !unicharset.IsSpaceDelimited(unichar_ids[word_end - 1])))
                {
                    break;
                }
            }
            float space_cert = 0.0f;
            if (word_end < num_ids && unichar_ids[word_end] == (int)SpecialUnicharCodes.UNICHAR_SPACE)
            {
                space_cert = certs[word_end];
            }
            bool leading_space = word_start > 0 && unichar_ids[word_start - 1] == (int)SpecialUnicharCodes.UNICHAR_SPACE;
            // Create a WERD_RES for the output word.
            WERD_RES word_res = InitializeWord(leading_space, line_box, word_start, word_end,
                                               Math.Min(space_cert, prev_space_cert), unicharset, scale_factor);
            for (int i = word_start; i < word_end; ++i)
            {
                BLOB_CHOICE_LIST choices = new BLOB_CHOICE_LIST();
                BLOB_CHOICE_IT bc_it = new BLOB_CHOICE_IT(choices);
                BLOB_CHOICE choice = new BLOB_CHOICE(unichar_ids[i], ratings[i], certs[i], -1, 1.0f,
                                                     (float)short.MaxValue, 0.0f,
                                                     BlobChoiceClassifier.BCC_STATIC_CLASSIFIER);
                int col = i - word_start;
                choice.set_matrix_cell(col, col);
                bc_it.AddAfterThenMove(choice);
                word_res.ratings!.put(col, col, choices);
            }
            int last_index = xcoords[word_end - 1];
            word_res.FakeWordFromRatings(best_nodes[last_index].permuter);
            words.push_back(word_res);
            prev_space_cert = space_cert;
            if (word_end < num_ids && unichar_ids[word_end] == (int)SpecialUnicharCodes.UNICHAR_SPACE)
            {
                ++word_end;
            }
        }
    }

    // recodebeam.cpp: RecodeBeamSearch::InitializeWord. Sets up a word with the ratings matrix and fake
    // blobs with boxes in the right places.
    private WERD_RES InitializeWord(bool leading_space, TBOX line_box, int word_start, int word_end,
                                    float space_certainty, UNICHARSET unicharset, float scale_factor)
    {
        // Make a fake blob for each non-zero label.
        C_BLOB_LIST blobs = new C_BLOB_LIST();
        C_BLOB_IT b_it = new C_BLOB_IT(blobs);
        for (int i = word_start; i < word_end; ++i)
        {
            if ((uint)(i + 1) < (uint)character_boundaries_.Count)
            {
                short box_left = unchecked((short)((short)MathF.Floor(character_boundaries_[i] * scale_factor) +
                                                   line_box.left()));
                short box_right = unchecked((short)((short)MathF.Ceiling(character_boundaries_[i + 1] * scale_factor) +
                                                    line_box.left()));
                TBOX box = new TBOX(box_left, line_box.bottom(), box_right, line_box.top());
                b_it.AddAfterThenMove(C_BLOB.FakeBlob(box));
            }
        }
        // Make a fake word from the blobs.
        WERD word = new WERD(blobs, (byte)(leading_space ? 1 : 0), null);
        // Make a WERD_RES from the word.
        WERD_RES word_res = new WERD_RES(word);
        word_res.end = word_end - word_start + (leading_space ? 1 : 0);
        word_res.uch_set = unicharset;
        word_res.combination = true; // Give it ownership of the word.
        word_res.space_certainty = space_certainty;
        word_res.ratings = new MATRIX(word_end - word_start, 1);
        return word_res;
    }

    // recodebeam.cpp: RecodeBeamSearch::extractSymbolChoices. Extract the best characters from the current
    // decode iteration and block those symbols for the next iteration.
    internal void extractSymbolChoices(UNICHARSET unicharset)
    {
        if (character_boundaries_.Count < 2)
        {
            return;
        }
        // For the first iteration the original beam is analyzed. After that a new beam is calculated based
        // on the results from the original beam.
        List<RecodeBeam> currentBeam = secondary_beam_.Count == 0 ? beam_ : secondary_beam_;
        character_boundaries_[0] = 0;
        for (int j = 1; j < character_boundaries_.Count; ++j)
        {
            List<int> unichar_ids = new List<int>();
            List<float> certs = new List<float>();
            List<float> ratings = new List<float>();
            List<int> xcoords = new List<int>();
            int backpath = character_boundaries_[j] - character_boundaries_[j - 1];
            List<KDPairInc<double, RecodeNode>> heaps = currentBeam[character_boundaries_[j] - 1].beams_[0].heap();
            List<RecodeNode> best_nodes = new List<RecodeNode>();
            List<RecodeNode> best = new List<RecodeNode>();
            // Scan the segmented node chain for valid unichar ids.
            foreach (KDPairInc<double, RecodeNode> entry in heaps)
            {
                bool validChar = false;
                int backcounter = 0;
                RecodeNode? node = entry.Data;
                while (node != null && backcounter < backpath)
                {
                    if (node.code != null_char_ && node.unichar_id != UNICHAR.INVALID_UNICHAR_ID)
                    {
                        validChar = true;
                        break;
                    }
                    node = node.prev;
                    ++backcounter;
                }
                if (validChar)
                {
                    best.Add(entry.Data);
                }
            }
            // find the best rated segmented node chain and extract the unichar id.
            if (best.Count != 0)
            {
                StdAlgorithms.Sort<RecodeNode, RecodeNodeScoreGreater>(
                    System.Runtime.InteropServices.CollectionsMarshal.AsSpan(best), default);
                ExtractPath(best[0], best_nodes, backpath);
                ExtractPathAsUnicharIds(best_nodes, unichar_ids, certs, ratings, xcoords, null);
            }
            if (unichar_ids.Count != 0)
            {
                int bestPos = 0;
                for (int i = 1; i < unichar_ids.Count; ++i)
                {
                    if (ratings[i] < ratings[bestPos])
                    {
                        bestPos = i;
                    }
                }
                // Exclude the best choice for the followup decoding.
                HashSet<int> excludeCodeList = new HashSet<int>();
                foreach (RecodeNode best_node in best_nodes)
                {
                    if (best_node.code != null_char_)
                    {
                        excludeCodeList.Add(best_node.code);
                    }
                }
                if (j - 1 < excludedUnichars.Count)
                {
                    foreach (int elem in excludeCodeList)
                    {
                        excludedUnichars[j - 1].Add(elem);
                    }
                }
                else
                {
                    excludedUnichars.Add(excludeCodeList);
                }
                // Save the best choice for the choice iterator.
                if (j - 1 < ctc_choices.Count)
                {
                    int id = unichar_ids[bestPos];
                    byte[] result = unicharset.id_to_unichar_ext(id);
                    float rating = ratings[bestPos];
                    ctc_choices[j - 1].Add(new Choice(result, rating));
                }
                else
                {
                    List<Choice> choice = new List<Choice>();
                    int id = unichar_ids[bestPos];
                    byte[] result = unicharset.id_to_unichar_ext(id);
                    float rating = ratings[bestPos];
                    choice.Add(new Choice(result, rating));
                    ctc_choices.Add(choice);
                }
                // fill the blank spot with an empty array
            }
            else
            {
                if (j - 1 >= excludedUnichars.Count)
                {
                    excludedUnichars.Add(new HashSet<int>());
                }
                if (j - 1 >= ctc_choices.Count)
                {
                    ctc_choices.Add(new List<Choice>());
                }
            }
        }
        ClearSecondaryBeams();
    }

    // recodebeam.cpp: RecodeBeamSearch::ExtractPathAsUnicharIds. Returns the given best_nodes as
    // unichar-ids/certs/ratings/xcoords skipping duplicates, nulls and intermediate parts.
    internal static void ExtractPathAsUnicharIds(List<RecodeNode> best_nodes, List<int> unichar_ids,
                                                 List<float> certs, List<float> ratings, List<int> xcoords,
                                                 List<int>? character_boundaries)
    {
        unichar_ids.Clear();
        certs.Clear();
        ratings.Clear();
        xcoords.Clear();
        List<int> starts = new List<int>();
        List<int> ends = new List<int>();
        // Backtrack extracting only valid, non-duplicate unichar-ids.
        int t = 0;
        int width = best_nodes.Count;
        while (t < width)
        {
            double certainty = 0.0;
            double rating = 0.0;
            while (t < width && best_nodes[t].unichar_id == UNICHAR.INVALID_UNICHAR_ID)
            {
                double cert = best_nodes[t++].certainty;
                if (cert < certainty)
                {
                    certainty = cert;
                }
                rating -= cert;
            }
            starts.Add(t);
            if (t < width)
            {
                int unichar_id = best_nodes[t].unichar_id;
                if (unichar_id == (int)SpecialUnicharCodes.UNICHAR_SPACE && certs.Count != 0 &&
                    best_nodes[t].permuter != PermuterType.NO_PERM)
                {
                    // All the rating and certainty go on the previous character except for the space itself.
                    if (certainty < certs[certs.Count - 1])
                    {
                        certs[certs.Count - 1] = (float)certainty;
                    }
                    ratings[ratings.Count - 1] = (float)(ratings[ratings.Count - 1] + rating);
                    certainty = 0.0;
                    rating = 0.0;
                }
                unichar_ids.Add(unichar_id);
                xcoords.Add(t);
                do
                {
                    double cert = best_nodes[t++].certainty;
                    // Special-case NO-PERM space to forget the certainty of the previous nulls. See long
                    // comment in ContinueContext.
                    if (cert < certainty || (unichar_id == (int)SpecialUnicharCodes.UNICHAR_SPACE &&
                                             best_nodes[t - 1].permuter == PermuterType.NO_PERM))
                    {
                        certainty = cert;
                    }
                    rating -= cert;
                }
                while (t < width && best_nodes[t].duplicate);
                ends.Add(t);
                certs.Add((float)certainty);
                ratings.Add((float)rating);
            }
            else if (certs.Count != 0)
            {
                if (certainty < certs[certs.Count - 1])
                {
                    certs[certs.Count - 1] = (float)certainty;
                }
                ratings[ratings.Count - 1] = (float)(ratings[ratings.Count - 1] + rating);
            }
        }
        starts.Add(width);
        if (character_boundaries != null)
        {
            calculateCharBoundaries(starts, ends, character_boundaries, width);
        }
        xcoords.Add(width);
    }

    // recodebeam.cpp: RecodeBeamSearch::ComputeTopN. Fills top_n_flags_ with bools that are true iff the
    // corresponding output is one of the top_n.
    private void ComputeTopN(ReadOnlySpan<float> outputs, int num_outputs, int top_n)
    {
        if (top_n_flags_.Length != num_outputs)
        {
            top_n_flags_ = new TopNState[num_outputs];
        }
        Array.Fill(top_n_flags_, TopNState.TN_ALSO_RAN);
        top_code_ = -1;
        second_code_ = -1;
        top_heap_.clear();
        for (int i = 0; i < num_outputs; ++i)
        {
            if (top_heap_.size() < top_n || outputs[i] > top_heap_.PeekTop().key())
            {
                KDPairInc<float, int> entry = new KDPairInc<float, int>(outputs[i], i);
                top_heap_.Push(entry);
                if (top_heap_.size() > top_n)
                {
                    top_heap_.Pop(out entry);
                }
            }
        }
        while (!top_heap_.empty())
        {
            top_heap_.Pop(out KDPairInc<float, int> entry);
            if (top_heap_.size() > 1)
            {
                top_n_flags_[entry.data()] = TopNState.TN_TOPN;
            }
            else
            {
                top_n_flags_[entry.data()] = TopNState.TN_TOP2;
                if (top_heap_.empty())
                {
                    top_code_ = entry.data();
                }
                else
                {
                    second_code_ = entry.data();
                }
            }
        }
        top_n_flags_[null_char_] = TopNState.TN_TOP2;
    }

    // recodebeam.cpp: RecodeBeamSearch::ComputeSecTopN.
    private void ComputeSecTopN(HashSet<int> exList, ReadOnlySpan<float> outputs, int num_outputs, int top_n)
    {
        if (top_n_flags_.Length != num_outputs)
        {
            top_n_flags_ = new TopNState[num_outputs];
        }
        Array.Fill(top_n_flags_, TopNState.TN_ALSO_RAN);
        top_code_ = -1;
        second_code_ = -1;
        top_heap_.clear();
        for (int i = 0; i < num_outputs; ++i)
        {
            if ((top_heap_.size() < top_n || outputs[i] > top_heap_.PeekTop().key()) && !exList.Contains(i))
            {
                KDPairInc<float, int> entry = new KDPairInc<float, int>(outputs[i], i);
                top_heap_.Push(entry);
                if (top_heap_.size() > top_n)
                {
                    top_heap_.Pop(out entry);
                }
            }
        }
        while (!top_heap_.empty())
        {
            top_heap_.Pop(out KDPairInc<float, int> entry);
            if (top_heap_.size() > 1)
            {
                top_n_flags_[entry.data()] = TopNState.TN_TOPN;
            }
            else
            {
                top_n_flags_[entry.data()] = TopNState.TN_TOP2;
                if (top_heap_.empty())
                {
                    top_code_ = entry.data();
                }
                else
                {
                    second_code_ = entry.data();
                }
            }
        }
        top_n_flags_[null_char_] = TopNState.TN_TOP2;
    }

    // recodebeam.cpp: RecodeBeamSearch::DecodeStep. Adds the computation for the current time-step to the
    // beam. Call at each time-step in sequence from left to right. outputs is the activation vector for
    // the current timestep.
    private void DecodeStep(ReadOnlySpan<float> outputs, int t, double dict_ratio, double cert_offset,
                            double worst_dict_cert, UNICHARSET? charset)
    {
        if (t == beam_.Count)
        {
            beam_.Add(new RecodeBeam());
        }
        beam_size_ = t + 1;
        DecodeStepCore(beam_, outputs, t, dict_ratio, cert_offset, worst_dict_cert, charset);
    }

    // recodebeam.cpp: RecodeBeamSearch::DecodeSecondaryStep.
    private void DecodeSecondaryStep(ReadOnlySpan<float> outputs, int t, double dict_ratio, double cert_offset,
                                     double worst_dict_cert, UNICHARSET? charset)
    {
        if (t == secondary_beam_.Count)
        {
            secondary_beam_.Add(new RecodeBeam());
        }
        DecodeStepCore(secondary_beam_, outputs, t, dict_ratio, cert_offset, worst_dict_cert, charset);
    }

    // The common body of DecodeStep and DecodeSecondaryStep (identical in upstream apart from the vector of
    // beams).
    private void DecodeStepCore(List<RecodeBeam> beams, ReadOnlySpan<float> outputs, int t, double dict_ratio,
                                double cert_offset, double worst_dict_cert, UNICHARSET? charset)
    {
        RecodeBeam step = beams[t];
        step.Clear(this);
        if (t == 0)
        {
            // The first step can only use singles and initials.
            ContinueContext(null, BeamIndex(false, NodeContinuation.NC_ANYTHING, 0), outputs, TopNState.TN_TOP2,
                            charset, dict_ratio, cert_offset, worst_dict_cert, step);
            if (dict_ != null)
            {
                ContinueContext(null, BeamIndex(true, NodeContinuation.NC_ANYTHING, 0), outputs,
                                TopNState.TN_TOP2, charset, dict_ratio, cert_offset, worst_dict_cert, step);
            }
        }
        else
        {
            RecodeBeam prev = beams[t - 1];
            int total_beam = 0;
            // Work through the scores by group (top-2, top-n, the rest) while the beam is empty. This enables
            // extending the context using only the top-n results first, which may have an empty intersection
            // with the valid codes, so we fall back to the rest if the beam is empty.
            for (int tn = 0; tn < (int)TopNState.TN_COUNT && total_beam == 0; ++tn)
            {
                TopNState top_n = (TopNState)tn;
                for (int index = 0; index < kNumBeams; ++index)
                {
                    // Working backwards through the heaps doesn't guarantee that we see the best first, but it
                    // comes before a lot of the worst, so it is slightly more efficient than going forwards.
                    for (int i = prev.beams_[index].size() - 1; i >= 0; --i)
                    {
                        ContinueContext(prev.beams_[index].get(i).data(), index, outputs, top_n, charset,
                                        dict_ratio, cert_offset, worst_dict_cert, step);
                    }
                }
                for (int index = 0; index < kNumBeams; ++index)
                {
                    if (ContinuationFromBeamsIndex(index) == NodeContinuation.NC_ANYTHING)
                    {
                        total_beam += step.beams_[index].size();
                    }
                }
            }
            // Special case for the best initial dawg. Push it on the heap if good enough, but there is only
            // one, so it doesn't blow up the beam.
            for (int c = 0; c < (int)NodeContinuation.NC_COUNT; ++c)
            {
                if (step.best_initial_dawgs_[c].code >= 0)
                {
                    int index = BeamIndex(true, (NodeContinuation)c, 0);
                    GenericHeap<KDPairInc<double, RecodeNode>> dawg_heap = step.beams_[index];
                    PushHeapIfBetter(kBeamWidths[0], step.best_initial_dawgs_[c], dawg_heap);
                }
            }
        }
    }

    // recodebeam.cpp: RecodeBeamSearch::ContinueContext. Adds to the appropriate beams the legal (according
    // to recoder) continuations of context prev, which is of the given length, using the given network
    // outputs to provide scores to the choices. Uses only those choices for which
    // top_n_flags[index] == top_n_flag.
    private void ContinueContext(RecodeNode? prev, int index, ReadOnlySpan<float> outputs, TopNState top_n_flag,
                                 UNICHARSET? charset, double dict_ratio, double cert_offset,
                                 double worst_dict_cert, RecodeBeam step)
    {
        RecodedCharID prefix = prefix_;
        RecodedCharID full_code = full_code_;
        prefix.Clear();
        full_code.Clear();
        RecodeNode? previous = prev;
        int length = LengthFromBeamsIndex(index);
        bool use_dawgs = IsDawgFromBeamsIndex(index);
        NodeContinuation prev_cont = ContinuationFromBeamsIndex(index);
        for (int p = length - 1; p >= 0 && previous != null; --p)
        {
            while (previous.duplicate || previous.code == null_char_)
            {
                previous = previous.prev;
                if (previous == null)
                {
                    break;
                }
            }
            if (previous == null)
            {
                // The beam entry has fewer than length codes in its history, so the prefix cannot be
                // reconstructed reliably. Drop this continuation rather than using partially initialized
                // prefix/full_code entries.
                return;
            }
            prefix.Set((uint)p, previous.code);
            full_code.Set((uint)p, previous.code);
            previous = previous.prev;
        }
        if (prev != null && !is_simple_text_)
        {
            if (top_n_flags_[prev.code] == top_n_flag)
            {
                if (prev_cont != NodeContinuation.NC_NO_DUP)
                {
                    float cert = (float)(NetworkIO.ProbToCertainty(outputs[prev.code]) + cert_offset);
                    PushDupOrNoDawgIfBetter(length, true, prev.code, prev.unichar_id, cert, (float)worst_dict_cert,
                                            (float)dict_ratio, use_dawgs, NodeContinuation.NC_ANYTHING, prev, step);
                }
                if (prev_cont == NodeContinuation.NC_ANYTHING && top_n_flag == TopNState.TN_TOP2 &&
                    prev.code != null_char_)
                {
                    float cert = (float)(NetworkIO.ProbToCertainty(outputs[prev.code] + outputs[null_char_]) +
                                         cert_offset);
                    PushDupOrNoDawgIfBetter(length, true, prev.code, prev.unichar_id, cert, (float)worst_dict_cert,
                                            (float)dict_ratio, use_dawgs, NodeContinuation.NC_NO_DUP, prev, step);
                }
            }
            if (prev_cont == NodeContinuation.NC_ONLY_DUP)
            {
                return;
            }
            if (prev.code != null_char_ && length > 0 && top_n_flags_[null_char_] == top_n_flag)
            {
                // Allow nulls within multi code sequences, as the nulls within are not explicitly included in
                // the code sequence.
                float cert = (float)(NetworkIO.ProbToCertainty(outputs[null_char_]) + cert_offset);
                PushDupOrNoDawgIfBetter(length, false, null_char_, UNICHAR.INVALID_UNICHAR_ID, cert,
                                        (float)worst_dict_cert, (float)dict_ratio, use_dawgs,
                                        NodeContinuation.NC_ANYTHING, prev, step);
            }
        }
        IReadOnlyList<int>? final_codes = recoder_.GetFinalCodes(prefix);
        if (final_codes != null)
        {
            for (int ci = 0; ci < final_codes.Count; ++ci)
            {
                int code = final_codes[ci];
                if (top_n_flags_[code] != top_n_flag)
                {
                    continue;
                }
                if (prev != null && prev.code == code && !is_simple_text_)
                {
                    continue;
                }
                float cert = (float)(NetworkIO.ProbToCertainty(outputs[code]) + cert_offset);
                if (cert < kMinCertainty && code != null_char_)
                {
                    continue;
                }
                full_code.Set((uint)length, code);
                int unichar_id = recoder_.DecodeUnichar(full_code);
                // Map the null char to INVALID.
                if (length == 0 && code == null_char_)
                {
                    unichar_id = UNICHAR.INVALID_UNICHAR_ID;
                }
                if (unichar_id != UNICHAR.INVALID_UNICHAR_ID && charset != null && !charset.get_enabled(unichar_id))
                {
                    continue; // disabled by whitelist/blacklist
                }
                ContinueUnichar(code, unichar_id, cert, (float)worst_dict_cert, (float)dict_ratio, use_dawgs,
                                NodeContinuation.NC_ANYTHING, prev, step);
                if (top_n_flag == TopNState.TN_TOP2 && code != null_char_)
                {
                    float prob = outputs[code] + outputs[null_char_];
                    if (prev != null && prev_cont == NodeContinuation.NC_ANYTHING && prev.code != null_char_ &&
                        ((prev.code == top_code_ && code == second_code_) ||
                         (code == top_code_ && prev.code == second_code_)))
                    {
                        prob += outputs[prev.code];
                    }
                    cert = (float)(NetworkIO.ProbToCertainty(prob) + cert_offset);
                    ContinueUnichar(code, unichar_id, cert, (float)worst_dict_cert, (float)dict_ratio, use_dawgs,
                                    NodeContinuation.NC_ONLY_DUP, prev, step);
                }
            }
        }
        IReadOnlyList<int>? next_codes = recoder_.GetNextCodes(prefix);
        if (next_codes != null)
        {
            for (int ci = 0; ci < next_codes.Count; ++ci)
            {
                int code = next_codes[ci];
                if (top_n_flags_[code] != top_n_flag)
                {
                    continue;
                }
                if (prev != null && prev.code == code && !is_simple_text_)
                {
                    continue;
                }
                float cert = (float)(NetworkIO.ProbToCertainty(outputs[code]) + cert_offset);
                PushDupOrNoDawgIfBetter(length + 1, false, code, UNICHAR.INVALID_UNICHAR_ID, cert,
                                        (float)worst_dict_cert, (float)dict_ratio, use_dawgs,
                                        NodeContinuation.NC_ANYTHING, prev, step);
                if (top_n_flag == TopNState.TN_TOP2 && code != null_char_)
                {
                    float prob = outputs[code] + outputs[null_char_];
                    if (prev != null && prev_cont == NodeContinuation.NC_ANYTHING && prev.code != null_char_ &&
                        ((prev.code == top_code_ && code == second_code_) ||
                         (code == top_code_ && prev.code == second_code_)))
                    {
                        prob += outputs[prev.code];
                    }
                    cert = (float)(NetworkIO.ProbToCertainty(prob) + cert_offset);
                    PushDupOrNoDawgIfBetter(length + 1, false, code, UNICHAR.INVALID_UNICHAR_ID, cert,
                                            (float)worst_dict_cert, (float)dict_ratio, use_dawgs,
                                            NodeContinuation.NC_ONLY_DUP, prev, step);
                }
            }
        }
    }

    // recodebeam.cpp: RecodeBeamSearch::ContinueUnichar. Continues for a new unichar, using dawg or
    // non-dawg as per flag.
    private void ContinueUnichar(int code, int unichar_id, float cert, float worst_dict_cert, float dict_ratio,
                                 bool use_dawgs, NodeContinuation cont, RecodeNode? prev, RecodeBeam step)
    {
        if (use_dawgs)
        {
            if (cert > worst_dict_cert)
            {
                ContinueDawg(code, unichar_id, cert, cont, prev, step);
            }
        }
        else
        {
            GenericHeap<KDPairInc<double, RecodeNode>> nodawg_heap = step.beams_[BeamIndex(false, cont, 0)];
            PushHeapIfBetter(kBeamWidths[0], code, unichar_id, PermuterType.TOP_CHOICE_PERM, false, false, false,
                             false, cert * dict_ratio, prev, null, nodawg_heap);
            if (dict_ != null &&
                ((unichar_id == (int)SpecialUnicharCodes.UNICHAR_SPACE && cert > worst_dict_cert) ||
                 !dict_.getUnicharset().IsSpaceDelimited(unichar_id)))
            {
                // Any top choice position that can start a new word, ie a space or any non-space-delimited
                // character, should also be considered by the dawg search, so push initial dawg to the dawg
                // heap.
                float dawg_cert = cert;
                PermuterType permuter = PermuterType.TOP_CHOICE_PERM;
                // Since we use the space either side of a dictionary word in the certainty of the word, (to
                // properly handle weak spaces) and the space is coming from a non-dict word, we need special
                // conditions to avoid degrading the certainty of the dict word that follows. With a space we
                // don't multiply the certainty by dict_ratio, and we flag the space with NO_PERM to indicate
                // that we should not use the predecessor nulls to generate the confidence for the space, as
                // they have already been multiplied by dict_ratio, and we can't go back to insert more
                // entries in any previous heaps.
                if (unichar_id == (int)SpecialUnicharCodes.UNICHAR_SPACE)
                {
                    permuter = PermuterType.NO_PERM;
                }
                else
                {
                    dawg_cert *= dict_ratio;
                }
                PushInitialDawgIfBetter(code, unichar_id, permuter, false, false, dawg_cert, cont, prev, step);
            }
        }
    }

    // recodebeam.cpp: RecodeBeamSearch::ContinueDawg. Adds a RecodeNode composed of the tuple (code,
    // unichar_id, cert, prev, appropriate-dawg-args, cert) to the given heap (dawg_beam_) if unichar_id is
    // a valid continuation of whatever is in prev.
    private void ContinueDawg(int code, int unichar_id, float cert, NodeContinuation cont, RecodeNode? prev,
                              RecodeBeam step)
    {
        GenericHeap<KDPairInc<double, RecodeNode>> dawg_heap = step.beams_[BeamIndex(true, cont, 0)];
        GenericHeap<KDPairInc<double, RecodeNode>> nodawg_heap = step.beams_[BeamIndex(false, cont, 0)];
        if (unichar_id == UNICHAR.INVALID_UNICHAR_ID)
        {
            PushHeapIfBetter(kBeamWidths[0], code, unichar_id, PermuterType.NO_PERM, false, false, false, false,
                             cert, prev, null, dawg_heap);
            return;
        }
        // Avoid dictionary probe if score a total loss.
        float score = cert;
        if (prev != null)
        {
            score += prev.score;
        }
        if (dawg_heap.size() >= kBeamWidths[0] && score <= dawg_heap.PeekTop().data().score &&
            nodawg_heap.size() >= kBeamWidths[0] && score <= nodawg_heap.PeekTop().data().score)
        {
            return;
        }
        RecodeNode? uni_prev = prev;
        // Prev may be a partial code, null_char, or duplicate, so scan back to the last valid unichar_id.
        while (uni_prev != null && (uni_prev.unichar_id == UNICHAR.INVALID_UNICHAR_ID || uni_prev.duplicate))
        {
            uni_prev = uni_prev.prev;
        }
        if (unichar_id == (int)SpecialUnicharCodes.UNICHAR_SPACE)
        {
            if (uni_prev != null && uni_prev.end_of_word)
            {
                // Space is good. Push initial state, to the dawg beam and a regular space to the top choice
                // beam.
                PushInitialDawgIfBetter(code, unichar_id, uni_prev.permuter, false, false, cert, cont, prev, step);
                PushHeapIfBetter(kBeamWidths[0], code, unichar_id, uni_prev.permuter, false, false, false, false,
                                 cert, prev, null, nodawg_heap);
            }
            return;
        }
        else if (uni_prev != null && uni_prev.start_of_dawg && uni_prev.unichar_id != (int)SpecialUnicharCodes.UNICHAR_SPACE &&
                 dict_!.getUnicharset().IsSpaceDelimited(uni_prev.unichar_id) &&
                 dict_.getUnicharset().IsSpaceDelimited(unichar_id))
        {
            return; // Can't break words between space delimited chars.
        }
        DawgPositionVector initial_dawgs = initial_dawgs_;
        initial_dawgs.Clear();
        DawgPositionVector updated_dawgs = RentDawgs();
        DawgArgs dawg_args = dawg_args_;
        dawg_args.active_dawgs = initial_dawgs;
        dawg_args.updated_dawgs = updated_dawgs;
        dawg_args.permuter = PermuterType.NO_PERM;
        dawg_args.valid_end = false;
        bool word_start = false;
        if (uni_prev == null)
        {
            // Starting from beginning of line.
            dict_!.default_dawgs(initial_dawgs, false);
            word_start = true;
        }
        else if (uni_prev.dawgs != null)
        {
            // Continuing a previous dict word.
            dawg_args.active_dawgs = uni_prev.dawgs;
            word_start = uni_prev.start_of_dawg;
        }
        else
        {
            ReleaseDawgs(updated_dawgs);
            return; // Can't continue if not a dict word.
        }
        PermuterType permuter = (PermuterType)dict_!.def_letter_is_okay(dawg_args, dict_.getUnicharset(), unichar_id,
                                                                       false);
        if (permuter != PermuterType.NO_PERM)
        {
            PushHeapIfBetter(kBeamWidths[0], code, unichar_id, permuter, false, word_start, dawg_args.valid_end,
                             false, cert, prev, dawg_args.updated_dawgs, dawg_heap);
            if (dawg_args.valid_end && !space_delimited_)
            {
                // We can start another word right away, so push initial state as well, to the dawg beam, and
                // the regular character to the top choice beam, since non-dict words can start here too.
                PushInitialDawgIfBetter(code, unichar_id, permuter, word_start, true, cert, cont, prev, step);
                PushHeapIfBetter(kBeamWidths[0], code, unichar_id, permuter, false, word_start, true, false, cert,
                                 prev, null, nodawg_heap);
            }
        }
        else
        {
            ReleaseDawgs(updated_dawgs);
        }
    }

    // recodebeam.cpp: RecodeBeamSearch::PushInitialDawgIfBetter. Adds a RecodeNode composed of the tuple
    // (code, unichar_id, initial-dawg-state, prev, cert) to the given heap if/ there is room or if better
    // than the current worst element if already full.
    private void PushInitialDawgIfBetter(int code, int unichar_id, PermuterType permuter, bool start, bool end,
                                         float cert, NodeContinuation cont, RecodeNode? prev, RecodeBeam step)
    {
        RecodeNode best_initial_dawg = step.best_initial_dawgs_[(int)cont];
        float score = cert;
        if (prev != null)
        {
            score += prev.score;
        }
        if (best_initial_dawg.code < 0 || score > best_initial_dawg.score)
        {
            DawgPositionVector initial_dawgs = RentDawgs();
            dict_!.default_dawgs(initial_dawgs, false);
            ReleaseDawgs(best_initial_dawg.dawgs);
            best_initial_dawg.Set(code, unichar_id, permuter, true, start, end, false, cert, score, prev,
                                  initial_dawgs, ComputeCodeHash(code, false, prev));
        }
    }

    // recodebeam.cpp: RecodeBeamSearch::PushDupOrNoDawgIfBetter. Adds a RecodeNode composed of the tuple
    // (code, unichar_id, permuter, false, false, false, false, cert, prev, nullptr) to heap if there is room
    // or if better than the current worst element if already full.
    private void PushDupOrNoDawgIfBetter(int length, bool dup, int code, int unichar_id, float cert,
                                         float worst_dict_cert, float dict_ratio, bool use_dawgs,
                                         NodeContinuation cont, RecodeNode? prev, RecodeBeam step)
    {
        int index = BeamIndex(use_dawgs, cont, length);
        if (use_dawgs)
        {
            if (cert > worst_dict_cert)
            {
                PushHeapIfBetter(kBeamWidths[length], code, unichar_id,
                                 prev != null ? prev.permuter : PermuterType.NO_PERM, false, false, false, dup, cert,
                                 prev, null, step.beams_[index]);
            }
        }
        else
        {
            cert *= dict_ratio;
            if (cert >= kMinCertainty || code == null_char_)
            {
                PushHeapIfBetter(kBeamWidths[length], code, unichar_id,
                                 prev != null ? prev.permuter : PermuterType.TOP_CHOICE_PERM, false, false, false,
                                 dup, cert, prev, null, step.beams_[index]);
            }
        }
    }

    // recodebeam.cpp: RecodeBeamSearch::PushHeapIfBetter(int max_size, int code, ...). Adds a RecodeNode
    // composed of the tuple (code, unichar_id, permuter, dawg_start, word_start, end, dup, cert, prev, d) to
    // heap if there is room or if better than the current worst element if already full.
    private void PushHeapIfBetter(int max_size, int code, int unichar_id, PermuterType permuter, bool dawg_start,
                                  bool word_start, bool end, bool dup, float cert, RecodeNode? prev,
                                  DawgPositionVector? d, GenericHeap<KDPairInc<double, RecodeNode>> heap)
    {
        float score = cert;
        if (prev != null)
        {
            score += prev.score;
        }
        if (heap.size() < max_size || score > heap.PeekTop().data().score)
        {
            ulong hash = ComputeCodeHash(code, dup, prev);
            RecodeNode node = RentNode();
            node.Set(code, unichar_id, permuter, dawg_start, word_start, end, dup, cert, score, prev, d, hash);
            if (UpdateHeapIfMatched(node, heap))
            {
                ReleaseNode(node);
                return;
            }
            KDPairInc<double, RecodeNode> entry = new KDPairInc<double, RecodeNode>(score, node);
            heap.Push(entry);
            if (heap.size() > max_size)
            {
                heap.Pop(out entry);
                ReleaseNode(entry.Data);
            }
        }
        else
        {
            ReleaseDawgs(d);
        }
    }

    // recodebeam.cpp: RecodeBeamSearch::PushHeapIfBetter(int max_size, RecodeNode *node, RecodeHeap *heap).
    // Adds a RecodeNode to heap if there is room or if better than the current worst element if already
    // full. The dawgs of node move to the heap entry.
    private void PushHeapIfBetter(int max_size, RecodeNode node, GenericHeap<KDPairInc<double, RecodeNode>> heap)
    {
        if (heap.size() < max_size || node.score > heap.PeekTop().data().score)
        {
            if (UpdateHeapIfMatched(node, heap))
            {
                return;
            }
            RecodeNode copy = RentNode();
            copy.dawgs = null;
            copy.TakeFrom(node);
            KDPairInc<double, RecodeNode> entry = new KDPairInc<double, RecodeNode>(copy.score, copy);
            heap.Push(entry);
            if (heap.size() > max_size)
            {
                heap.Pop(out entry);
                ReleaseNode(entry.Data);
            }
        }
    }

    // recodebeam.cpp: RecodeBeamSearch::UpdateHeapIfMatched. Searches the heap for an entry matching
    // new_node, and updates the entry with reshuffle if needed. Returns true if there was a match.
    private bool UpdateHeapIfMatched(RecodeNode new_node, GenericHeap<KDPairInc<double, RecodeNode>> heap)
    {
        List<KDPairInc<double, RecodeNode>> nodes = heap.heap();
        for (int i = 0; i < nodes.Count; ++i)
        {
            RecodeNode node = nodes[i].Data;
            if (node.code == new_node.code && node.code_hash == new_node.code_hash &&
                node.permuter == new_node.permuter && node.start_of_dawg == new_node.start_of_dawg)
            {
                if (new_node.score > node.score)
                {
                    // The new one is better. Update the entire node in the heap and reshuffle.
                    MoveNode(node, new_node);
                    nodes[i] = new KDPairInc<double, RecodeNode>(node.score, node);
                    heap.Reshuffle(i);
                }
                return true;
            }
        }
        return false;
    }

    // recodebeam.cpp: RecodeBeamSearch::ComputeCodeHash. Computes and returns the code-hash for the given
    // code and prev.
    private ulong ComputeCodeHash(int code, bool dup, RecodeNode? prev)
    {
        ulong hash = prev == null ? 0 : prev.code_hash;
        if (!dup && code != null_char_)
        {
            int num_classes = recoder_.code_range();
            unchecked
            {
                ulong carry = ((hash >> 32) * (ulong)num_classes) >> 32;
                hash *= (ulong)num_classes;
                hash += carry;
                hash += (ulong)code;
            }
        }
        return hash;
    }

    // recodebeam.cpp: RecodeBeamSearch::ExtractBestPaths. Backtracks to extract the best path through the
    // lattice that was built during Decode. On return the best_nodes vector essentially contains the set of
    // code, score pairs that make the optimal path with the constraint that the recoder can decode the code
    // sequence back to a sequence of unichar-ids. second_nodes may be null.
    private void ExtractBestPaths(List<RecodeNode> best_nodes, List<RecodeNode>? second_nodes)
    {
        // Scan both beams to extract the best and second best paths.
        RecodeNode? best_node = null;
        RecodeNode? second_best_node = null;
        RecodeBeam last_beam = beam_[beam_size_ - 1];
        for (int c = 0; c < (int)NodeContinuation.NC_COUNT; ++c)
        {
            if (c == (int)NodeContinuation.NC_ONLY_DUP)
            {
                continue;
            }
            NodeContinuation cont = (NodeContinuation)c;
            for (int is_dawg = 0; is_dawg < 2; ++is_dawg)
            {
                int beam_index = BeamIndex(is_dawg != 0, cont, 0);
                int heap_size = last_beam.beams_[beam_index].size();
                for (int h = 0; h < heap_size; ++h)
                {
                    RecodeNode node = last_beam.beams_[beam_index].get(h).data();
                    if (is_dawg != 0)
                    {
                        // dawg_node may be a null_char, or duplicate, so scan back to the last valid
                        // unichar_id.
                        RecodeNode? dawg_node = node;
                        while (dawg_node != null &&
                               (dawg_node.unichar_id == UNICHAR.INVALID_UNICHAR_ID || dawg_node.duplicate))
                        {
                            dawg_node = dawg_node.prev;
                        }
                        if (dawg_node == null ||
                            (!dawg_node.end_of_word && dawg_node.unichar_id != (int)SpecialUnicharCodes.UNICHAR_SPACE))
                        {
                            // Dawg node is not valid.
                            continue;
                        }
                    }
                    if (best_node == null || node.score > best_node.score)
                    {
                        second_best_node = best_node;
                        best_node = node;
                    }
                    else if (second_best_node == null || node.score > second_best_node.score)
                    {
                        second_best_node = node;
                    }
                }
            }
        }
        if (second_nodes != null)
        {
            ExtractPath(second_best_node, second_nodes);
        }
        ExtractPath(best_node, best_nodes);
    }

    // recodebeam.cpp: RecodeBeamSearch::ExtractPath(node, path). Helper backtracks through the lattice from
    // the given node, storing the path and reversing it.
    private void ExtractPath(RecodeNode? node, List<RecodeNode> path)
    {
        path.Clear();
        while (node != null)
        {
            path.Add(node);
            node = node.prev;
        }
        path.Reverse();
    }

    // recodebeam.cpp: RecodeBeamSearch::ExtractPath(node, path, limiter).
    private void ExtractPath(RecodeNode? node, List<RecodeNode> path, int limiter)
    {
        int pathcounter = 0;
        path.Clear();
        while (node != null && pathcounter < limiter)
        {
            path.Add(node);
            node = node.prev;
            ++pathcounter;
        }
        path.Reverse();
    }
}
