# AG-RuFIFIO-Next 63b · Retain

[Русский](README.md) · [Frozen scores and weight hashes](baseline.json) · [Detailed results in Russian](RESULTS.md)

Retain is the default configuration for future **offline Next comparisons**. It keeps our 62.4 verifier and early acceptance threshold and adds new boundaries for surname-first names and a secondary AG-RuOrg filter. All runs locally without RuBERT. This preview returns PERSON spans only. The library defaults and the Fast v3 dialogue profile remain unchanged.

## Run from this directory

Use .NET 10 SDK and Python 3.10 or later. No third-party Python packages are needed for inference. Use synthetic data for smoke tests.

```sh
dotnet build probe/Probe.csproj -c Release --configfile ../../NuGet.Config
python3 -B -m unittest discover -v
python3 -B - <<'PY'
from cascade63b import ALL_MODEL, predict
records = [('Докладчик Синтетов, Имяр Сергеевич', False), ('Синтетов Имяр', True)]
print(predict(records))                   # Retain
print(predict(records, model=ALL_MODEL))  # Alternative verifier and threshold
PY
```

Pass a list of (decoded text, is_json_value) pairs. The output contains one list per input with half-open Unicode code point intervals. Run one batch at a time. This evaluation adapter writes decoded input into a temporary directory for the duration of a call. It does not parse a complete JSON document, run the full masking pipeline or provide a throughput guarantee.

## Scope of the evidence

On 960 synthetic names Retain fully covered 876 (91.25%), up from 848 with Next 62.4. It flagged 1,112 of 3,840 difficult negatives (28.96%), down from 1,156. Six negative rows were newly flagged. Exact span precision was 44.06%. The configuration was chosen after seeing this benchmark. The templates were reused with new names. A fresh independent evaluation is still needed.

Fast v3 at commit 336cced covered 533 names, including 317 of 320 isolated JSON values compared with 280 for Retain. Only Next received a JSON flag. In the 640 prose cases Fast v3 covered 216 and Retain covered 596. Dialogue memory and isolated surnames are outside this comparison. The raw corpus is excluded. File hashes in SHA256SUMS refer to the packaged files.
