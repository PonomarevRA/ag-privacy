using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgPrivacy;

/// <summary>Single-thread benchmark only. Read one immutable model before the detector starts.</summary>
internal sealed partial class NextVerifier
{
    private const int Buckets = 8192;
    private readonly double[][] heads;
    private readonly double cut;
    private readonly OrgVeto? org;
    private readonly OrgVeto? pairRecovery;
    private readonly OrgVeto? adjRecovery;
    private readonly double[]? contextWeights;
    internal static long Proposed, PairCalls, AdjCalls;
    internal static long CnnCalls;
    internal static long CnnVetoes;
    internal static string Digest { get; private set; } = "";
    internal static long Candidates;
    internal static long Skipped;
    internal static long SkippedHeads;
    internal static long EarlyPerson;
    internal static readonly long[] Calls = new long[5];
    internal static readonly long[] First = new long[5];

    /// <summary>Load frozen experts and only the decision blocks used by the selected arm.</summary>
    internal NextVerifier()
    {
        string[] args = Environment.GetCommandLineArgs();
        byte[] bytes = File.ReadAllBytes(args[1]);
        Digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        cut = root.GetProperty("cut").GetDouble();
        if (!double.IsFinite(cut)) throw new InvalidDataException("Invalid operating point");
        string mode = args[4];
        guard = mode == "guard";
        bool updated = mode is "revise" or "paired" or "early" or "check" or "strict60";
        UseTrust = updated || mode is "extract" or "neutral" or "trust" or "nofem" or "split" or "verify" or "guard";
        if (UseTrust)
        {
            feminine = new OrgVeto(root.GetProperty("fem"));
            if (updated)
            {
                verifier = new Ensemble(root.GetProperty("hit60"));
                string route = mode switch
                {
                    "revise" => "recovery",
                    "strict60" => "miss60",
                    _ => "balanced"
                };
                if (mode != "check") recovery = new Ensemble(root.GetProperty(route));
                if (mode == "early")
                {
                    var gate = root.GetProperty("gate60");
                    requiredVotes = gate.GetProperty("votes").GetInt32();
                    marginFloor = gate.GetProperty("margin").GetDouble();
                    if (requiredVotes is < 0 or > 3 || !double.IsFinite(marginFloor) || marginFloor < 0)
                        throw new InvalidDataException("Invalid early acceptance rule");
                }
            }
            else if (mode is "split" or "verify")
            {
                verifier = new Ensemble(root.GetProperty("verifier"));
                if (mode == "split") recovery = new Ensemble(root.GetProperty("recovery"));
            }
            else if (mode != "extract")
                trust = new Decision(root.GetProperty(mode == "nofem" ? "nofem" : "trust"), mode);
            mode = "combined";
        }
        if (mode == "previous") org = new OrgVeto(root.GetProperty("previous"));
        if (mode is "org" or "context" or "combined") org = new OrgVeto(root.GetProperty("org"));
        if (mode is "pair" or "recover" or "combined") pairRecovery = new OrgVeto(root.GetProperty("recover"));
        if (mode is "adj" or "recover" or "combined") adjRecovery = new OrgVeto(root.GetProperty("adj"));
        if (mode is "context" or "combined")
        {
            contextWeights = root.GetProperty("offsets").EnumerateArray().Select(x => x.GetDouble()).ToArray();
            if (contextWeights.Length != 4 || contextWeights.Any(x => !double.IsFinite(x)))
                throw new InvalidDataException("Expected four finite schema weights");
        }
        heads = root.GetProperty("weights").EnumerateArray()
            .Select(row => row.EnumerateArray().Select(x => x.GetDouble()).ToArray()).ToArray();
        if (heads.Length != 5 || heads.Any(row => row.Length != Buckets + 10 || row.Any(x => !double.IsFinite(x))))
            throw new InvalidDataException("Invalid verifier weights");
    }

    /// <summary>Reset the counters after JIT warmup without changing the model.</summary>
    internal static void Reset()
    {
        Candidates = Skipped = SkippedHeads = EarlyPerson = CnnCalls = CnnVetoes = 0;
        Proposed = PairCalls = AdjCalls = 0;
        Compared = ChangedByContext = 0;
        Verified = RecoveryChecks = Recovered = Bypass = 0;
        Array.Clear(Calls);
        Array.Clear(First);
    }

    /// <summary>Hold the signed sparse design once per candidate, independent of the number of heads.</summary>
    private ref struct Features(Span<int> indices, Span<double> coefficients)
    {
        private int count = 0;
        private readonly Span<int> slots = indices;
        private readonly Span<double> factors = coefficients;

        /// <summary>Store a lexical feature using the exact hash used in training.</summary>
        public void Add(string name, double value = 1)
        {
            int hash = Hash(name);
            Add((int)(Math.Abs((long)hash) % Buckets), hash < 0 ? -value : value);
        }

        /// <summary>The intercept and role offsets have explicit un-hashed indices.</summary>
        public void Add(int index, double value = 1)
        {
            slots[count] = index;
            factors[count++] = value;
        }

        /// <summary>Apply a trained linear expert to the shared candidate features.</summary>
        public readonly double Evaluate(double[] row)
        {
            double score = 0;
            for (int i = 0; i < count; i++) score += row[slots[i]] * factors[i];
            return score;
        }
    }

    /// <summary>Gate the one-word classifier to a pair with a single adjective-like ending.</summary>
    private static bool LooksAdjectival(string s) =>
        s.EndsWith("ый", StringComparison.Ordinal) || s.EndsWith("ая", StringComparison.Ordinal)
        || s.EndsWith("ой", StringComparison.Ordinal);

    /// <summary>Propose a missing whole PERSON span. All proposals still pass the original experts.</summary>
    internal bool TryRecover(string value)
    {
        if ((pairRecovery == null && adjRecovery == null) || value.Length > 37) return false;
        int k = value.IndexOf(' ');
        if (k < 1 || k == value.Length - 1) return false;
        string left = value[..k], right = value[(k + 1)..];
        if (!Title().IsMatch(left) || !Title().IsMatch(right)) return false;
        left = left.ToLowerInvariant().Replace('ё', 'е');
        right = right.ToLowerInvariant().Replace('ё', 'е');
        bool positive = false;
        if (adjRecovery != null && LooksAdjectival(left) != LooksAdjectival(right))
        {
            string given = LooksAdjectival(left) ? right : left;
            if (adjRecovery.TryClassify(given, given, out positive)) AdjCalls++;
        }
        if (!positive && pairRecovery != null && pairRecovery.TryClassify(left, right, out positive))
            PairCalls++;
        if (positive) Proposed++;
        return positive;
    }

    /// <summary>Only use unambiguous schema roles. Earlier role extraction drops conflicts.</summary>
    private double Offset(ReadOnlySpan<double> inputs)
    {
        if (contextWeights == null) return 0;
        return contextWeights[0] * inputs[5] + contextWeights[1] * inputs[6]
             + contextWeights[2] * inputs[8] + contextWeights[3] * inputs[9];
    }

    /// <summary>Keep upstream masks on unsupported shapes. Check linear experts before an optional AG-RuOrg veto.</summary>
    internal bool Keep(string value, string parent, string siblings, string prose)
    {
        if (value.Length > 128) return true;
        string[] pair = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (pair.Length != 2 || !Title().IsMatch(pair[0]) || !Title().IsMatch(pair[1])) return true;
        string left = pair[0].ToLowerInvariant().Replace('ё', 'е');
        string right = pair[1].ToLowerInvariant().Replace('ё', 'е');
        if (Patronymic().IsMatch(left) || Patronymic().IsMatch(right)) return true;

        // Each character contributes at most four grams. The fixed prefix, suffix,
        // word-shape, context and intercept terms require at most 25 extra slots.
        int capacity = 4 * value.Length + 25;
        var features = new Features(stackalloc int[capacity], stackalloc double[capacity]);
        features.Add(Buckets);
        features.Add("len:2");
        features.Add("case:0:title");
        features.Add("case:1:title");
        Span<double> inputs = stackalloc double[18];
        inputs.Clear();
        AddWord(ref features, left, 0, right, inputs);
        AddWord(ref features, right, 1, "", inputs);
        AddContext(ref features, parent, siblings, prose, inputs);
        Candidates++;
        Calls[0]++;
        double person = features.Evaluate(heads[0]);
        First[1]++;
        for (int index = 1; index < heads.Length; index++)
        {
            Calls[index]++;
            if (features.Evaluate(heads[index]) - person < cut) continue;
            if (index < heads.Length - 1)
            {
                Skipped++;
                SkippedHeads += heads.Length - 1 - index;
            }
            return false;
        }

        // A CNN veto is only possible after all ordinary vetoes declined the candidate.
        if (org == null || !org.TryClassify(left, right, out bool veto, Offset(inputs))) return true;
        CnnCalls++;
        if (veto) CnnVetoes++;
        return !veto;
    }

    /// <summary>Replicate dictionary-style feature deduplication including last-write wins for shared n-grams.</summary>
    private static void AddWord(ref Features features, string word, int position, string following, scoped Span<double> inputs)
    {
        int vowels = 0;
        foreach (char c in word)
            if ("уеыаоэяию".Contains(c)) vowels++;

        bool adjective = Adjective().IsMatch(word);
        bool surname = Surname().IsMatch(word);
        inputs[1 + position] = word.Length;
        inputs[3 + position] = vowels;
        inputs[14 + position] = adjective ? 1 : 0;
        inputs[16 + position] = surname ? 1 : 0;
        features.Add($"word-length:{position}:{Math.Min(word.Length, 12)}");
        features.Add($"vowels:{position}:{vowels}");
        features.Add($"forms:{position}:{adjective}:{surname}");
        for (int width = 2; width <= 4 && width <= word.Length; width++)
        {
            features.Add($"prefix:{position}:{word.AsSpan(0, width)}", 0.8);
            features.Add($"suffix:{position}:{word.AsSpan(word.Length - width)}", 1.25);
        }
        for (int width = 2; width <= 3; width++)
        {
            int count = word.Length - width + 1;
            if (count < 1) continue;
            double mass = 0.9 / Math.Sqrt(count);
            for (int i = 0; i < count; i++)
            {
                var gram = word.AsSpan(i, width);
                if (word.AsSpan(0, i + width - 1).Contains(gram, StringComparison.Ordinal)) continue;
                features.Add($"char:{position}:{gram}", mass);
                if (!following.AsSpan().Contains(gram, StringComparison.Ordinal))
                    features.Add($"shared-char:{gram}", 0.7 * mass);
            }
        }
    }

    /// <summary>Apply independent context offsets only when all recognized roles agree.</summary>
    private static void AddContext(ref Features features, string parent, string siblings, string prose, scoped Span<double> inputs)
    {
        int p = Roles(parent);
        int s = Roles(siblings);
        int t = Roles(prose);
        uint combined = (uint)(p | s | t);
        if (!BitOperations.IsPow2(combined)) return;
        int role = BitOperations.TrailingZeroCount(combined);
        inputs[5 + role] = p != 0 ? 1 : 0;
        inputs[8 + role] = s != 0 ? 1 : 0;
        inputs[11 + role] = t != 0 ? 1 : 0;
        int offset = Buckets + 1 + role;
        if (p != 0) features.Add(offset);
        if (s != 0) features.Add(offset + 3);
        if (t != 0) features.Add(offset + 6);
    }

    /// <summary>Match English and Russian hints while keeping all other characters as delimiters.</summary>
    private static bool IsRoleLetter(char value) =>
        char.IsAsciiLetter(value) || value is >= 'А' and <= 'я' or 'Ё' or 'ё';

    /// <summary>Separate camelCase and mixed scripts so Russian fields retain existing ASCII hints.</summary>
    private static int Roles(string text, bool contacts = false)
    {
        int roles = 0;
        Span<char> token = stackalloc char[16];
        for (int i = 0; i < text.Length;)
        {
            if (!IsRoleLetter(text[i]))
            {
                i++;
                continue;
            }
            int start = i++;
            while (i < text.Length && IsRoleLetter(text[i]))
            {
                if (char.IsAscii(text[i - 1]) != char.IsAscii(text[i])) break;
                if (char.IsLower(text[i - 1]) && char.IsUpper(text[i])) break;
                i++;
            }
            if (i - start > token.Length) continue;
            int length = text.AsSpan(start, i - start).ToLowerInvariant(token);
            roles |= token[..length] switch
            {
                "contact" or "representative" or "manager" or "контакт" or "представитель"
                    or "уполномоченный" or "контактное" or "coordinator" when contacts => 1,
                "user" or "employee" or "customer" or "operator" or "caller" or "reviewer" or "author" or
                "worker" or "signer" or "engineer" or "staff" or "client" or "recipient" or "technician" or "analyst" or
                "сотрудник" or "оператор" or "исполнитель" or "ответственный" or "пользователь" or
                "клиент" or "автор" or "работник" or "инженер" or "получатель" or
                "аналитик" or "рецензент" or "подписант" or "специалист" or "менеджер" or
                "заявитель" or "физлицо" or "сотрудника" or "пользователя" or "клиента" or
                "исполнителя" => 1,
                "vendor" or "company" or "agency" or "supplier" or "firm" or "partner" or "business" or
                "corporation" or "merchant" or "enterprise" or "organization" or "contractor" or "retailer" or
                "организация" or "поставщик" or "подрядчик" or "контрагент" or "фирма" or
                "компания" or "предприятие" or "корпорация" or "агентство" or "партнёр" or
                "партнер" or "продавец" or "работодатель" or "юрлицо" or "организации" or
                "компании" or "поставщика" => 2,
                "region" or "site" or "district" or "city" or "village" or "locality" or "province" or
                "county" or "destination" or "town" or "airport" or "municipality" or "territory" or
                "город" or "район" or "адрес" or "ориентир" or "регион" or
                "область" or "село" or "деревня" or "посёлок" or "поселок" or
                "территория" or "округ" or "муниципалитет" or "аэропорт" or "локация" or
                "улица" or "местоположение" or "города" or "района" or "адреса" => 4,
                _ => 0
            };
        }
        return roles;
    }

    /// <summary>Match sklearn FeatureHasher's signed MurmurHash3 x86-32, seed zero, UTF-8 bytes.</summary>
    private static int Hash(string feature)
    {
        Span<byte> bytes = stackalloc byte[64];
        int length = Encoding.UTF8.GetBytes(feature, bytes);
        uint hash = 0;
        for (int i = 0; i < length; i += 4)
        {
            uint block = 0;
            int count = Math.Min(4, length - i);
            for (int j = 0; j < count; j++)
                block |= (uint)bytes[i + j] << (8 * j);
            hash ^= unchecked(BitOperations.RotateLeft(block * 0xcc9e2d51u, 15) * 0x1b873593u);
            if (count == 4) hash = unchecked(BitOperations.RotateLeft(hash, 13) * 5 + 0xe6546b64u);
        }
        hash ^= (uint)length;
        hash = unchecked((hash ^ (hash >> 16)) * 0x85ebca6bu);
        hash = unchecked((hash ^ (hash >> 13)) * 0xc2b2ae35u);
        return unchecked((int)(hash ^ (hash >> 16)));
    }

    [GeneratedRegex(@"^[А-ЯЁ][а-яё]*(?:[-‑][А-ЯЁ][а-яё]*)*\z")]
    private static partial Regex Title();

    [GeneratedRegex(@"(?:[ое]вич|[ое]вна|[ео]вича|[ео]вны|ична)$")]
    private static partial Regex Patronymic();

    [GeneratedRegex(@"(?:[нт][аыо]я|[ыи]й|[оа]вая|[ео]ное|[сц]кая|[сц]кий|[чш]ая|нная|овая|евая|ская)$")]
    private static partial Regex Adjective();

    [GeneratedRegex(@"(?:(?:ов|ев|ин)(?:а|у|ым|ой)?|енко|ко|ян|ук|юк|дзе|швили|ский|ская|цкий|цкая)$")]
    private static partial Regex Surname();
}
