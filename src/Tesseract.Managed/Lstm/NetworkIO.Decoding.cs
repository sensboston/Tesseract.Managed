// Port of Tesseract 5.5.5 src/lstm/networkio.cpp: recognition scoring helpers.
using System;
using Tesseract.CCUtil;

namespace Tesseract.Lstm;

internal sealed partial class NetworkIO
{
    private static readonly float kMinProb = GlibcMath.Expf(-20f);

    // networkio.cpp: NetworkIO::ProbToCertainty.
    internal static float ProbToCertainty(float prob)
    {
        return prob > kMinProb ? GlibcMath.Logf(prob) : -20f;
    }

    // networkio.cpp: NetworkIO::BestLabel.
    internal int BestLabel(int t, out float score, int not_this = -1, int not_that = -1)
    {
        Require(!int_mode);
        int best_index = -1;
        float best_score = -float.MaxValue;
        var line = f_[t];
        for (int j = 0; j < NumFeatures(); ++j)
        {
            if (line[j] > best_score && j != not_this && j != not_that)
            {
                best_score = line[j];
                best_index = j;
            }
        }
        score = ProbToCertainty(best_score);
        return best_index;
    }

    // networkio.cpp: NetworkIO::BestChoiceOverRange.
    internal int BestChoiceOverRange(int t_start, int t_end, int not_this, int null_ch, out float rating, out float certainty)
    {
        rating = 0f;
        certainty = 0f;
        if (t_end <= t_start)
        {
            return -1;
        }
        int max_char = -1;
        float min_score = 0f;
        for (int c = 0; c < NumFeatures(); ++c)
        {
            if (c == not_this || c == null_ch)
            {
                continue;
            }
            ScoresOverRange(t_start, t_end, c, null_ch, out rating, out certainty);
            if (max_char < 0 || rating < min_score)
            {
                min_score = rating;
                max_char = c;
            }
        }
        ScoresOverRange(t_start, t_end, max_char, null_ch, out rating, out certainty);
        return max_char;
    }

    // networkio.cpp: NetworkIO::ScoresOverRange.
    internal void ScoresOverRange(int t_start, int t_end, int choice, int null_ch, out float rating, out float certainty)
    {
        Require(!int_mode);
        rating = 0f;
        certainty = 0f;
        if (t_end <= t_start || t_end <= 0)
        {
            return;
        }
        Span<float> ratings = stackalloc float[3];
        Span<float> certs = stackalloc float[3];
        ratings.Clear();
        certs.Clear();
        for (int t = t_start; t < t_end; ++t)
        {
            float score = ProbToCertainty(f_[t][choice]);
            float zero = ProbToCertainty(f_[t][null_ch]);
            if (t == t_start)
            {
                ratings[2] = float.MaxValue;
                ratings[1] = -score;
                certs[1] = score;
            }
            else
            {
                for (int j = 2; j >= 1; --j)
                {
                    if (ratings[j] > ratings[j - 1])
                    {
                        ratings[j] = ratings[j - 1];
                        certs[j] = certs[j - 1];
                    }
                }
                ratings[2] -= zero;
                if (zero < certs[2])
                {
                    certs[2] = zero;
                }
                ratings[1] -= score;
                if (score < certs[1])
                {
                    certs[1] = score;
                }
            }
            ratings[0] -= zero;
            if (zero < certs[0])
            {
                certs[0] = zero;
            }
        }
        int best_i = ratings[2] < ratings[1] ? 2 : 1;
        rating = ratings[best_i] + t_end - t_start;
        certainty = certs[best_i];
    }

    // networkio.cpp: NetworkIO::PositionOfBestMatch.
    internal int PositionOfBestMatch(ReadOnlySpan<int> labels, int start, int end)
    {
        int best_start = -1;
        float best_score = 0f;
        for (int s = start; s <= end - labels.Length; ++s)
        {
            float score = ScoreOfLabels(labels, s);
            if (score > best_score || best_start < 0)
            {
                best_score = score;
                best_start = s;
            }
        }
        return best_start;
    }

    // networkio.cpp: NetworkIO::ScoreOfLabels.
    internal float ScoreOfLabels(ReadOnlySpan<int> labels, int start)
    {
        float score = 0f;
        for (int j = 0; j < labels.Length; ++j)
        {
            score += f_[start + j][labels[j]];
        }
        return score;
    }

    // networkio.cpp: NetworkIO::SetActivations.
    internal void SetActivations(int t, int label, float ok_score)
    {
        Require(!int_mode);
        float bad_score = (1f - ok_score) / (NumFeatures() - 1);
        f_[t].Fill(bad_score);
        f_[t][label] = ok_score;
    }

    // networkio.cpp: NetworkIO::EnsureBestLabel. Constants in upstream are double.
    internal void EnsureBestLabel(int t, int label)
    {
        Require(!int_mode);
        if (BestLabel(t, out _) == label)
        {
            return;
        }
        for (int c = 0; c < NumFeatures(); ++c)
        {
            if (c == label)
            {
                f_[t][c] = (float)(f_[t][c] + (1.0 - f_[t][c]) * (2 / 3.0));
            }
            else
            {
                f_[t][c] = (float)(f_[t][c] / 3.0);
            }
        }
    }
}
