"""Verify the frozen weights, dialogue isolation and independent-text behavior on synthetic data."""
from pathlib import Path
import hashlib
import json
import subprocess

def verify():
    """Run the same checks from a release package or a local Release build."""
    root = Path(__file__).resolve().parent
    target = root / 'bin/Release/net10.0'
    weights = json.loads((root / 'weights.json').read_text())
    for name, digest in weights.items():
        assert hashlib.sha256((root / 'package' / name).read_bytes()).hexdigest() == digest
    surname = (target / 'AG-RuSurname.bin').read_bytes()
    assert hashlib.sha256(surname).hexdigest() == 'f6ce5294fc9a09069f376056b8fe14ae8419f90e6b1fac333df5d9f6fac64f1c'
    cmd = ['dotnet', str(target / 'SpanFast.dll'), 'surname']
    turns = ['Сегодня звонил Иванов Илья Сергеевич.', 'Что хотел Иванов?', 'Перезвони Иванову завтра.']
    wire = json.dumps(turns) + '\n' + json.dumps(turns[-1:]) + '\n'
    results = subprocess.check_output(cmd + ['dialogue'], cwd=root, input=wire, text=True)
    assert list(map(json.loads, results.splitlines())) == [[[[15,36]],[[4,16]],[[10,17]]],[[]]]
    result = subprocess.check_output(cmd + ['text'], cwd=root, input=json.dumps(turns[-1]), text=True)
    assert json.loads(result) == [[10,17]]
    for invalid in ['[null]', '["unfinished"', '{}']:
        response = subprocess.run(cmd + ['dialogue'], cwd=root, input=invalid, text=True, capture_output=True)
        assert response.returncode == 2 and not response.stdout
    print('AG-RuSurname synthetic checks PASS')

if __name__ == '__main__':
    verify()
