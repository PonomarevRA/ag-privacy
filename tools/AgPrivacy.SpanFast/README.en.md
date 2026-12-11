# AG-RuSurname + Fast v3

[Build and use the new profiles](../../docs/ru-surname.en.md) · [Results and limitations](../../docs/surname-comparison.md)

## Previous release notes and measurements for Fast v2

[Русский](README.md) · [Benchmark summaries](evidence/)

This standalone .NET 10 experiment uses the Logs and News experts, two routers and a span scorer. It needs no RuBERT service or runtime surname dictionary. It leaves the library's default model untouched.

## Try it with synthetic data

From the repository root, use the .NET 10 SDK and Python 3.10 or later.

```sh
cd tools/AgPrivacy.SpanFast
dotnet build SpanFast.csproj -c Release
python3 verify_kit.py
python3 stress.py
echo '"Запрос принял Иван Петров"' | dotnet bin/Release/net10.0/SpanFast.dll detect fast
```

The example returns `[[14,25]]` in UTF-16 code units, with the end excluded. Use `bench fast` for paced input or `batch fast` for unconstrained processing. Both accept one JSON string per line. The five frozen checkpoints are in [package](package/), with [SHA-256 hashes](weights.json).

## What changed

Fast v2 reuses token features across overlapping windows and stores short candidate lists inline. Larger buffers are pooled and cleared. The detector returned identical spans on 102,101 records, including training data. The Mixed output matched byte for byte on 26,319 control records. These checks measure consistency with the prior implementation. They do not establish accuracy on unseen production data.

On a single worker using 1,600 repeated synthetic logs, allocations fell from 315.7 to 160.5 bytes per record. At 1,000 records/s, median p99 for Find fell from 39.0 to 36.4 microseconds after 32,000 warm-up calls. This excludes JSON processing and I/O. See [warm runs](evidence/warm.json) and [long batches](evidence/long.json).

## Mixed mode limitations

Use only synthetic data with `mixed fast`. The demo uses a fixed demonstration key and expects one JSON object per line. It validates each output object before emission, up to 1 MiB per line including the newline and up to 64 levels deep. A nonzero exit means the output must be treated as unverified. Earlier rows may already have been written. Valid JSON can still contain personal data. This guard belongs to the experimental CLI only.
