# Quality baselines for ag-privacy

| Profile | MultiNERD RU full / exact out of 969 | NEREL RU full / exact out of 638 | Scanpatch Cyrillic full / exact out of 1,298 |
| --- | ---: | ---: | ---: |
| Bundled .NET AG-RuFIFIO v2.0.0 | 406 / 367 | 378 / 280 | 1,193 / 1,082 |
| Experimental Python cascade, run 18 cycle 08 | 893 / 783 | 613 / 597 | 854 / 852 |
| RuLegalNER plus logs cascade candidate, cycle 04 | 893 / 783 | 613 / 597 | 876 / 874 |

The .NET CLI uses the bundled profile for mixed and structured PERSON recognition. Its model SHA-256 is `1198c79b828b00c5fa6685ee0090f6f6fcaaf7225aecab961cbf5c0cf07114de`. The Python control uses a frozen RuBERT News ONNX encoder, contextual ranking and a final span recovery layer. The recovery checkpoint SHA-256 is `44380ddc0e0bba99cf1ee8377e3d78b6ca4d0901f1f165e854d7733d1e88502a`, with extension and opening cutoffs 0.98 and 0.94. These are separate reference profiles. [Released model](fi-fio-model-v2.en.md) · [Earlier MultiNERD evaluation](multinerd-ru-evaluation.en.md)

## Training and evaluation

The local RuLegalNER training CSV supplied 73,734 documents. Its automatic Individual annotations mark roles as well as people. We used short legal windows to create synthetic FI/FIO and initials. Sanitized Red Mad Robot training contexts and Loghub OpenStack templates supplied log frames. Each of the ten rounds added 180 positives and 420 controls with the same surrounding text. We chose ordinary words with similar beginnings, endings or vowel sequences. The encoder remained frozen. The additional ranker started with the earlier recovery coefficients and learned on accumulated synthetic examples and fixed replay.

We measured each round on development data and froze the selected checkpoint and cutoffs before evaluating the external cohorts. A full mask covers every non-whitespace character of an annotated name. Exact requires an equal interval. We also count newly masked negative rows, disjoint intervals, newly masked characters outside a name, and losses relative to the same baseline. The public table only counts annotated multiword names. The all-PERSON MultiNERD RU cohort has 1,095 annotations, including 126 outside this slice.

Cycle 04 improved the fresh legal slice from 66 to 72 complete masks out of 114 and fresh logs from 65 to 70 out of 117. It added three disjoint intervals on Scanpatch and two on fresh logs. The earlier Python profile remains the research baseline. The bundled v2.0.0 weights remain the .NET baseline. [RuLegalNER](https://github.com/zeino8/RuLegalNER) · [MultiNERD](https://huggingface.co/datasets/Babelscape/multinerd) · [NEREL](https://github.com/nerel-ds/NEREL) · [Scanpatch](https://huggingface.co/datasets/scanpatch/pii-ner-corpus-synthetic-controlled)

## Runtime regression checks

The maintenance release optimizes nested JSON scratch space, regex enumeration, field lookup, HMAC framing, BIO features and streamed writes. Its tests pin the bundled model hash and exercise the stack and pooled HMAC buffers against fixed UTF-8 vectors.

```sh
dotnet test tests/AgPrivacy.Tests/AgPrivacy.Tests.csproj -c Release
dotnet test tests/AgPrivacy.Onnx.Tests/AgPrivacy.Onnx.Tests.csproj -c Release
node --test tests/javascript/webnn-person.test.mjs
```
