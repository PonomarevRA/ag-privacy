"""Generate bounded PERSON candidates in original Unicode positions, without labels or name lists."""

from __future__ import annotations

import re
from bisect import bisect_left, bisect_right
from dataclasses import dataclass

# Bounded spaces support tokenized punctuation without joining separate lines.
_LETTER = r"[^\W\d_]"
_JOINER = r"[-‐‑'’]"
_SPACE = r"[ \t\u00a0\u202f]"
_TOKEN = re.compile(
    rf"(?<!\w)(?:{_LETTER}{_SPACE}{{0,4}}\.|"
    rf"{_LETTER}{{1,48}}(?:{_SPACE}{{0,4}}{_JOINER}{_SPACE}{{0,4}}{_LETTER}{{1,48}}){{0,2}}(?!\w))"
)
_GAP = re.compile(rf"{_SPACE}{{0,8}}(,?){_SPACE}{{0,8}}")
_SURNAME = re.compile(r"(?:[оеё]в|ин|ын|ск|цк|чук|енко|ян|дзе|швили|ич)(?:а|у|ым|ой|ых|ий|ая|ого|ому|ую)?$")
_PATRONYMIC = re.compile(r"(?:[оеё]вич|ичн|[оеё]вн)(?:а|у|ем|ой|ы|е)?$")


@dataclass(frozen=True)
class _Word:
    """Token offsets and structural properties reused by overlapping windows."""

    start: int
    end: int
    capital: bool
    dotted: bool
    features: dict[str, float]


def _word(match: re.Match, starts: list[int], ends: list[int]) -> _Word:
    """Describe capitalization, short affixes and overlap with any detector hit."""
    token = match.group()
    letters = ''.join(c for c in token if c.isalpha())
    lower = letters.lower()
    size = len(letters)
    dotted = token.endswith('.')
    # A hit overlaps this token if it started before the end and has not yet ended.
    overlap = bisect_left(starts, match.end()) > bisect_right(ends, match.start())
    flags = {
        'hit': overlap, 'initial': size == 1, 'dot': dotted,
        'compound': bool(re.search(_JOINER, token)), 'upper': letters.isupper(),
        'lower': letters.islower(), 'cyr': 'а' <= lower[0] <= 'я' or lower[0] == 'ё',
        'surname': bool(_SURNAME.search(lower)), 'patronymic': bool(_PATRONYMIC.search(lower)),
        'vowel_end': lower[-1] in 'аеёиоуыэюяaeiou',
    }
    features = {key: 1.0 for key, present in flags.items() if present}
    features['length'] = float(min(size, 16))
    if size >= 5:
        for n in (2, 3):
            features['prefix=' + lower[:n]] = 1.0
            features['suffix=' + lower[-n:]] = 1.0
    return _Word(match.start(), match.end(), letters[0].isupper(), dotted, features)


def _gap(text: str, left: _Word, right: _Word) -> str | None:
    """Return a comma or plain join. Reject other punctuation, long gaps and line breaks."""
    distance = right.start - left.end
    if distance > 17 or (distance == 0 and not left.dotted):
        return None
    match = _GAP.fullmatch(text, left.end, right.start)
    return match[1] if match else None


def _context(features: dict[str, float], side: str, context: str) -> None:
    """Encode the nearest non-space character by category, without its lexical value."""
    stripped = context.lstrip(' \t\u00a0\u202f')
    if not stripped or stripped[0] in '\r\n':
        category = 'edge'
    elif stripped[0].isupper():
        category = 'capital'
    elif stripped[0].islower():
        category = 'lower'
    elif stripped[0].isdigit():
        category = 'digit'
    elif stripped[0] in ',.:;':
        category = stripped[0]
    else:
        category = 'other'
    features[side + '=' + category] = 1.0


def _features(text: str, words: list[_Word], split: int, hits: set[tuple[int, int]]) -> dict[str, float]:
    """Describe a window and its neighbors. The split counts words before the comma."""
    start, end = words[0].start, words[-1].end
    features = {
        'comma': float(split != 0), 'left_words': float(split), 'words': float(len(words)),
        'exact_hit': float((start, end) in hits),
        'start': float(start == 0), 'end': float(end == len(text)),
        'whole': float(start == 0 and end == len(text)),
    }
    _context(features, 'before', text[max(0, start - 24):start][::-1])
    _context(features, 'after', text[end:end + 24])
    if split:
        separator = text[words[split - 1].end:words[split].start]
        features['padded_comma'] = float(separator[0] != ',')
        features['tight_comma'] = float(separator[-1] == ',')
    for index, word in enumerate(words):
        for key, value in word.features.items():
            features[f'w{index}.{key}'] = value
    return features


def proposals(text: str, hits: list[tuple[int, int]]) -> list[tuple[int, int, dict[str, float]]]:
    """Return all two/three-word windows with at most one comma, in start/end order.

    Input and output use half-open code point offsets. Existing detector hits are
    evidence only. A classifier must select among nested alternatives before merging.
    Each token starts at most two candidates, including both plain name orders.
    """
    exact = set(hits)
    starts = sorted(a for a, _ in exact)
    ends = sorted(b for _, b in exact)
    # Unicode word classes also include Roman numerals and superscripts.
    tokens = []
    for match in _TOKEN.finditer(text):
        if match[0][0].isalpha():
            tokens.append(_word(match, starts, ends))
    result = []
    for i, first in enumerate(tokens):
        if not first.capital:
            continue
        split = 0
        for j in range(i + 1, min(i + 3, len(tokens))):
            word = tokens[j]
            gap = _gap(text, tokens[j - 1], word)
            if gap is None or (gap and split):
                break
            if gap:
                split = j - i
            # A trailing lower-case component can complete a patronymic after a comma.
            if not word.capital and not (split == 1 and j == i + 2 and not word.dotted):
                break
            window = tokens[i:j + 1]
            if all(w.features.get('initial') for w in window):
                continue
            result.append((first.start, word.end, _features(text, window, split, exact)))
    return result
