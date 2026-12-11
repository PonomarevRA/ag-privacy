# AG-RuSurname · 2026-12-11

[Русский](ru-surname.md) · [English](ru-surname.en.md)

Полное скрытие / точные границы. В профиль AG входят Fast v3 protected и AG-RuSurname. После ФИО все 432 фамилии скрыты, но в 223 случаях маска задела соседний текст. На новостях точнее всего отработала Natasha.

Full coverage / exact span counts. A fully covered mention can include extra words. AG uses anchored dialogue memory and combined independent-text detection. Only the final turn is scored. Other systems received the conversation up to that turn, separated by newlines.

| Panel | Targets | AG | Natasha / Slovnet | RuBERT News INT8 | pymorphy2 |
|---|---:|---:|---:|---:|---:|
| Repeat after full name | 432 | 432 / 209 | 424 / 328 | 367 / 207 | 375 / 375 |
| Repeat after surname and first name | 72 | 70 / 70 | 68 / 68 | 60 / 28 | 62 / 62 |
| Synthetic singletons | 3,888 | 2,741 / 1,668 | 1,379 / 1,241 | 1,177 / 844 | 3,366 / 3,366 |
| Held-out synthetic | 1,150 | 700 / 509 | 630 / 572 | 571 / 513 | 1,076 / 1,076 |
| FactRuEval single surnames | 541 | 235 / 49 | 495 / 483 | 453 / 434 | 400 / 398 |

Ложные строки / Rows with any PERSON detection on negative controls

| Panel | Rows | AG | Natasha | RuBERT | pymorphy2 |
|---|---:|---:|---:|---:|---:|
| Non-person object after a full name | 216 | 80 | 81 | 123 | 186 |
| Synthetic controls | 290 | 15 | 10 | 27 | 12 |
| Held-out negatives | 4,600 | 561 | 1,017 | 1,368 | 1,029 |
| FactRuEval without PERSON | 410 | 67 | 8 | 31 | 10 |

Данные использовались для регрессионной проверки. Повторы строились из 72 наборов словоформ. Части синтетики и морфологическому ориентиру служил источником один словарь OpenCorpora. На внешнем наборе расхождения с разметкой не проверялись вручную. Исходные реплики и корпуса в комплект не входят.

The comparison used 11,450 records and conversations per variant, including additional controls. Two passes reproduced the interval hashes. Panels reuse templates and have been inspected before. OpenCorpora supplied part of the synthetic data as well as the pymorphy2 control, which uses only the top analysis tagged Surn. Negative counts on the external set are disagreements with annotations. No manual adjudication was performed. These figures do not measure throughput or end-to-end redaction safety.

[FactRuEval](https://github.com/dialogue-evaluation/factRuEval-2016) · [Natasha](https://github.com/natasha/natasha) · [RuBERT News ONNX](https://huggingface.co/onnx-community/ner-rubert-tiny-news-ONNX/tree/930eccc0b433dae84126a5837e9a169f0a4639e3) · [OpenCorpora](https://opencorpora.org/)
