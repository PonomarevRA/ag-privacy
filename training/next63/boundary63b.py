"""Refine Next 62 intervals using local shape, short affixes and protected raw spans."""

from __future__ import annotations

import json
import re
from collections import Counter
from functools import lru_cache
from pathlib import Path

ROOT = Path(__file__).resolve().parent
MODEL = ROOT / 'models/boundary63b.json'
SPAN = tuple[int, int]
ITEM = tuple[int, int, dict, float]
_WORD = re.compile(r'[^\W\d_]+')
_PATRONYMIC = re.compile(r'(?:ич|ична|инична|[оеё]вна)$', re.I)


def _affixes(first: str, second: str) -> list[str]:
    """Collect affixes without ever storing a complete word."""
    parts = []
    for index, word in enumerate((first.lower(), second.lower())):
        if len(word) >= 4:
            parts.extend((f'{index}s{word[-2:]}', f'{index}p{word[:2]}'))
        if len(word) >= 6:
            parts.append(f'{index}S{word[-3:]}')
    return parts


# Exact training wrappers from holdout62.py, used only while fitting the table.
_WRAPPERS = (
    'В карточке указано: {}.', 'Архивариус внёс «{}».', 'Результат поиска — {}.',
    'Сверьте запись [{}] с оригиналом.', 'Выбрано: {} (архив).',
    'Строка 17 | {} | принято', 'Сохранено значение «{}» в списке.',
    'Было найдено: {}; источник подтверждён.', 'Выписка за май. Запись: {}',
    'Справочник содержит «{}».', '📌 Отметка: {} — проверить.', 'Изменено поле: "{}".',
)


def _extract(text: str) -> tuple[SPAN, tuple[str, str]]:
    """Remove a known wrapper from either class without inspecting the label."""
    for template in _WRAPPERS:
        prefix, suffix = template.split('{}')
        if text.startswith(prefix) and text.endswith(suffix):
            start, end = len(prefix), len(text) - len(suffix)
            words = _WORD.findall(text[start:end])
            if len(words) < 2:
                raise ValueError('Expected at least two words inside a training wrapper')
            return (start, end), (words[0], words[1])
    raise ValueError('Unknown training wrapper')


def _training_pairs(rows: list[dict]) -> list[tuple[tuple[str, str], bool]]:
    """Check all positive boundaries independently after extracting the value."""
    pairs = []
    for row in rows:
        span, pair = _extract(row['text'])
        if row['gold'] and row['gold'] != [list(span)]:
            raise ValueError('Training span disagrees with the wrapper')
        pairs.append((pair, bool(row['gold'])))
    return pairs


def _fit(pairs: list[tuple[tuple[str, str], bool]]) -> dict:
    """Estimate signed affix counts on the two synthetic context panels only."""
    counts = Counter()
    seen = Counter()
    for pair, positive in pairs:
        for token in _affixes(*pair):
            counts[token] += 4 if positive else -1
            seen[token] += 1
    # Ignore rare affixes. A frequent suffix cannot overrule every other clue.
    return {k: round(n / (seen[k] + 8), 4) for k, n in counts.items() if seen[k] >= 3}


@lru_cache(maxsize=1)
def _load() -> dict:
    """Use a frozen, numeric affix table for inference."""
    return json.loads(MODEL.read_text())['affixes']


def _heading(text: str, a: int, b: int) -> bool:
    """Recognize isolated list entries without consuming a greeting or sentence prefix."""
    if a > 24 or len(text) - b > 24:
        return False
    return not text[b:].strip() and not text[:a].strip(' \t*•–—-#')


# Contextual roles and greetings can precede a complete name in a message.
# They only veto left expansion of an existing hit, never an original detection.
_MARKERS = frozenset("""
    уважаемый уважаемая добрый доброго дорогой дорогая привет здравствуйте добрыйдень
    господин госпожа абонент клиент клиентка заявитель сотрудник сотрудница ответственный
    исполнитель руководитель работник менеджер директор доктор врач контакт гражданин
    гражданка пользователь отправитель получатель автор заказчик оператор участник адресат
    курьер пассажир представитель имя фио фамилия спасибо пожалуйста
""".split())


def _role_prefix(text: str, a: int, b: int) -> bool:
    """Check only the additional word before an existing hit, excluding the name."""
    words = _WORD.findall(text[a:b])
    return len(words) == 1 and words[0].casefold() in _MARKERS


def _can_extend(text: str, a: int, b: int, f: dict) -> bool:
    """Require evidence for attaching a surname to an already complete two-word span."""
    words = _WORD.findall(text[a:b])
    if len(words) < 3:
        return False
    if _PATRONYMIC.search(words[-1]):
        # A given name and patronymic also follow greetings and job titles.
        # Evidence must support the word on the left before attaching it.
        if f.get('w0.surname'):
            return True
        votes = max(f.get('straight_votes', 0), f.get('reverse_votes', 0))
        return _heading(text, a, b) and votes >= 2
    if f.get('w2.initial'):
        return True
    if f.get('comma') and _heading(text, a, b):
        return bool(f.get('reverse_hit') and (f.get('w0.surname') or not f.get('w2.surname')))
    return bool(f.get('w0.surname') and f.get('reverse_hit') and not f.get('w2.surname'))


def _recover(text: str, item: ITEM) -> int:
    """Prioritize a full title, then a morphological triple or an affix-supported pair."""
    a, b, f, score = item
    if not f.get('w0.cyr') or not f.get('w1.cyr') or f.get('w0.upper') or f.get('w1.upper'):
        return 0
    if f.get('w2.lower') or f.get('w2.upper'):
        return 0
    words = _WORD.findall(text[a:b])
    if f['comma'] and _heading(text, a, b):
        votes = max(f.get('straight_votes', 0), f.get('reverse_votes', 0))
        if votes >= 2 and score >= -1:
            return 4
    if len(words) == 3 and f['words'] == 3 and _PATRONYMIC.search(words[-1]):
        if f['comma'] or f.get('reverse_hit') or f.get('w0.surname'):
            return 3
    if len(words) != 2 or f['words'] != 2 or len(words[0]) < 5:
        return 0
    weight = sum(_load().get(k, 0.) for k in _affixes(*words))
    if weight >= 9.0 and (f['comma'] or f.get('w0.surname') or score > -1):
        return 2
    return 0


def refine(text: str, raw: list[SPAN], base: list[SPAN], items: list[ITEM]) -> list[SPAN]:
    """Apply local changes in half-open code point offsets. Never join separate raw hits."""
    result = []
    ends = {}
    for x, y in raw:
        if len(_WORD.findall(text[x:y])) >= 2:
            ends.setdefault(y, []).append((x, y))
    for a, b in base:
        protected = [(x, y) for x, y in ends.get(b, []) if a < x]
        # Keep a previously accepted surname, even with an unfamiliar ending.
        if protected and any(_role_prefix(text, a, x) for x, _ in protected):
            result.extend(protected)
        else:
            result.append((a, b))
    # A shorter proposal must not override a full supported heading.
    choices = []
    for item in items:
        a, b, f, score = item
        priority = _recover(text, item)
        if priority:
            choices.append((priority, b - a, score, a, b, f))
    accepted = []
    for _, _, _, a, b, f in sorted(choices, reverse=True, key=lambda x: x[:5]):
        if any(x < b and y > a for x, y in accepted):
            continue
        overlaps = [(x, y) for x, y in result if x < b and y > a]
        if len(overlaps) > 1:
            continue
        if overlaps:
            x, y = overlaps[0]
            if x < a or y > b or (x == a and y == b):
                continue
            if a < x and len(_WORD.findall(text[x:y])) >= 2:
                if _role_prefix(text, a, x) or not _can_extend(text, a, b, f):
                    continue
            result.remove((x, y))
        accepted.append((a, b))
        result.append((a, b))
    return sorted(set(result))
