# Model binding benchmark

The workload consists of 640 synthetic log messages. All runs reuse one loaded
detector. Each run warms up for 1,024 calls. Saturation throughput is the median
of three runs of 12,000 records. The paced run schedules 3,000 records at
1,000/s. Tests use macOS ARM64 and one caller.

| Models | Runtime | Saturation records/s | Call p99 at 1,000/s, µs | Arrival-to-result p99, µs | Peak process RSS, MiB |
|---|---|---:|---:|---:|---:|
| Person | .NET managed | 31,688 | 77 | 1,273 | 60.5 |
| Person | Rust | 86,562 | 52 | 263 | 20.5 |
| Person | Go | 85,345 | 72 | 415 | 20.9 |
| Person | Python | 75,162 | 86 | 316 | 31.6 |
| Address | .NET managed | 35,368 | 69 | 1,269 | 50.8 |
| Address | Rust | 103,449 | 70 | 425 | 16.0 |
| Address | Go | 97,906 | 76 | 538 | 16.4 |
| Address | Python | 90,311 | 65 | 279 | 27.0 |
| Person and address | .NET managed | 20,023 | 130 | 1,285 | 63.4 |
| Person and address | Rust | 45,941 | 117 | 427 | 21.5 |
| Person and address | Go | 40,131 | 134 | 593 | 22.0 |
| Person and address | Python | 37,405 | 102 | 306 | 32.7 |

The three adapters invoke the same NativeAOT image. The .NET column uses a JIT
process and constructs an equivalent managed result, so the difference also
reflects runtime compilation and representation. Arrival-to-result latency
includes the operating system's wake-up time. These measurements cover the
model calls and typed results. HTTP, disk, structured masking and gateway
queuing are outside the workload. The peak RSS is for the full worker process.

## Correctness checks

Rust, Go and Python produced byte-identical interval output to the managed
reference on all 646 cases in each of the three configurations. Tests cover
UTF-8 byte offsets with Cyrillic, astral characters and combining marks,
embedded NUL, empty text, output growth above 16 hits, missing or malformed
weights, malformed UTF-8, a model token-limit error and concurrent reads.
The existing 350 Core tests passed.

[Instructions to build and reproduce](../../docs/model-bindings.md) · [Metrics and input hashes](results/osx-arm64.json)
