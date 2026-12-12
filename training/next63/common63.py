"""Run a single offline .NET probe per batch and map UTF-16 offsets to Python indices."""
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parent
M = ROOT / 'models'
BASE = M / 'candidate.json'
PROBE = ROOT / 'probe/bin/Release/net10.0/Probe.dll'
LEAVES = {'leaf'}


def read(path):
    """Read a local model or a numeric report."""
    return json.loads(path.read_bytes())


def offsets(text, spans):
    """Reject boundaries that split a surrogate pair."""
    if len(text.encode('utf-16-le')) == len(text) * 2:
        return [tuple(span) for span in spans]
    positions = {0: 0}
    offset = 0
    for i, char in enumerate(text, 1):
        offset += 1 + int(ord(char) > 65535)
        positions[offset] = i
    return [(positions[a], positions[b]) for a, b in spans]


def probe(tag, records, mode='paired', package=BASE):
    """Run the same model for all records. Never retain decoded input files after the batch."""
    if not records:
        return []
    with TemporaryDirectory(prefix='next63-') as tmp:
        src, out = Path(tmp) / 'input', Path(tmp) / 'output'
        with src.open('w', encoding='utf-8') as stream:
            for text, leaf in records:
                print(json.dumps(dict(Text=text, Leaf=leaf)), file=stream)
        if package == M / 'next63.json':
            # The two configurations share all other parameters.
            weights = read(BASE)
            weights.update(read(package))
            package = Path(tmp) / 'combined.json'
            package.write_text(json.dumps(weights), encoding='utf-8')
        process = subprocess.run(['dotnet', PROBE, package, src, out, mode], capture_output=True)
        if process.returncode:
            raise RuntimeError(f'Native probe failed in {tag}, exit {process.returncode}')
        rows = [json.loads(line) for line in out.read_bytes().splitlines()]
        for (text, _), row in zip(records, rows, strict=True):
            row['spans'] = offsets(text, row['spans'])
        if sum(row['early'] for row in rows) != json.loads(process.stdout)['Bypass']:
            raise ValueError('Early gate count mismatch')
        return rows
