"""Check model parity and benchmark the three in-process language bindings."""

from argparse import ArgumentParser
from concurrent.futures import ThreadPoolExecutor
from ctypes import byref, c_size_t, c_uint64
from hashlib import sha256
import json
from pathlib import Path
import platform
import re
import statistics
import subprocess
import sys

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(ROOT / "adapters/python"))
from ag_privacy_models import Detector, ModelError, _NativeSpan, _load

MODES = ("person", "address", "both")


def checksum(payload):
    """Identify the exact fixtures, native library and weight files."""
    return sha256(payload).hexdigest()


def fixtures(work):
    """Create a benchmark workload and separate Unicode and spill-buffer parity cases."""
    names = ("Фёдор Яросветов", "Алина Тихосветова", "Никита Громович",
             "Ольга Ветроводина", "Мирон Полянский", "А. Н. Доброречин")
    streets = ("Берестовая", "Звонкая", "Сумеречная", "Сосновая", "Медовая", "Ясная")
    rows = []
    for ordinal in range(640):
        name = names[ordinal % len(names)]
        street = streets[(ordinal // 8) % len(streets)]
        address = f"г. Лазоревск, ул. {street}, д. {3 + ordinal % 71}, кв. {2 + ordinal % 13}"
        cases = (
            f"Заявку проверил {name}, статус ожидает проверки.",
            f"ℹ️ Адрес доставки {address}; код результата OK.",
            f"Клиент: {name}; адрес: {address}; статус OK.",
            f"queue replay finished; packet {ordinal} ready; state healthy",
            f"💠 После повторной сверки записали ФИО: {name}.",
            f"Trace processed stage {ordinal}; additional metadata unchanged.",
            f"Уведомление отправлено по адресу: {address}.",
            f"🎛 Клиент: {name}; адрес доставки: {address}; seq {ordinal}.",
        )
        rows.append(cases[ordinal % len(cases)])
    unicode_rows = [
        "", "💠 ФИО: Фёдор Яросветов; статус OK.", "🚪 Кириллица e\u0301 и латиница",
        "a\0💠 Клиент: Фёдор Яросветов; статус OK.",
        "ok " * 200 + " 🛰️ Адрес: г. Лазоревск, ул. Ясная, д. 9, кв. 4.",
        " | ".join(f"Адрес: г. Лазоревск, ул. Берестовая, д. {number}, кв. 1."
                   for number in range(2, 54)),
    ]
    normal = work / "records.txt"
    parity = work / "parity.txt"
    normal.write_bytes(("\n".join(rows) + "\n").encode())
    parity.write_bytes(("\n".join(rows + unicode_rows) + "\n").encode())
    return normal, parity, len(rows)


def model_paths(args, mode):
    """Keep a disabled model entirely out of the corresponding inference session."""
    return [str(args.person) if mode != "address" else "-",
            str(args.address) if mode != "person" else "-"]


def validate_intervals(payload, input_file, mode):
    """Check order, enabled classes and scalar-aligned byte boundaries."""
    output = payload.decode("ascii").removesuffix("\n").split("\n")
    source = input_file.read_bytes().removesuffix(b"\n").split(b"\n")
    counts = {"person": 0, "address": 0, "over_inline_capacity": 0, "rows": len(source)}
    expected = {"person": {1}, "address": {2}, "both": {1, 2}}[mode]
    for row, result in zip(source, output, strict=True):
        last = 0
        entries = result.split(",") if result else []
        counts["over_inline_capacity"] += len(entries) > 16
        for hit in entries:
            kind, start, end = map(int, hit.split(":"))
            if not 0 <= start < end <= len(row) or kind not in expected or kind < last:
                raise ValueError("Bad boundary, order or category")
            row[start:end].decode("utf-8", errors="strict")
            counts["person" if kind == 1 else "address"] += 1
            last = kind
    if any(counts["person" if kind == 1 else "address"] == 0 for kind in expected):
        raise ValueError("An expected model produced zero intervals")
    if mode == "both" and not counts["over_inline_capacity"]:
        raise ValueError("The parity fixture failed to exercise response resizing")
    return counts


def measure(command, payload, records, rate):
    """Measure service latency, pace-relative latency, throughput and peak RSS."""
    clock = ["/usr/bin/time", "-l"] if platform.system() == "Darwin" else ["/usr/bin/time", "-f", "%M"]
    run = subprocess.run(clock + command + payload + [str(records), str(rate)], check=True,
                         capture_output=True, text=True, timeout=max(90, records))
    lines = run.stdout.splitlines()
    elapsed, checksum_count = map(int, lines[0].split("\t"))
    samples = [tuple(map(int, line.split("\t"))) for line in lines[1:]]
    if len(samples) != records or any(service < 0 or arrival < 0 for service, arrival in samples):
        raise ValueError("Invalid performance samples")
    if platform.system() == "Darwin":
        match = re.search(r"(\d+)\s+maximum resident set size", run.stderr)
        rss = int(match.group(1))
    else:
        rss = int(run.stderr.splitlines()[-1]) * 1024
    service, arrival = zip(*samples, strict=True)
    percentiles = {str(p): sorted(service)[(records * p + 99) // 100 - 1] for p in (50, 95, 99)}
    return {"records": records, "spans": checksum_count, "rps": records * 1e9 / elapsed,
            "service_ns": percentiles, "arrival_p99_ns": sorted(arrival)[(records * 99 + 99) // 100 - 1],
            "peak_rss_bytes": rss}


def native_errors(args):
    """Verify malformed input, bad models, idempotent close and caller-buffer semantics."""
    api = _load(args.library.resolve())
    handle, count = c_uint64(), c_size_t(999)
    valid = args.address.read_bytes()
    result = api.ag_model_open(b"", 0, b"bad", 3, byref(handle))
    assert result == -2 and handle.value == 0
    assert api.ag_model_open(b"", 0, b"", 0, byref(handle)) == -1
    assert api.ag_model_open(b"", 0, valid, len(valid), byref(handle)) == 0
    try:
        target = "💠 Адрес доставки: г. Лазоревск, ул. Ясная, д. 9, кв. 4.".encode()
        assert api.ag_model_detect(handle.value, b"\xff", 1, None, 0, byref(count)) == -1
        assert count.value == 0
        assert api.ag_model_detect(handle.value, b"", 0, None, 0, byref(count)) == 0
        oversized = b"x" * (262144 + 1)
        assert api.ag_model_detect(handle.value, oversized, len(oversized), None, 0, byref(count)) == -1
        assert api.ag_model_detect(handle.value, target, len(target), None, 0, byref(count)) == 1
        storage = (_NativeSpan * count.value)()
        assert api.ag_model_detect(handle.value, target, len(target), storage, len(storage), byref(count)) == 0
        assert storage[0].kind == 2
        target[storage[0].start:storage[0].end].decode("utf-8", errors="strict")
    finally:
        api.ag_model_close(handle.value)
        api.ag_model_close(handle.value)
    assert api.ag_model_detect(handle.value, b"", 0, None, 0, byref(count)) == -3
    long_token = "x" * 257
    with Detector(args.library, person=args.person) as person_only:
        try:
            person_only.detect(long_token)
        except ModelError as error:
            assert error.status == -4
        else:
            raise AssertionError("Model token limit was ignored")
    empty = args.output / "empty-model.bin"
    empty.touch()
    try:
        Detector(args.library, person=empty, address=args.address)
    except ModelError as error:
        assert error.status == -2
    else:
        raise AssertionError("An empty explicit model was treated as disabled")
    with Detector(args.library, address=args.address) as model:
        baseline = model.detect("Адрес: г. Лазоревск, ул. Ясная, д. 9, кв. 4.")
        with ThreadPoolExecutor(max_workers=4) as workers:
            responses = workers.map(model.detect, ["Адрес: г. Лазоревск, ул. Ясная, д. 9, кв. 4."] * 80)
            assert all(answer == baseline for answer in responses)
    try:
        model.detect("")
    except ModelError as error:
        assert error.status == -3
    else:
        raise AssertionError("A closed detector still accepted input")


def run(args):
    """Run byte parity before benchmarks and record only aggregate timing evidence."""
    args.output.mkdir(parents=True, exist_ok=True)
    normal, parity, rows = fixtures(args.output)
    native_errors(args)
    runners = {"managed": ["dotnet", str(args.managed)], "rust": [str(args.rust)],
               "go": [str(args.go)], "python": [sys.executable, "-B", str(HERE / "python_worker.py")]}
    report = {"platform": platform.platform(), "machine": platform.machine(), "warmup_per_run": 1024,
              "fixture_records": rows, "fixture_bytes": normal.stat().st_size,
              "hashes": {k: checksum(v.read_bytes()) for k, v in
                         (("person", args.person), ("address", args.address), ("native", args.library),
                          ("fixture", normal), ("parity_fixture", parity))},
              "parity": {}, "benchmarks": {}}
    for mode in MODES:
        payload = [str(args.library), *model_paths(args, mode), str(parity), "0", "0"]
        outputs = {name: subprocess.check_output(command + payload, timeout=60)
                   for name, command in runners.items()}
        reference = outputs["managed"]
        if any(output != reference for output in outputs.values()):
            raise ValueError(f"Native binding output differs for {mode}")
        counts = validate_intervals(reference, parity, mode)
        report["parity"][mode] = {**counts, "sha256": checksum(reference)}
        print("parity", mode, counts, flush=True)

    if args.smoke_only:
        return report
    for mode in MODES:
        metrics = {}
        for language, command in runners.items():
            payload = [str(args.library), *model_paths(args, mode), str(normal)]
            saturation = [measure(command, payload, args.records, 0) for _ in range(args.repeats)]
            pace = measure(command, payload, args.paced_records, 1000)
            metrics[language] = {"saturation": saturation, "fixed_1000": pace,
                                 "median_rps": statistics.median(run["rps"] for run in saturation)}
            print(mode, language, round(metrics[language]["median_rps"]),
                  pace["service_ns"]["99"], pace["arrival_p99_ns"], flush=True)
        for phase in ("fixed_1000", "saturation"):
            counts = [run["spans"] for item in metrics.values()
                      for run in (item[phase] if isinstance(item[phase], list) else [item[phase]])]
            if len(set(counts)) != 1:
                raise ValueError("Workload differed across languages in this mode")
        report["benchmarks"][mode] = metrics
    return report


def main():
    """Require explicit binary and model paths for reproducible runs."""
    cli = ArgumentParser(description=__doc__)
    for name in ("library", "person", "address", "managed", "rust", "go", "output"):
        cli.add_argument("--" + name, required=True, type=lambda text: Path(text).resolve())
    cli.add_argument("--records", type=int, default=12000)
    cli.add_argument("--paced-records", type=int, default=3000)
    cli.add_argument("--repeats", type=int, default=3)
    cli.add_argument("--smoke-only", action="store_true")
    args = cli.parse_args()
    if min(args.records, args.paced_records, args.repeats) <= 0:
        cli.error("records, paced records and repeats must be positive")
    report = run(args)
    destination = args.output / ("parity.json" if args.smoke_only else "metrics.json")
    destination.write_text(json.dumps(report, indent=2) + "\n")


if __name__ == "__main__":
    main()
