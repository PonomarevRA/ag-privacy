# AG-RuFIFIO and AG-RuAddr bindings

The Rust, Go and Python adapters run both detectors in process through the same
versioned C ABI. Load the person model, the address model or both at startup. One
model session can be reused across threads. In Go and Python, a request racing a
close can receive a closed-handle error. Rust drops the handle when its detector
goes out of scope. The NativeAOT image remains loaded for the process lifetime.
[Microsoft NativeAOT library documentation](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/libraries)

## Build the shared library

Run from the repository root with the .NET 10 SDK and its platform linker.

```sh
dotnet publish src/AgPrivacy.Native -c Release -r osx-arm64 -o artifacts/model-native
```

The result on macOS is `artifacts/model-native/AgPrivacy.Native.dylib`. For Linux,
set the release identifier to match the host, for example `linux-x64` or
`linux-arm64`, and use the resulting `AgPrivacy.Native.so`. The application and
library must share an architecture. The full acceptance run used macOS ARM64.

- AG-RuFIFIO uses `models/person-fi-fio-v2.bin` from the v2.0.0 release.
- AG-RuAddr uses `models/AG-RuAddr.bin` in the AGRADDR1 format. Its SHA-256 is
  `1a80863f721326e1a3f48c43c2d1a8e4048b4fd1681142002d6b0d3783a091ad`.
  Other compatible AGRADDR1 weights can be loaded explicitly.

Examples use paths relative to the repository and a sample input supplied by
the caller. Use absolute library and weight paths when the working directory
varies.

## Choose which model to load

Create one detector for the mode your application needs.

| Mode | Person weights | Address weights | Returned classes |
|---|---|---|---|
| AG-RuFIFIO only | `models/person-fi-fio-v2.bin` | Omit | `PERSON` |
| AG-RuAddr only | Omit | `models/AG-RuAddr.bin` | `ADDRESS` |
| Both models | `models/person-fi-fio-v2.bin` | `models/AG-RuAddr.bin` | `PERSON`, `ADDRESS` |

Use the appropriate call from the table below after the language-specific setup.
`fio` and `addr` refer to the two files above. `library` is the compiled NativeAOT
library. In Rust, both weight paths are `&Path`. In Go, they are strings.

| Adapter | AG-RuFIFIO only | AG-RuAddr only | Both models |
|---|---|---|---|
| Rust | `runtime.open_files(Some(fio), None)?` | `runtime.open_files(None, Some(addr))?` | `runtime.open_files(Some(fio), Some(addr))?` |
| Go | `runtime.OpenFiles(fio, "")` | `runtime.OpenFiles("", addr)` | `runtime.OpenFiles(fio, addr)` |
| Python | `Detector(library, person=fio)` | `Detector(library, address=addr)` | `Detector(library, person=fio, address=addr)` |

A detector requires at least one model. This setting applies to the in-process
model adapters. The CLI has its own masking configuration.

## Rust

Add the crate as a path dependency in the host application's `Cargo.toml`.

```toml
[dependencies]
ag-privacy-models = { path = "/path/to/ag-privacy/adapters/rust" }
```

```rust
use ag_privacy_models::{Runtime, Span};
use std::path::Path;

fn detect(message: &str) -> Result<Vec<Span>, Box<dyn std::error::Error>> {
    let runtime = Runtime::load("artifacts/model-native/AgPrivacy.Native.dylib")?;
    let detector = runtime.open_files(
        Some(Path::new("models/person-fi-fio-v2.bin")),
        Some(Path::new("models/AG-RuAddr.bin")),
    )?;
    Ok(detector.detect(message)?)
}
```

In a service, retain the runtime and model for the lifetime of the worker. Use
`None` to omit a model. The crate uses the Rust standard library and POSIX
dynamic loading on macOS and Linux.

## Go

Use Go 1.20 or later with cgo and a C compiler. For an integration against a
local checkout, point the host application's module to that checkout.

```sh
go mod edit -require=github.com/PonomarevRA/ag-privacy@v0.0.0
go mod edit -replace=github.com/PonomarevRA/ag-privacy=/path/to/ag-privacy
```

```go
import models "github.com/PonomarevRA/ag-privacy/adapters/go"

func detect(message string) ([]models.Span, error) {
    runtime, err := models.Load("artifacts/model-native/AgPrivacy.Native.dylib")
    if err != nil {
        return nil, err
    }
    detector, err := runtime.OpenFiles("models/person-fi-fio-v2.bin", "models/AG-RuAddr.bin")
    if err != nil {
        return nil, err
    }
    defer detector.Close()
    return detector.Detect(message)
}
```

Reuse the loaded detector for multiple calls. An empty file path omits that
model. The Go adapter targets macOS and Linux.

## Python

```sh
python -m pip install ./adapters/python
```

```python
from ag_privacy_models import Detector

with Detector(
    "artifacts/model-native/AgPrivacy.Native.dylib",
    person="models/person-fi-fio-v2.bin",
    address="models/AG-RuAddr.bin",
) as detector:
    spans = detector.detect(message)
```

Python 3.10 or later uses standard-library `ctypes` at runtime. Omit a keyword
argument for the detector you do not need. In Python, apply offsets to
`message.encode("utf-8")`. In Rust and Go, use the UTF-8 byte ranges directly.

## Result contract

Each match has the entity class `PERSON` or `ADDRESS` and a half-open interval
`[start, end)` in UTF-8 bytes. The input can contain embedded NUL bytes. The
result contains intervals only. Each detector keeps its own hypothesis, so
intervals from different classes can overlap. Use the existing masking pipeline
for structured-field policy, span conflict resolution and pseudonymization.

The ABI accepts one UTF-8 message up to 262,144 bytes. The person model also
accepts up to 8,192 tokens of up to 256 UTF-16 units each. Model errors surface as
errors in the language adapters. Empty matches are model predictions only.
The C interface is specified in [ag_privacy_models.h](../include/ag_privacy_models.h).

## Reproduce benchmark and parity tests

From the repository root, use toolchains running on the same architecture.
This example builds macOS ARM64 artifacts.

```sh
agp_bundle="$(pwd)/artifacts/model-benchmark"
mkdir -p "$agp_bundle"
dotnet publish src/AgPrivacy.Native -c Release -r osx-arm64 -o "$agp_bundle/native"
dotnet build benchmarks/model-bindings/Managed -c Release -o "$agp_bundle/managed"
CARGO_TARGET_DIR="$agp_bundle/rust" cargo build --release --locked \
  --manifest-path adapters/rust/Cargo.toml --example model_bench
CGO_ENABLED=1 go build -o "$agp_bundle/go_worker" ./benchmarks/model-bindings/go
python benchmarks/model-bindings/run.py \
  --library "$agp_bundle/native/AgPrivacy.Native.dylib" \
  --person models/person-fi-fio-v2.bin --address models/AG-RuAddr.bin \
  --managed "$agp_bundle/managed/Managed.dll" \
  --rust "$agp_bundle/rust/release/examples/model_bench" \
  --go "$agp_bundle/go_worker" --output "$agp_bundle/results"
```

Use `--smoke-only` for ABI checks and byte-for-byte parity without timing.
The timing run separates p99 of the synchronous call from p99 relative to
scheduled arrival at 1,000 records/s. The latter includes pacing and operating
system scheduling. Model loading, fixture I/O and reporting are outside the
timed section. The run uses one caller, so results describe local library
integration. Raw measurements are written to `metrics.json`.

[Measured ARM64 results](../benchmarks/model-bindings/README.md)
