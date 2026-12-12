using TokenRange = AgPrivacy.MicroPersonModel.TokenRange;
using System.Buffers;
using System.Buffers.Binary;

namespace AgPrivacy.Next;

/// <summary>Specialized evaluator for two mode-5 checkpoints with an identical base and veto policy.</summary>
internal sealed partial class SharedPair
{
    private const int Header = 32;
    private const int FeatureCount = 1 << 17;
    private const int WindowBytes = 12 + FeatureCount * sizeof(float);
    private const int DecisionBytes = DecisionFeatures.MaximumFileBytes;
    private const int MaximumWindowFeatures = 2200;
    private readonly MicroPersonModel parent;
    internal MicroPersonModel Parent => parent;
    private readonly float[] weights, left, right, cutoffs;
    private readonly float[] veto, rescue;
    private readonly float vetoThreshold, rescueThreshold;

    /// <summary>Reject incompatible model pairs before sharing any computation.</summary>
    public SharedPair(ReadOnlySpan<byte> logs, ReadOnlySpan<byte> news)
    {
        if (logs.Length < Header || logs.Length != news.Length || !logs.StartsWith("AGPILOT1"u8)
            || BinaryPrimitives.ReadInt32LittleEndian(logs[8..]) != 5)
            throw new InvalidDataException("Expected matching AGPILOT1 mode 5.");
        int length = BinaryPrimitives.ReadInt32LittleEndian(logs[12..]);
        if (length <= WindowBytes || length > WindowBytes + MicroPersonModel.MaximumFileBytes ||
            logs.Length != Header + length + 3 * DecisionBytes + 4)
            throw new InvalidDataException("Invalid checkpoint length.");
        int head = Header + length;
        int scope = head + DecisionBytes;
        if (!logs[..head].SequenceEqual(news[..head]) || !logs[scope..].SequenceEqual(news[scope..])
            || BinaryPrimitives.ReadInt32LittleEndian(logs[scope..]) != 1)
            throw new InvalidDataException("Base, cutoffs and veto policy must match.");
        var body = logs.Slice(Header, length);
        if (!body.StartsWith("AGSPAN01"u8) || !float.IsFinite(BinaryPrimitives.ReadSingleLittleEndian(body[8..])))
            throw new InvalidDataException("Invalid AGSPAN01 header.");
        parent = MicroPersonModel.Load(body[WindowBytes..]);
        weights = ReadWeights(body[12..WindowBytes]);
        cutoffs = ReadWeights(logs[16..Header]);
        left = ReadDecision(logs.Slice(head, DecisionBytes));
        right = ReadDecision(news.Slice(head, DecisionBytes));
        var vetoBytes = logs.Slice(scope + 4, DecisionBytes);
        veto = ReadDecision(vetoBytes);
        vetoThreshold = BinaryPrimitives.ReadSingleLittleEndian(vetoBytes[8..]);
        var rescueBytes = logs[(scope + 4 + DecisionBytes)..];
        rescue = ReadDecision(rescueBytes);
        rescueThreshold = BinaryPrimitives.ReadSingleLittleEndian(rescueBytes[8..]);
    }

    /// <summary>Parse a bounded little-endian coefficient array, excluding NaN and infinities.</summary>
    private static float[] ReadWeights(ReadOnlySpan<byte> data)
    {
        var result = new float[data.Length / 4];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = BinaryPrimitives.ReadSingleLittleEndian(data[(i * 4)..]);
            if (!float.IsFinite(result[i])) throw new InvalidDataException("Nonfinite coefficient.");
        }
        return result;
    }

    /// <summary>Use the native format validator before reading the two distinct decision vectors.</summary>
    private static float[] ReadDecision(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != DecisionBytes || !bytes.StartsWith("AGDECI01"u8)
            || !float.IsFinite(BinaryPrimitives.ReadSingleLittleEndian(bytes[8..])))
            throw new InvalidDataException("Invalid decision head.");
        return ReadWeights(bytes[12..]);
    }

    /// <summary>Compute the Cyrillic minus Latin letter count for a UTF-16 slice.</summary>
    private static int AlphabetBalance(ReadOnlySpan<char> value)
    {
        int count = 0;
        foreach (char letter in value)
        {
            if (letter is >= 'А' and <= 'я' or 'Ё' or 'ё')
                count++;
            else if (letter is >= 'A' and <= 'Z' or >= 'a' and <= 'z')
                count--;
        }
        return count;
    }

    /// <summary>Validate once and share each normalized UTF-16 word across BIO, Logs and News.</summary>
    public void FindInto(string text, scoped ref BranchHits logs, scoped ref BranchHits news)
    {
        ArgumentNullException.ThrowIfNull(text);
        var reader = new MicroPersonModel.TokenReader(text);
        int capacity = Math.Min(MicroPersonModel.MaxTokens, (text.Length + 1) / 2);
        TokenRange[]? ranges = null;
        char[]? lower = null;
        try
        {
            // At most one BIO interval starts per token. Keep the two slices disjoint.
            Span<TokenRange> scratch = capacity <= 128 ? stackalloc TokenRange[2 * capacity] :
                (ranges = ArrayPool<TokenRange>.Shared.Rent(2 * capacity));
            Span<char> chars = text.Length <= 512 ? stackalloc char[text.Length] :
                (lower = ArrayPool<char>.Shared.Rent(text.Length));
            var tokens = new TokenView(text, chars, scratch[..capacity], reader);
            if (tokens.Count < 2) return;
            var prior = scratch.Slice(capacity, tokens.Count);
            int count = tokens.Decode(parent, prior);
            Evaluate(text, tokens, prior[..count], ref logs, ref news);
        }
        finally
        {
            if (lower != null) ArrayPool<char>.Shared.Return(lower, clearArray: true);
            if (ranges != null) ArrayPool<TokenRange>.Shared.Return(ranges, clearArray: true);
        }
    }

    /// <summary>Score the common windows and copy only surviving intervals into the caller's buffers.</summary>
    private void Evaluate(string text, scoped TokenView tokens, scoped ReadOnlySpan<TokenRange> previous,
        scoped ref BranchHits logs, scoped ref BranchHits news)
    {
        int[]? scriptsRental = null;
        var a = new WindowBuffer(stackalloc ScoredWindow[8]);
        var b = new WindowBuffer(stackalloc ScoredWindow[8]);
        try
        {
            Span<int> scripts = tokens.Count <= 128 ? stackalloc int[tokens.Count] :
                (scriptsRental = ArrayPool<int>.Shared.Rent(tokens.Count)).AsSpan(0, tokens.Count);
            for (int i = 0; i < scripts.Length; i++) scripts[i] = Alphabet(tokens[i].Word);
            CollectWindows(text, tokens, previous, scripts, ref a, ref b);
            Resolve(text, tokens, a.Items, ref logs);
            // Suppression uses the shared base score and boundaries, never the head score.
            if (a.Count == 1 && b.Count == 1 && a.Items[0].Start == b.Items[0].Start &&
                a.Items[0].End == b.Items[0].End)
            {
                if (logs.Count != 0) news.Add(logs.AsSpan()[0]);
                return;
            }
            Resolve(text, tokens, b.Items, ref news);
        }
        finally
        {
            a.Dispose();
            b.Dispose();
            if (scriptsRental != null) ArrayPool<int>.Shared.Return(scriptsRental, true);
        }
    }

    /// <summary>Keep both decision sums in feature order while visiting each sparse feature once.</summary>
    private (float Logs, float News) ScoreHeads(ReadOnlySpan<DecisionFeatures.Feature> features)
    {
        float l = 0, r = 0;
        foreach (var item in features)
        {
            l += left[item.Index] * item.Value;
            r += right[item.Index] * item.Value;
        }
        return (l, r);
    }

    /// <summary>Accumulate independently accepted candidates using one shared window traversal.</summary>
    private void CollectWindows(string text, scoped TokenView tokens, scoped ReadOnlySpan<TokenRange> previous,
        scoped ReadOnlySpan<int> scripts, scoped ref WindowBuffer a, scoped ref WindowBuffer b)
    {
        int whole = AlphabetBalance(text);
        Span<ulong> blocks = stackalloc ulong[FeatureCount / 64];
        Span<ulong> occupied = stackalloc ulong[FeatureCount / (64 * 64)];
        Span<int> hashes = stackalloc int[MaximumWindowFeatures];
        Span<DecisionFeatures.Feature> small = stackalloc DecisionFeatures.Feature[DecisionFeatures.MaximumFeatures];
        var features = new FeatureSet(blocks, occupied);
        Span<DecisionFeatures.WordBlock> cache = stackalloc DecisionFeatures.WordBlock[DecisionFeatures.CacheSlots];
        cache.Clear();
        int prior = 0;
        for (int first = 0; first < tokens.Count - 1; first++)
        {
            int start = tokens[first].Start;
            prior = FirstPossibleOverlap(previous, prior, start);
            int written = 0;
            for (int last = first + 1; last < tokens.Count && last <= first + 3; last++)
            {
                if (!Joinable(text, tokens[last - 1], tokens[last])) break;
                if (last == first + 1)
                    written = WriteWordAndGap(hashes, text, tokens, scripts, first, first);
                written += WriteWordAndGap(hashes[written..], text, tokens, scripts, first, last);
                int end = tokens[last].Start + tokens[last].Length;
                int limit = end;
                if (tokens[last].Length == 1 && end < text.Length && text[end] == '.') limit++;
                for (; end <= limit; end++)
                {
                    foreach (int hash in hashes[..written]) features.Add(hash);
                    CollectContext(ref features, text, tokens, scripts, previous, prior, first, last, end);
                    float value = features.ScoreAndReset(weights);
                    int count = DecisionFeatures.Collect(text, tokens, first, last, end, value, small, cache);
                    var (l, r) = ScoreHeads(small[..count]);
                    int balance = AlphabetBalance(text.AsSpan(start, end - start));
                    bool cyr = balance > 0;
                    bool ru = whole > balance || (whole == balance && cyr);
                    float cutoff = cutoffs[(ru ? 0 : 2) + (cyr ? 0 : 1)];
                    if (l >= cutoff) a.Add(new(start, end, first, last, l, value));
                    if (r >= cutoff) b.Add(new(start, end, first, last, r, value));
                }
            }
        }
    }

    /// <summary>Apply the original greedy order before vetoing a winner, never reopening its interval.</summary>
    private void Resolve(string text, scoped TokenView tokens, scoped Span<ScoredWindow> accepted,
        scoped ref BranchHits destination)
    {
        if (accepted.IsEmpty) return;
        if (accepted.Length > 1)
            accepted.Sort(static (a, b) => a.Value == b.Value ? a.Start.CompareTo(b.Start) : b.Value.CompareTo(a.Value));
        int winners = 0;
        foreach (var s in accepted)
        {
            int j = 0;
            while (j < winners && (accepted[j].End <= s.Start || accepted[j].Start >= s.End)) j++;
            if (j == winners) accepted[winners++] = s;
        }
        foreach (var s in accepted[..winners])
        {
            if (!Suppress(text, tokens, s))
                destination.Add(new EntitySpan(s.Start, s.End - s.Start, "PERSON"));
        }
        destination.SortByStart();
    }

    /// <summary>Hold short runs on the stack and return any long-message overflow storage on exit.</summary>
    private ref struct WindowBuffer(Span<ScoredWindow> initial)
    {
        private Span<ScoredWindow> storage = initial;
        private ScoredWindow[]? rental;
        public int Count { get; private set; }
        public readonly Span<ScoredWindow> Items => storage[..Count];

        /// <summary>Retain insertion order when a new candidate exceeds the current capacity.</summary>
        public void Add(ScoredWindow item)
        {
            if (Count == storage.Length)
            {
                var next = ArrayPool<ScoredWindow>.Shared.Rent(checked(storage.Length * 2));
                storage.CopyTo(next);
                if (rental != null) ArrayPool<ScoredWindow>.Shared.Return(rental, true);
                storage = rental = next;
            }
            storage[Count++] = item;
        }

        /// <summary>Clear every rented window, including discarded candidates.</summary>
        public void Dispose()
        {
            if (rental != null) ArrayPool<ScoredWindow>.Shared.Return(rental, true);
        }
    }

    /// <summary>Mode 5 scope 1 tests lowercase Cyrillic winners and permits the three-word rescue.</summary>
    private bool Suppress(string text, TokenView tokens, ScoredWindow s)
    {
        var value = text.AsSpan(s.Start, s.End - s.Start);
        if (AlphabetBalance(value) <= 0) return false;
        foreach (char c in value) if (char.IsUpper(c)) return false;
        Span<DecisionFeatures.Feature> features = stackalloc DecisionFeatures.Feature[DecisionFeatures.MaximumFeatures];
        int count = DecisionFeatures.Collect(text, tokens, s.First, s.Last, s.End, s.BaseScore, features);
        if (DecisionFeatures.Evaluate(veto, features[..count]) >= vetoThreshold) return false;
        return s.Last != s.First + 2 || DecisionFeatures.Evaluate(rescue, features[..count]) < rescueThreshold;
    }

    private readonly record struct ScoredWindow(int Start, int End, int First, int Last, float Value, float BaseScore);
}
