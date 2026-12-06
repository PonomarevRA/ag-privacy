"""In-process ctypes bindings for AG-RuFIFIO and AG-RuAddr."""

from ctypes import CDLL, POINTER, Structure, byref, c_char_p, c_int32, c_size_t, c_uint32, c_uint64
from dataclasses import dataclass
from enum import IntEnum
from functools import cache
from pathlib import Path
from weakref import finalize


class Kind(IntEnum):
    """Entity classes in the model ABI."""

    PERSON = 1
    ADDRESS = 2


@dataclass(frozen=True, slots=True)
class Span:
    """Half-open byte range in the UTF-8 encoding of the input."""

    kind: Kind
    start: int
    end: int


class ModelError(RuntimeError):
    """An ABI or inference error. The message never includes input text."""

    def __init__(self, status: int):
        self.status = status
        super().__init__(f"ag-privacy model operation returned {status}")


class _NativeSpan(Structure):
    """C layout shared by all adapters."""

    _fields_ = [("kind", c_uint32), ("start", c_uint32), ("end", c_uint32)]


@cache
def _load(library: Path) -> CDLL:
    """Bind the versioned functions and keep the NativeAOT library loaded."""

    api = CDLL(str(library))
    api.ag_model_abi_version.argtypes = []
    api.ag_model_abi_version.restype = c_uint32
    if api.ag_model_abi_version() != 1:
        raise RuntimeError("Unsupported ag-privacy model ABI version")
    api.ag_model_open.argtypes = [c_char_p, c_size_t, c_char_p, c_size_t, POINTER(c_uint64)]
    api.ag_model_open.restype = c_int32
    api.ag_model_detect.argtypes = [
        c_uint64, c_char_p, c_size_t, POINTER(_NativeSpan), c_size_t, POINTER(c_size_t)
    ]
    api.ag_model_detect.restype = c_int32
    api.ag_model_close.argtypes = [c_uint64]
    api.ag_model_close.restype = None
    return api


def _read_weights(path: str | Path | None) -> bytes:
    """Keep an explicitly supplied empty file distinct from a disabled model."""

    if path is None:
        return b""
    payload = Path(path).read_bytes()
    if not payload:
        raise ModelError(-2)
    return payload


class Detector:
    """Load optional model files once, then detect text until explicitly closed."""

    def __init__(self, library: str | Path, *, person: str | Path | None = None,
                 address: str | Path | None = None):
        self._api = _load(Path(library).resolve(strict=True))
        person_data = _read_weights(person)
        address_data = _read_weights(address)
        handle = c_uint64()
        status = self._api.ag_model_open(person_data, len(person_data), address_data, len(address_data), byref(handle))
        if status != 0:
            raise ModelError(status)
        self._handle = handle.value
        self._cleanup = finalize(self, self._api.ag_model_close, self._handle)

    def detect(self, text: str) -> list[Span]:
        """Return byte intervals without returning any original values."""

        handle = self._handle
        if not handle:
            raise ModelError(-3)
        encoded = text.encode("utf-8")
        count = c_size_t()
        ranges = (_NativeSpan * 16)()
        status = self._api.ag_model_detect(handle, encoded, len(encoded), ranges, len(ranges), byref(count))
        if status == 1:
            ranges = (_NativeSpan * count.value)()
            status = self._api.ag_model_detect(handle, encoded, len(encoded), ranges, len(ranges), byref(count))
        if status != 0:
            raise ModelError(status)
        return [Span(Kind(ranges[i].kind), ranges[i].start, ranges[i].end) for i in range(count.value)]

    def close(self) -> None:
        """Release the model handle. Earlier calls may still finish."""

        self._handle = 0
        self._cleanup()

    def __enter__(self):
        """Return this detector when used as a context manager."""

        return self

    def __exit__(self, *_):
        """Release the model when leaving a context manager."""

        self.close()
