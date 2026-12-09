# AG-RuFIFIO on MultiNERD RU

This evaluation compares the round 10 research checkpoint with a candidate fine-tuned from it. [FI/FIO v2.0.0](fi-fio-model-v2.en.md) is the default model.

| Dataset | Full masks | Exact boundaries | Rows with false PERSON masks |
| --- | ---: | ---: | ---: |
| MultiNERD RU, 3,000 rows | 535 → 529 of 1,144 | 487 → 484 | 234 → 230 of 2,000 |
| MultiNERD RU, separate 2,500 rows | 430 → 424 of 915 | 397 → 391 | 214 → 210 of 1,687 |
| Scanpatch, three-part Cyrillic names | 1,197 → 1,197 of 1,298 | 1,084 → 1,085 | 117 → 117 of 900 |

MultiNERD coverage counts person names with two or more components. A false row contains a PERSON mask and no annotated PERSON span. Scanpatch false rows are counted across the entire slice. On the fresh MultiNERD split five false rows were cleared and one appeared. On Scanpatch one false row was cleared and one appeared.

The candidate was fine-tuned with 4,800 synthetic rows at a 30/70 positive-to-negative ratio and replay of 87,900 earlier rows. Checkpoint selection used separate development data. The candidate cleared three of the eight original errors, all involving organizations. It did not meet the model replacement criteria.

On fresh MultiNERD, 456 of the round 10 checkpoint's 485 incomplete masks did not overlap the name, including 404 two-token names. Of the 29 partial masks, 24 missed the right boundary. The next experiment should measure proposal coverage before ranking and compare synthetic templates with pairs based on natural news and encyclopedic prose.

[MultiNERD](https://aclanthology.org/2022.findings-naacl.60/) · [Scanpatch](https://huggingface.co/datasets/scanpatch/pii-ner-corpus-synthetic-controlled)
