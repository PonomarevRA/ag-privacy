using System.Text.RegularExpressions;

namespace AgPrivacy.Next;

/// <summary>Reuse the primary head's FNV extractor for all residuals, keeping only UTF-16 offsets.</summary>
internal readonly ref struct ShapeFeatures
{
    private readonly string text;
    private readonly Word[] words;
    private readonly Proposal[] known;
    private readonly uint context;
    private readonly PackedWeights weights;

    /// <summary>Project the match and overlap context once, before scoring alternate boundaries.</summary>
    internal ShapeFeatures(string text, Match[] matches, List<EntitySpan>? union, PackedWeights weights)
    {
        this.text = text;
        this.weights = weights;
        context = FastFeatures.Context(text);
        words = new Word[matches.Length];
        for (int i = 0; i < matches.Length; i++)
            words[i] = new Word(matches[i].Index, matches[i].Index + matches[i].Length);

        // A nonzero vote identifies known spans. Generated gaps do not count as overlap evidence.
        if (union == null)
        {
            known = [];
            return;
        }
        known = new Proposal[union.Count];
        for (int i = 0; i < union.Count; i++)
            known[i] = new Proposal(union[i], 1);
    }

    /// <summary>Accumulate from the head-specific bias without changing floating point order.</summary>
    internal double Score(EntitySpan span, int vote, bool prior, bool other, double? bias = null) =>
        FastFeatures.Score(text, words, new Proposal(span, vote), prior, other, known, context, weights, bias);
}
