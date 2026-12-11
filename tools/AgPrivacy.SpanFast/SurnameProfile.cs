using AgPrivacy;
using System.Text.Json;

/// <summary>Use the frozen Fast v3 baseline, including its protected RU and EN span heads.</summary>
internal sealed class ProtectedPrimary : IPersonDetector
{
    private readonly FastSpan baseline;
    private readonly SpanModel proposals;
    private readonly SplitRanker ranker;
    public string Version => "Fast-v3-protected";

    /// <summary>Share base tokenization for the first pass, keeping both original experts for proposals.</summary>
    internal ProtectedPrimary(byte[] left, byte[] right, string folder)
    {
        var logs = PilotSpanSelection.Load(left);
        var news = PilotSpanSelection.Load(right);
        var trees = new PersonTreeRouter(logs, news, Load("Trees"));
        var linear = new PersonBranchRouter(logs, news, Load("Refit"));
        var weights = SpanModel.Load(Path.Combine(folder, "AG-RuFIFIO-Span.bin"));
        baseline = new FastSpan(logs, news, trees, linear, weights, new SharedPair(left, right));
        proposals = new SpanModel(logs, news, trees, linear, null);
        ranker = new SplitRanker(folder);

        byte[] Load(string name) => File.ReadAllBytes(Path.Combine(folder, $"AG-RuFIFIO-{name}.bin"));
    }

    /// <summary>Retain the base result on Latin-only fragments with insufficient English context.</summary>
    public IReadOnlyList<EntitySpan> Find(string text)
    {
        var original = baseline.Find(text);
        bool latin = Extended.IsLatinOnly(text);
        bool english = latin && Extended.EnglishCue(text);
        if (latin && !english) return original;
        var options = proposals.Candidates(text, latin);
        var eligible = Eligibility.Allowed(text, latin, original, options);
        var chosen = ranker.Predict(english, original, options, eligible);
        var spans = new EntitySpan[chosen.Length];
        for (int i = 0; i < spans.Length; i++)
            spans[i] = new EntitySpan(chosen[i][0], chosen[i][1] - chosen[i][0], "PERSON");
        return spans;
    }
}

/// <summary>Each JSON line is an independent string or a complete conversation. Emit offsets only.</summary>
internal static class SurnameProfile
{
    /// <summary>Never carry history across JSON records. Reject malformed input without echoing its contents.</summary>
    internal static int Run(string mode, string folder, byte[] left, byte[] right)
    {
        if (mode is not ("text" or "dialogue" or "wide"))
        {
            Console.Error.WriteLine("Expected surname text|dialogue|wide [PACKAGE].");
            return 2;
        }
        var weights = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "AG-RuSurname.bin"));
        var detector = new RuSurnameDetector(weights, new ProtectedPrimary(left, right, folder));
        try
        {
            while (Console.ReadLine() is { } line)
            {
                if (mode == "text")
                {
                    var text = JsonSerializer.Deserialize<string>(line) ?? throw new JsonException();
                    Console.WriteLine(JsonSerializer.Serialize(Offsets(detector.Find(text))));
                    continue;
                }
                var turns = JsonSerializer.Deserialize<string[]>(line) ?? throw new JsonException();
                using var chat = detector.OpenDialogue(onlyRemembered: mode == "dialogue");
                var output = new int[turns.Length][][];
                for (int i = 0; i < turns.Length; i++)
                    output[i] = Offsets(chat.FindTurn(turns[i] ?? throw new JsonException()));
                Console.WriteLine(JsonSerializer.Serialize(output));
            }
            return 0;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or InvalidDataException)
        {
            Console.Error.WriteLine("Surname input rejected.");
            return 2;
        }
    }

    /// <summary>Expose UTF-16 offsets with an exclusive end, as in detect fast.</summary>
    private static int[][] Offsets(IReadOnlyList<EntitySpan> hits) =>
        hits.Select(hit => new[] { hit.Start, hit.Start + hit.Length }).ToArray();
}
