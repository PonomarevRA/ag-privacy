using TokenRange = AgPrivacy.MicroPersonModel.TokenRange;
using System.Numerics;

namespace AgPrivacy.Next;

// Window features from AG Privacy release 2.0.1, evaluated once for both branches.
internal sealed partial class SharedPair
{
    /// <summary>Advance through the ordered, non-overlapping BIO spans as window starts advance.</summary>
    private static int FirstPossibleOverlap(ReadOnlySpan<TokenRange> prior, int index, int start)
    {
        while (index < prior.Length && prior[index].Start + prior[index].Length <= start)
            index++;
        return index;
    }

    /// <summary>Keep whitespace, surname hyphens and dotted initials inside a candidate.</summary>
    private static bool Joinable(string text, TokenSlice left, TokenSlice right)
    {
        int start = left.Start + left.Length;
        for (int i = start; i < right.Start; i++)
        {
            char ch = text[i];
            if (ch is ' ' or '\t' or '-' or '‑')
                continue;
            if (ch == '.' && i == start && left.Length == 1)
                continue;
            return false;
        }
        return right.Start > start;
    }

    /// <summary>Collect the endpoint-specific features on top of the cached words and gaps.</summary>
    private static void CollectContext(ref FeatureSet values, string text, TokenView words,
        ReadOnlySpan<int> scripts, ReadOnlySpan<TokenRange> prior, int priorStart, int start, int last, int end)
    {
        Add(ref values, 1, "");
        Add(ref values, 2 + last - start, "");
        int begin = words[start].Start;
        bool exact = false, touches = false;
        for (int index = priorStart; index < prior.Length; index++)
        {
            var span = prior[index];
            if (span.Start >= end)
                break;
            exact |= span.Start == begin && span.Start + span.Length == end;
            touches |= span.Start < end && span.Start + span.Length > begin;
        }
        Add(ref values, exact ? 10 : touches ? 11 : 12, "");
        if (text[end - 1] == '.')
            Add(ref values, 13, "");
        AddNeighbor(ref values, words, scripts, start - 1, scripts[start], 500);
        AddNeighbor(ref values, words, scripts, start - 2, scripts[start], 510);
        AddNeighbor(ref values, words, scripts, last + 1, scripts[last], 520);
        AddNeighbor(ref values, words, scripts, last + 2, scripts[last], 530);
    }

    /// <summary>Hash the word and preceding gap once for all endpoints containing them.</summary>
    private static int WriteWordAndGap(Span<int> output, string text, TokenView words, ReadOnlySpan<int> scripts,
        int start, int index)
    {
        int position = index - start;
        TokenSlice word = words[index];
        int written = WriteWord(output, word, position, scripts[index]);
        if (position == 0)
            return written;
        TokenSlice previous = words[index - 1];
        int gapStart = previous.Start + previous.Length;
        ReadOnlySpan<char> gap = text.AsSpan(gapStart, word.Start - gapStart);
        if (gap.Contains('-') || gap.Contains('‑'))
            output[written++] = Hash(18 + position - 1, "");
        return written;
    }

    /// <summary>Write role-specific spelling, affix, character group and shape hashes.</summary>
    private static int WriteWord(Span<int> output, TokenSlice token, int position, int script)
    {
        ReadOnlySpan<char> word = token.Lower;
        int feature = 40 + position * 100;
        int written = 0;
        output[written++] = Hash(feature, word);
        output[written++] = Hash(feature + 1 + Math.Min(17, word.Length), "");
        output[written++] = Hash(feature + 22 + script, "");
        output[written++] = Hash(feature + (char.IsUpper(token.Word[0]) ? 29 : 28), "");
        for (int length = 2; length <= Math.Min(word.Length, 5); length++)
        {
            output[written++] = Hash(feature + 35 + length, word[..length]);
            output[written++] = Hash(feature + 45 + length, word[^length..]);
        }
        for (int index = 0; index + 3 <= word.Length; index++)
            output[written++] = Hash(feature + 56, word.Slice(index, 3));
        for (int index = 0; index + 2 <= word.Length; index++)
            output[written++] = Hash(61, word.Slice(index, 2));
        foreach (char character in token.Word)
        {
            if (!char.IsDigit(character))
                continue;
            output[written++] = Hash(feature + 65, "");
            break;
        }
        return written;
    }

    /// <summary>Encode adjacent words and observed script transitions in the decoded text.</summary>
    private static void AddNeighbor(ref FeatureSet output, TokenView words, ReadOnlySpan<int> scripts,
        int position, int candidateScript, int feature)
    {
        if (position < 0 || position >= words.Count)
        {
            Add(ref output, feature, "");
            return;
        }
        Add(ref output, feature + 1, words[position].Lower);
        Add(ref output, scripts[position] == candidateScript ? feature + 2 : feature + 3, "");
        Add(ref output, char.IsUpper(words[position].Word[0]) ? feature + 4 : feature + 5, "");
    }

    /// <summary>Recognize single-alphabet words and keep mixed forms as a separate feature.</summary>
    private static int Alphabet(ReadOnlySpan<char> word)
    {
        int flags = 0;
        foreach (char value in word)
        {
            if (value is >= 'A' and <= 'Z' or >= 'a' and <= 'z')
                flags |= 1;
            else if (value is >= 'А' and <= 'я' or 'Ё' or 'ё')
                flags |= 2;
        }
        return flags;
    }

    /// <summary>Add a context feature using the same feature hashing as the cached words.</summary>
    private static void Add(ref FeatureSet values, int feature, scoped ReadOnlySpan<char> text) =>
        values.Add(Hash(feature, text));

    /// <summary>Encode numeric feature identities and their text parts with stable hashing.</summary>
    private static int Hash(int feature, scoped ReadOnlySpan<char> text)
    {
        uint hash = unchecked((2166136261u ^ (uint)feature) * 16777619u);
        foreach (char part in text)
            hash = unchecked((hash ^ part) * 16777619u);
        hash ^= hash >> 16;
        return (int)(hash & (FeatureCount - 1));
    }

    /// <summary>Store sparse feature identities in bitmaps indexed by nonempty groups and blocks.</summary>
    private ref struct FeatureSet
    {
        private readonly Span<ulong> blocks;
        private readonly Span<ulong> occupiedBlocks;
        private ulong occupiedGroups;

        /// <summary>Reset the two level bitmap. Callers supply uninitialized stack storage.</summary>
        public FeatureSet(Span<ulong> blocks, Span<ulong> occupiedBlocks)
        {
            this.blocks = blocks;
            this.occupiedBlocks = occupiedBlocks;
            occupiedGroups = 0;
            blocks.Clear();
            occupiedBlocks.Clear();
        }

        /// <summary>Mark each occupied block and group once even for repeated hashes.</summary>
        public void Add(int value)
        {
            int block = value >> 6;
            int group = block >> 6;
            blocks[block] |= 1UL << (value & 63);
            occupiedBlocks[group] |= 1UL << (block & 63);
            occupiedGroups |= 1UL << group;
        }

        /// <summary>Add weights in the original ascending order and clear only occupied storage.</summary>
        public float ScoreAndReset(ReadOnlySpan<float> weights)
        {
            float result = 0;
            while (occupiedGroups != 0)
            {
                int group = RemoveFirst(ref occupiedGroups);
                ulong remainingBlocks = occupiedBlocks[group];
                occupiedBlocks[group] = 0;
                while (remainingBlocks != 0)
                {
                    int block = (group << 6) + RemoveFirst(ref remainingBlocks);
                    int start = block << 6;
                    ulong remainingFeatures = blocks[block];
                    blocks[block] = 0;
                    while (remainingFeatures != 0)
                        result += weights[start + RemoveFirst(ref remainingFeatures)];
                }
            }
            return result;
        }

        /// <summary>Remove the least significant active bit and return its zero-based index.</summary>
        private static int RemoveFirst(ref ulong bits)
        {
            int index = BitOperations.TrailingZeroCount(bits);
            bits &= bits - 1;
            return index;
        }
    }
}
