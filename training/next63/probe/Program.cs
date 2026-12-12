using AgPrivacy;
using System.Text.Json;

// Bench-only entry point. The frozen Next assembly reads the weight path and mode from argv.
if (args.Length != 4 || args[3] is not ("extract" or "paired" or "early"))
    throw new ArgumentException("Expected weights, inputs, outputs, extract|paired");
var detector = new AgRuFiFioNext();
var owner = new LogObjectContext("payload", "Запись ");
owner.Add("value");
owner.Add("sibling");
var leaf = new LogLeafContext(owner,"value");
using var output = new StreamWriter(args[2]);
foreach (var line in File.ReadLines(args[1]))
{
    var input = JsonSerializer.Deserialize<Input>(line)!;
    var hits = detector.Find(input.Text).ToList();
    NextVerifier.Vector = null;
    long before = NextVerifier.Bypass;
    if (input.Leaf && !detector.Keep(input.Text, hits, leaf)) hits.Clear();
    var spans = new List<int[]>();
    double? score = null;
    int votes = 0;
    foreach (var hit in hits)
    {
        if (hit.Type != "PERSON") continue;
        spans.Add([hit.Start, hit.Start + hit.Length]);
        if (hit.Start == 0 && hit.Length == input.Text.Length)
        {
            score = hit.DetectorMargin;
            votes = hit.DetectorVotes;
        }
    }
    output.WriteLine(JsonSerializer.Serialize(new {spans, score, votes, x = NextVerifier.Vector, early = NextVerifier.Bypass > before}));
}

Console.WriteLine(JsonSerializer.Serialize(new {NextVerifier.Verified, NextVerifier.Bypass, NextVerifier.RecoveryChecks}));

/// <summary>Only the routing flag and decoded text enter inference.</summary>
record Input(string Text, bool Leaf);
