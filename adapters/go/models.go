//go:build cgo && (darwin || linux)

// Package agprivacy calls the offline AG-RuFIFIO and AG-RuAddr models through their C ABI.
package agprivacy

/*
#cgo linux LDFLAGS: -ldl
#include <stdlib.h>
#include "loader.h"
*/
import "C"

import (
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"sync/atomic"
	"unsafe"
)

// Kind identifies the model that produced a span.
type Kind uint32

const (
	Person  Kind = 1
	Address Kind = 2
)

// Span is a half-open byte range in the original UTF-8 text.
type Span struct {
	Kind       Kind
	Start, End uint32
}

// ModelError is an ABI error with no original values in its message.
type ModelError int32

func (e ModelError) Error() string {
	return fmt.Sprintf("ag-privacy model operation returned %d", e)
}

// Runtime contains the function table for one process-lifetime shared library.
type Runtime struct {
	api C.ag_go_api
}

// Load resolves the model ABI from an explicit library path. Reuse the returned Runtime.
func Load(libraryPath string) (*Runtime, error) {
	if libraryPath == "" || strings.IndexByte(libraryPath, 0) >= 0 {
		return nil, fmt.Errorf("invalid ag-privacy library path")
	}
	path, err := filepath.Abs(libraryPath)
	if err != nil {
		return nil, err
	}
	cPath := C.CString(path)
	defer C.free(unsafe.Pointer(cPath))
	runtime := new(Runtime)
	if status := C.ag_go_load(cPath, &runtime.api); status != 0 {
		return nil, fmt.Errorf("cannot load ag-privacy model ABI v1 (%d)", status)
	}
	return runtime, nil
}

// Detector holds a loaded model or model pair. Close it after its final use.
// It is safe to call Detect concurrently. A call can return a closed error if it races Close.
type Detector struct {
	runtime *Runtime
	handle  atomic.Uint64
}

// OpenFiles reads one or both weight files. An empty path omits that detector.
func (r *Runtime) OpenFiles(personPath, addressPath string) (*Detector, error) {
	person, err := readWeights(personPath)
	if err != nil {
		return nil, err
	}
	address, err := readWeights(addressPath)
	if err != nil {
		return nil, err
	}
	return r.Open(person, address)
}

// readWeights treats an empty path as an omitted detector, distinct from an empty file.
func readWeights(path string) ([]byte, error) {
	if path == "" {
		return nil, nil
	}
	payload, err := os.ReadFile(path)
	if err != nil {
		return nil, err
	}
	if len(payload) == 0 {
		return nil, ModelError(-2)
	}
	return payload, nil
}

// Open validates weights and holds no references to these buffers after returning.
func (r *Runtime) Open(person, address []byte) (*Detector, error) {
	var handle C.uint64_t
	status := C.ag_go_open(&r.api,
		(*C.uint8_t)(unsafe.Pointer(unsafe.SliceData(person))), C.size_t(len(person)),
		(*C.uint8_t)(unsafe.Pointer(unsafe.SliceData(address))), C.size_t(len(address)), &handle)
	if status != 0 {
		return nil, ModelError(status)
	}
	detector := &Detector{runtime: r}
	detector.handle.Store(uint64(handle))
	return detector, nil
}

// Detect validates UTF-8 in the native library and returns spans owned by the caller.
func (d *Detector) Detect(text string) ([]Span, error) {
	handle := d.handle.Load()
	if handle == 0 {
		return nil, ModelError(-3)
	}
	var local [16]C.ag_model_span
	var count C.size_t
	ranges := local[:]
	input := (*C.uint8_t)(unsafe.Pointer(unsafe.StringData(text)))
	status := C.ag_go_detect(&d.runtime.api, C.uint64_t(handle), input, C.size_t(len(text)),
		&ranges[0], C.size_t(len(ranges)), &count)
	if status == 1 {
		ranges = make([]C.ag_model_span, int(count))
		status = C.ag_go_detect(&d.runtime.api, C.uint64_t(handle), input, C.size_t(len(text)),
			&ranges[0], C.size_t(len(ranges)), &count)
	}
	if status != 0 {
		return nil, ModelError(status)
	}
	result := make([]Span, int(count))
	for index := range result {
		hit := ranges[index]
		result[index] = Span{Kind(hit.kind), uint32(hit.start), uint32(hit.end)}
	}
	return result, nil
}

// Close releases the native models. Repeated calls are harmless.
func (d *Detector) Close() {
	handle := d.handle.Swap(0)
	if handle != 0 {
		C.ag_go_close(&d.runtime.api, C.uint64_t(handle))
	}
}
