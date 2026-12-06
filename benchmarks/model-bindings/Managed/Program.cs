using System.Diagnostics;
using System.Text;
using AgPrivacy;

string[] rows = File.ReadAllLines(args[3]);
var models = LocalModels.Load(ReadWeights(args[1]), ReadWeights(args[2]));
int records = int.Parse(args[4]);
int rate = int.Parse(args[5]);

if (records == 0)
{
    foreach (string row in rows)
    {
        var spans = Detect(row);
        Console.WriteLine(string.Join(',', spans.Select(span => $"{span.Kind}:{span.Start}:{span.End}")));
    }
    return;
}

for (int i = 0; i < 1024; i++)
    _ = Detect(rows[i % rows.Length]);

var samples = new Sample[records];
long found = 0;
long started = Stopwatch.GetTimestamp();
for (int i = 0; i < records; i++)
{
    long scheduled = rate == 0 ? 0 : (i + 1L) * Stopwatch.Frequency / rate;
    WaitFor(scheduled - (Stopwatch.GetTimestamp() - started));
    long begin = Stopwatch.GetTimestamp();
    found += Detect(rows[i % rows.Length]).Length;
    long end = Stopwatch.GetTimestamp();
    samples[i] = new Sample(ToNanoseconds(end - begin), ToNanoseconds(end - started - scheduled));
}
long elapsed = ToNanoseconds(Stopwatch.GetTimestamp() - started);
Console.WriteLine($"{elapsed}\t{found}");
foreach (var sample in samples)
    Console.WriteLine($"{sample.Service}\t{sample.Arrival}");

/// <summary>Return a typed managed result with the same UTF-8 coordinate contract.</summary>
Result[] Detect(string text)
{
    var matches = models.Detect(text);
    var result = new Result[matches.People.Count + matches.Addresses.Count];
    int index = 0;
    foreach (var person in matches.People)
        result[index++] = ToBytes(text, 1, person.Start, person.Length);
    foreach (var address in matches.Addresses)
        result[index++] = ToBytes(text, 2, address.Start, address.Length);
    return result;
}

/// <summary>Compute byte coordinates independently of the C ABI implementation.</summary>
static Result ToBytes(string text, int kind, int start, int length) =>
    new(kind, Encoding.UTF8.GetByteCount(text.AsSpan(0, start)),
        Encoding.UTF8.GetByteCount(text.AsSpan(0, start + length)));

/// <summary>Keep the paced schedule independent of previous completions.</summary>
static void WaitFor(long ticks)
{
    if (ticks > 0)
        Thread.Sleep((int)Math.Ceiling(ticks * (1000d / Stopwatch.Frequency)));
}

/// <summary>Read only the requested models for this run.</summary>
static byte[] ReadWeights(string path) => path == "-" ? [] : File.ReadAllBytes(path);

/// <summary>Report durations in the same units as the other drivers.</summary>
static long ToNanoseconds(long ticks) => (long)(ticks * (1_000_000_000d / Stopwatch.Frequency));

readonly record struct Result(int Kind, int Start, int End);
readonly record struct Sample(long Service, long Arrival);
