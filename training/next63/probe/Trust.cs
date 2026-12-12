using System.Text.Json;

namespace AgPrivacy;

/// <summary>Route only whole, two-word candidates from decoded message JSON on the isolated benchmark.</summary>
internal sealed partial class NextVerifier
{
    internal static double[]? Vector;
    internal static long Compared, ChangedByContext;
    internal readonly bool UseTrust;
    private readonly OrgVeto? feminine;
    private readonly Decision? trust;
    private readonly bool guard;
    private readonly Ensemble? verifier, recovery;
    internal static long Verified, RecoveryChecks, Recovered;
    internal static long Bypass;
    private readonly double marginFloor = double.PositiveInfinity;
    private readonly int requiredVotes;

    /// <summary>Small boosted trees exported from the two independent training runs.</summary>
    private sealed class Ensemble
    {
        private readonly record struct Node(int Feature, double Cut, int Left, int Right, double Value);
        private readonly Node[][] trees;
        private readonly double threshold;

        /// <summary>Require forward edges, valid feature indices and finite values before replay.</summary>
        internal Ensemble(JsonElement config)
        {
            threshold = config.GetProperty("threshold").GetDouble();
            var data = config.GetProperty("trees");
            if (!double.IsFinite(threshold) || data.GetArrayLength() is < 1 or > 300)
                throw new InvalidDataException("Invalid decision ensemble");
            trees = new Node[data.GetArrayLength()][];
            for (int i = 0; i < trees.Length; i++)
            {
                int size = data[i].GetArrayLength();
                if (size is < 1 or > 15) throw new InvalidDataException("Invalid depth-three tree");
                trees[i] = new Node[size];
                for (int j = 0; j < size; j++)
                {
                    var row = data[i][j];
                    var n = new Node(row[0].GetInt32(), row[1].GetDouble(), row[2].GetInt32(),
                                     row[3].GetInt32(), row[4].GetDouble());
                    bool leaf = n.Feature == -2 && n.Left == -1 && n.Right == -1;
                    bool branch = n.Feature is >= 0 and < 26 && n.Left > j && n.Left < size
                                  && n.Right > j && n.Right < size;
                    if ((!leaf && !branch) || !double.IsFinite(n.Cut) || !double.IsFinite(n.Value))
                        throw new InvalidDataException("Invalid tree node");
                    trees[i][j] = n;
                }
            }
        }

        /// <summary>Match sklearn float32 inputs, double cutoffs and pre-scaled leaf outputs.</summary>
        internal bool Accept(ReadOnlySpan<double> x)
        {
            double sum = 0;
            foreach (var tree in trees)
            {
                Node n = tree[0];
                while (n.Feature >= 0)
                    n = tree[(float)x[n.Feature] <= n.Cut ? n.Left : n.Right];
                sum += n.Value;
            }
            return sum >= threshold;
        }
    }

    /// <summary>Apply a trained linear stack to raw expert scores, then at most one bounded schema adjustment.</summary>
    private sealed class Decision
    {
        private readonly double[] weights;
        private readonly double[] roles;
        private readonly double threshold;
        private readonly bool neutral;

        /// <summary>The fitted intercept is folded into the operating threshold during export.</summary>
        internal Decision(JsonElement config, string mode)
        {
            weights = config.GetProperty("weights").EnumerateArray().Select(x => x.GetDouble()).ToArray();
            roles = config.GetProperty("roles").EnumerateArray().Select(x => x.GetDouble()).ToArray();
            threshold = config.GetProperty("threshold").GetDouble();
            if (weights.Length != 16 || roles.Length != 4 || roles[0] != 0 ||
                weights.Concat(roles).Any(x => !double.IsFinite(x)) || !double.IsFinite(threshold)
                || roles.Any(x => Math.Abs(x) > 0.8))
                throw new InvalidDataException("Invalid trust coefficients");
            neutral = mode == "neutral";
        }

        /// <summary>Choose a single context category. Repeating a company hint cannot multiply its influence.</summary>
        internal bool Classify(ReadOnlySpan<double> input, LogLeafContext context)
        {
            double score = 0;
            for (int i = 0; i < weights.Length; i++) score += input[i] * weights[i];
            if (neutral) return score >= threshold;
            int hints = Roles(context.Owner.Parent, true) | Roles(context.Siblings(), true)
                | Roles(context.Field ?? "", true) | Roles(context.Owner.Prose, true);
            int role = (hints & 4) != 0 ? 0 : hints & 3;
            bool mask = score + roles[role] >= threshold;
            if (mask != (score >= threshold)) ChangedByContext++;
            return mask;
        }
    }

    /// <summary>For unsupported shapes defer to the previous model. Input features contain no field names or IDs.</summary>
    internal bool? TrustPair(string value, LogLeafContext context, EntitySpan? hit)
    {
        bool missing = !hit.HasValue;
        if (value.Length > OrgVeto.Limit * 2 + 1 || (guard && missing)) return null;
        int split = value.IndexOf(' ');
        if (split <= 0 || split == value.Length - 1) return null;
        if (split > OrgVeto.Limit || value.Length - split - 1 > OrgVeto.Limit) return null;
        string left = value[..split], right = value[(split + 1)..];
        if (!Title().IsMatch(left) || !Title().IsMatch(right)) return null;
        left = left.ToLowerInvariant().Replace('ё','е');
        right = right.ToLowerInvariant().Replace('ё','е');
        if (Patronymic().IsMatch(left) || Patronymic().IsMatch(right)) return null;
        // Only accept the original exact span. No additional expert can create a hit on this path.
        if (double.IsFinite(marginFloor) && hit is { DetectorMargin: double margin } candidate
            && float.IsFinite((float)margin)
            && (float)margin >= marginFloor && (candidate.DetectorVotes & requiredVotes) == requiredVotes)
        {
            Bypass++;
            return true;
        }
        Span<double> x = stackalloc double[26];
        x.Clear();
        if (!org!.TryScore(left, right, out x[6]) || !pairRecovery!.TryScore(left, right, out x[7])
            || !feminine!.TryScore(left, right, out x[8])) return null;
        if (LooksAdjectival(left) != LooksAdjectival(right))
        {
            string given = LooksAdjectival(left) ? right : left;
            if (!adjRecovery!.TryScore(given, given, out x[9])) return null;
            x[10] = 1;
        }
        // The original role weights must not enter the stack a second time.
        int capacity = 4 * value.Length + 25;
        var features = new Features(stackalloc int[capacity], stackalloc double[capacity]);
        features.Add(Buckets);
        features.Add("len:2");
        features.Add("case:0:title");
        features.Add("case:1:title");
        Span<double> shape = stackalloc double[18];
        shape.Clear();
        AddWord(ref features, left, 0, right, shape);
        AddWord(ref features, right, 1, "", shape);
        x[0] = missing ? 0 : 1;
        for (int j = 0; j < heads.Length; j++) x[1+j] = features.Evaluate(heads[j]);
        x[11] = Math.Max(Math.Max(x[2], x[3]), Math.Max(x[4], x[5])) - x[1];
        x[12] = Math.Max(0, x[11] - cut);
        x[13] = Math.Max(shape[16], shape[17]);
        x[14] = Math.Max(0, x[6]);
        x[15] = Math.Min(0, x[7]);
        x[16] = hit?.DetectorMargin ?? -1;
        x[17] = hit?.DetectorVotes ?? 0;
        x[18] = left.Length;
        x[19] = right.Length;
        x[20] = LooksAdjectival(left) || left.EndsWith("ий", StringComparison.Ordinal) ? 1 : 0;
        x[21] = LooksAdjectival(right) || right.EndsWith("ий", StringComparison.Ordinal) ? 1 : 0;
        x[22] = EndingClass(left);
        x[23] = EndingClass(right);
        x[24] = VowelCount(left);
        x[25] = VowelCount(right);
        Compared++;
        // For a supported pair only one decision model runs. Neighbouring keys cannot create a hit.
        if (verifier != null)
        {
            if (!missing)
            {
                Verified++;
                return verifier.Accept(x);
            }
            if (recovery == null) return false;
            RecoveryChecks++;
            if (!recovery.Accept(x)) return false;
            Recovered++;
            return true;
        }
        if (trust == null)
        {
            Vector = x.ToArray();
            return null;
        }
        bool mask = trust.Classify(x, context);
        if (missing && mask) Proposed++;
        return mask;
    }

    /// <summary>Coarse agreement cues are model inputs, never a hard veto on a surname.</summary>
    private static int EndingClass(string word) => word[^1] switch
    {
        'а' or 'я' => 1,
        'о' or 'е' => 2,
        'ь' => 3,
        _ => 0
    };

    /// <summary>Count vowels in the normalized Cyrillic word without retaining its spelling.</summary>
    private static int VowelCount(string word)
    {
        int total = 0;
        foreach (char c in word)
            if ("аеиоуыэюя".Contains(c)) total++;
        return total;
    }
}
