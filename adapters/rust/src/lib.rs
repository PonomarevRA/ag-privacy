//! In-process bindings for the AG-RuFIFIO and AG-RuAddr models on macOS and Linux.

#[cfg(not(any(target_os = "macos", target_os = "linux")))]
compile_error!("ag-privacy Rust model bindings require macOS or Linux");

use std::error::Error as StdError;
use std::ffi::{c_char, c_int, c_void, CString};
use std::fmt;
use std::fs;
use std::io;
use std::os::unix::ffi::OsStrExt;
use std::path::Path;

#[cfg_attr(target_os = "linux", link(name = "dl"))]
extern "C" {
    fn dlopen(path: *const c_char, flags: c_int) -> *mut c_void;
    fn dlsym(library: *mut c_void, name: *const c_char) -> *mut c_void;
}

type Version = unsafe extern "C" fn() -> u32;
type Open = unsafe extern "C" fn(*const u8, usize, *const u8, usize, *mut u64) -> i32;
type Detect = unsafe extern "C" fn(u64, *const u8, usize, *mut RawSpan, usize, *mut usize) -> i32;
type Close = unsafe extern "C" fn(u64);

#[derive(Debug)]
pub enum Error {
    Library,
    Abi,
    Weights(io::Error),
    Native(i32),
}

impl fmt::Display for Error {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Library => formatter.write_str("cannot load ag-privacy native library"),
            Self::Abi => formatter.write_str("incompatible ag-privacy model ABI"),
            Self::Weights(error) => write!(formatter, "cannot read model weights: {error}"),
            Self::Native(status) => {
                write!(formatter, "ag-privacy model operation returned {status}")
            }
        }
    }
}

impl StdError for Error {}

/// Entity class returned by a model.
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum Kind {
    Person,
    Address,
}

/// A half-open UTF-8 byte interval in the original input.
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct Span {
    pub kind: Kind,
    pub start: u32,
    pub end: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct RawSpan {
    kind: u32,
    start: u32,
    end: u32,
}

/// Shared entry points for a NativeAOT library. Load once and reuse.
pub struct Runtime {
    open: Open,
    detect: Detect,
    close: Close,
}

impl Runtime {
    /// Resolve the versioned ABI in an explicit library file.
    pub fn load(path: impl AsRef<Path>) -> Result<Self, Error> {
        let absolute = path.as_ref().canonicalize().map_err(|_| Error::Library)?;
        let path = CString::new(absolute.as_os_str().as_bytes()).map_err(|_| Error::Library)?;
        // RTLD_NOW is 2 on macOS and Linux. The NativeAOT image stays loaded for the process lifetime.
        let handle = unsafe { dlopen(path.as_ptr(), 2) };
        if handle.is_null() {
            return Err(Error::Library);
        }

        let version = symbol(handle, b"ag_model_abi_version\0")?;
        // POSIX permits converting dlsym results for functions to the matching function type.
        let version: Version = unsafe { std::mem::transmute(version) };
        if unsafe { version() } != 1 {
            return Err(Error::Abi);
        }
        let open = symbol(handle, b"ag_model_open\0")?;
        let detect = symbol(handle, b"ag_model_detect\0")?;
        let close = symbol(handle, b"ag_model_close\0")?;
        Ok(Self {
            open: unsafe { std::mem::transmute::<*mut c_void, Open>(open) },
            detect: unsafe { std::mem::transmute::<*mut c_void, Detect>(detect) },
            close: unsafe { std::mem::transmute::<*mut c_void, Close>(close) },
        })
    }

    /// Open one or both models using local weight files.
    pub fn open_files(
        &self,
        person: Option<&Path>,
        address: Option<&Path>,
    ) -> Result<Detector<'_>, Error> {
        let person = read_weights(person)?;
        let address = read_weights(address)?;
        self.open(&person, &address)
    }

    /// Validate and copy model weights. Empty slices leave that model unloaded.
    pub fn open(&self, person: &[u8], address: &[u8]) -> Result<Detector<'_>, Error> {
        let mut handle = 0;
        let status = unsafe {
            (self.open)(
                person.as_ptr(),
                person.len(),
                address.as_ptr(),
                address.len(),
                &mut handle,
            )
        };
        if status != 0 {
            return Err(Error::Native(status));
        }
        Ok(Detector {
            runtime: self,
            handle,
        })
    }
}

/// Look up a required function from a library that remains loaded.
fn symbol(library: *mut c_void, name: &'static [u8]) -> Result<*mut c_void, Error> {
    let address = unsafe { dlsym(library, name.as_ptr().cast()) };
    if address.is_null() {
        return Err(Error::Abi);
    }
    Ok(address)
}

/// Read a supplied weight file and keep an empty file distinct from an absent model.
fn read_weights(path: Option<&Path>) -> Result<Vec<u8>, Error> {
    let Some(path) = path else {
        return Ok(Vec::new());
    };
    let data = fs::read(path).map_err(Error::Weights)?;
    if data.is_empty() {
        return Err(Error::Native(-2));
    }
    Ok(data)
}

/// A loaded detector with an exclusive handle and concurrent read access.
pub struct Detector<'runtime> {
    runtime: &'runtime Runtime,
    handle: u64,
}

impl Detector<'_> {
    /// Return typed byte intervals. No original text is retained by the result.
    pub fn detect(&self, text: &str) -> Result<Vec<Span>, Error> {
        let mut fixed = [RawSpan::default(); 16];
        let mut count = 0;
        match self.run(text, &mut fixed, &mut count) {
            0 => convert(fixed.get(..count).ok_or(Error::Abi)?),
            1 => {
                let mut resized = vec![RawSpan::default(); count];
                let status = self.run(text, &mut resized, &mut count);
                if status != 0 {
                    return Err(Error::Native(status));
                }
                convert(resized.get(..count).ok_or(Error::Abi)?)
            }
            status => Err(Error::Native(status)),
        }
    }

    /// Call the synchronous ABI with valid Rust-owned memory.
    fn run(&self, text: &str, output: &mut [RawSpan], count: &mut usize) -> i32 {
        unsafe {
            (self.runtime.detect)(
                self.handle,
                text.as_ptr(),
                text.len(),
                output.as_mut_ptr(),
                output.len(),
                count,
            )
        }
    }
}

impl Drop for Detector<'_> {
    fn drop(&mut self) {
        unsafe { (self.runtime.close)(self.handle) }
    }
}

/// Decode raw ABI tags before constructing Rust enum values.
fn convert(source: &[RawSpan]) -> Result<Vec<Span>, Error> {
    let mut spans = Vec::with_capacity(source.len());
    for item in source {
        let kind = match item.kind {
            1 => Kind::Person,
            2 => Kind::Address,
            _ => return Err(Error::Abi),
        };
        spans.push(Span {
            kind,
            start: item.start,
            end: item.end,
        });
    }
    Ok(spans)
}
