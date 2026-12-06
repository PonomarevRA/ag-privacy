"""Replay a common synthetic fixture using the Python adapter."""

from pathlib import Path
from sys import argv, path
from time import perf_counter_ns, sleep

path.insert(0, str(Path(__file__).resolve().parents[2] / "adapters/python"))
from ag_privacy_models import Detector


def drive(detector, rows, records, rate):
    """Emit stable span intervals in parity mode, or nanosecond timing samples."""

    if records == 0:
        for row in rows:
            spans = detector.detect(row)
            print(",".join(f"{int(hit.kind)}:{hit.start}:{hit.end}" for hit in spans))
        return

    for index in range(1024):
        detector.detect(rows[index % len(rows)])
    samples = [None] * records
    found = 0
    started = perf_counter_ns()
    for index in range(records):
        due = started
        if rate:
            due += (index + 1) * 1_000_000_000 // rate
            delay = due - perf_counter_ns()
            if delay > 0:
                sleep(delay / 1_000_000_000)
        begin = perf_counter_ns()
        spans = detector.detect(rows[index % len(rows)])
        end = perf_counter_ns()
        found += len(spans)
        samples[index] = end - begin, end - due
    elapsed = perf_counter_ns() - started
    print(f"{elapsed}\t{found}")
    for service, arrival in samples:
        print(f"{service}\t{arrival}")


def main():
    """Load models once and keep setup outside the timed interval."""

    library, person, address, fixture, records, rate = argv[1:]
    rows = Path(fixture).read_text(encoding="utf-8").removesuffix("\n").split("\n")
    with Detector(library, person=None if person == "-" else person,
                  address=None if address == "-" else address) as detector:
        drive(detector, rows, int(records), int(rate))


if __name__ == "__main__":
    main()
