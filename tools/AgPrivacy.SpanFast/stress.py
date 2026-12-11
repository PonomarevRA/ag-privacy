"""Compare synthetic detector and Mixed outputs to the frozen Span-07 measurements."""
from hashlib import sha256
import json
from pathlib import Path
import random
import subprocess
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parent
BINARY = Path('bin/Release/net10.0/SpanFast.dll')
TRACE = '00112233445566778899aabbccddeeff'
SEED = 281211


def cases():
    """Cover both sides of stack/pool thresholds, UTF-16 offsets and overlapping candidates."""
    names = ['Иван Петров', 'Семён Ёлкин', 'Жан-Клод Дюпон', 'Петров-Сидоров И. О.',
             'Константин Петрович Иванов', 'Артём Иванов Олег Семёнов', 'иванов иван иванович',
             'Пак Сон Мин', 'Пономарев Р.A.', 'Павел Ивaнов', 'Ivan Petrov', 'Ponomarev R. A.',
             'Pavel Andreyevich Ivanov', 'John O’Connor', "Patrick O'Brien", 'Semen Ilyin',
             'Семён Лёвин', 'João D’Ávila', 'I\u0307van Petrov', 'Álex García', '𐐀𐐷 Ivan Petrov']
    yield 'empty', ''
    yield 'empty', '  \t'
    yield 'control', 'Запрос принял Иван Петров'
    yield 'control', '🚀 Клиент Иванов Иван Иванович подтвердил заявку.'
    yield 'control', 'status=ok; shard=7'
    for n in [1, 2, 3, 4, 7, 8, 9, 15, 16, 17, 31, 32, 33, 63, 64, 65, 127, 128, 129]:
        yield 'crowded', '; '.join(names[i % 7] for i in range(n))
        yield 'ties', ' | '.join(['Иван Петров'] * n)
        yield 'overlap', ' '.join(['Иван Петров Иванович Петров'] * n)
        yield 'buffer', 'x;' * n + ' ' + names[0]
    for n in [255, 256, 257, 511, 512, 513, 1023, 1024, 1025, 4095]:
        yield 'utf16_size', ('!' * (n - len(names[0]))) + names[0]
    for n in [1, 2, 15, 16, 127, 128, 255, 256]:
        yield 'word_length', 'И' + 'в' * (n - 1) + ' Петров'
        yield 'compound', '-'.join(['И' + 'в' * (n - 1)] * 3) + ' Петров'
    for n in [8191, 8192]:
        yield 'token_count', 'x;' * n
    for name in names:
        nested = json.dumps({'recipient': name, 'note': 'A "quoted" name'}, ensure_ascii=False)
        for depth in range(4):
            yield 'escaped', 'Payload=' + nested + ' completed.'
            nested = json.dumps({'response': nested}, ensure_ascii=depth % 2 == 0)
        yield 'query', 'GET /v1/log?member=' + name.replace(' ', '+') + '&state=ok'
        for gap in [' ', '  ', '\t', '\r\n', '\u00a0', '\u200b', '\u202f', '\u200d', '\u2011',
                    '-', ' / ', '...', '_', '⚙️', '\u0308', '﴾', '🚀', '\x00']:
            yield 'punctuation', '👤 ' + gap.join(name.split()) + ' — ok'
    rng = random.Random(SEED)
    boundaries = ['.', ' • ', '\t', '\n', '\x00', ': ', '  ', ' ', ' <> ', '→', '⭐', '\u0301', '≠']
    for _ in range(384):
        parts = rng.choices(names + ['Network Service', 'System Update', 'Попытка Входа', 'retry=2'],
                            k=rng.randint(1, 7))
        yield 'random', ''.join(rng.choice(boundaries) + part for part in parts)


def encode(rows, mode):
    """Alternate escaped/raw JSON strings while preserving the same decoded text."""
    lines = []
    for index, (_, message) in enumerate(rows):
        value = message if mode == 'detail' else {
            'trace.id': TRACE, 'ticker': 'MOCK', 'sequence': index, 'message': message}
        lines.append(json.dumps(value, ensure_ascii=bool(index % 2), separators=(',', ':')))
    return ('\n'.join(lines) + '\n').encode()


def invoke(root, mode, profile, wire, limit=False, fallback=False):
    """Capture all native output privately. Results never contain raw strings."""
    cmd = ['dotnet', str(root / BINARY), mode, profile, str(root / 'package')]
    with TemporaryDirectory() as tmp:
        p = subprocess.run(cmd, input=wire, capture_output=True, timeout=150, cwd=tmp)
    if limit:
        if p.returncode == 0 or b'InvalidOperationException: token-limit' not in p.stderr:
            raise ValueError('token_limit')
    elif fallback == 'guard':
        if p.returncode != 2 or p.stderr.strip() != b'Mixed output rejected.':
            raise ValueError('expected_guard_rejection')
    elif p.returncode != 0:
        raise ValueError(f'{mode}_{profile}_exit_{p.returncode}_after_{len(p.stdout.splitlines())}')
    return p.stdout


def validate(rows, mode, data):
    """Validate order, non-overlap, UTF-16 boundaries, metadata and deterministic replay."""
    lines = data.splitlines()
    if len(lines) != len(rows):
        raise ValueError('record_count')
    count = 0
    previous = {}
    for i, ((_, text), line) in enumerate(zip(rows, lines, strict=True)):
        record = json.loads(line)
        if mode == 'mixed':
            if (record.get('trace.id') != TRACE or record.get('sequence') != i or
                    record.get('ticker') != 'MOCK' or not isinstance(record.get('message'), str)):
                raise ValueError(f'metadata_{i}')
            count += int(record['message'] != text)
            continue
        if text in previous and previous[text] != line:
            raise ValueError(f'nondeterministic_{i}')
        previous[text] = line
        boundaries = {0}
        cursor = 0
        for char in text:
            cursor += 1 + (ord(char) > 65535)
            boundaries.add(cursor)
        end = 0
        for span in record:
            start = span['Start']
            if start < end or span['Length'] <= 0 or span['Type'] != 'PERSON':
                raise ValueError(f'overlap_{i}')
            end = start + span['Length']
            if start not in boundaries or end not in boundaries:
                raise ValueError(f'utf16_{i}')
            count += 1
        if i in (2, 3, 4):
            expected = {2: [(14, 11)], 3: [(10, 20)], 4: []}
            if [(hit['Start'], hit['Length']) for hit in record] != expected[i]:
                raise ValueError(f'fixture_{i}')
    if not count:
        raise ValueError('empty_output')
    return count


def check_guard(rows, expected):
    """Check the valid prefix and require zero output for each known torn JSON record."""
    wire = encode(rows, 'mixed')
    lines = wire[:-1].split(b'\n')
    failed = json.loads((ROOT / 'evidence/baseline-stress.json').read_text())['extended_mixed']['failures']
    indices = {item['index'] for item in failed}
    if len(indices) != expected['rejected_isolated']:
        raise ValueError('fallback_fixture')
    for profile in ['old', 'fast']:
        prefix = invoke(ROOT, 'mixed', profile, wire, fallback='guard')
        if sha256(prefix).hexdigest() != expected['prefix_sha256']:
            raise ValueError('invalid_prefix')
        for i in indices:
            if invoke(ROOT, 'mixed', profile, lines[i]+b'\n', fallback='guard'):
                raise ValueError('fallback_output')
        # A valid JSON stream can still trigger the library's conservative mask status.
        replay = b''.join(line+b'\n' for i, line in enumerate(lines) if i not in indices)
        filtered = invoke(ROOT, 'mixed', profile, replay, fallback='guard')
        if sha256(filtered).hexdigest() != expected['filtered_sha256']:
            raise ValueError('filtered_bytes')


def run():
    """Test both inference paths against fixed output hashes, including limits and replay."""
    expected = json.loads((ROOT / 'evidence/final-stress.json').read_text())
    rows = list(cases())
    rows.extend(('replay', text) for _, text in rows[:40][::-1])
    for mode in ['detail', 'mixed']:
        subset = rows if mode == 'detail' else [row for row in rows if len(row[1]) <= 240]
        wire = encode(subset, mode)
        for profile in ['old', 'fast']:
            data = invoke(ROOT, mode, profile, wire)
            validate(subset, mode, data)
            if sha256(data).hexdigest() != expected[mode]['sha256']:
                raise ValueError('changed_' + mode)
        print(mode, len(subset), 'PASS')
    check_guard(rows, expected['extended_mixed'])
    for case in ['Я' * 257, 'x;' * 8193]:
        invoke(ROOT, 'detail', 'fast', encode([('limit', case)], 'detail'), limit=True)
    print('JSONL guard and input limits PASS')


if __name__ == '__main__':
    run()
