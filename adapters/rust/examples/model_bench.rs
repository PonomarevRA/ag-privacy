//! Replay the common synthetic fixture using the Rust adapter.

use ag_privacy_models::{Kind, Runtime};
use std::env;
use std::error::Error;
use std::fs;
use std::io::{self, BufWriter, Write};
use std::path::Path;
use std::thread::sleep;
use std::time::{Duration, Instant};

fn main() -> Result<(), Box<dyn Error>> {
    let args: Vec<String> = env::args().skip(1).collect();
    let engine = Runtime::load(&args[0])?;
    let detector = engine.open_files(weight(&args[1]), weight(&args[2]))?;
    let input = fs::read_to_string(&args[3])?;
    let rows: Vec<&str> = input.split_terminator('\n').collect();
    let records: usize = args[4].parse()?;
    let rate: u64 = args[5].parse()?;
    let mut out = BufWriter::new(io::stdout().lock());

    if records == 0 {
        for row in rows {
            let spans = detector.detect(row)?;
            for (i, span) in spans.iter().enumerate() {
                if i != 0 {
                    write!(out, ",")?;
                }
                let kind = match span.kind {
                    Kind::Person => 1,
                    Kind::Address => 2,
                };
                write!(out, "{kind}:{}:{}", span.start, span.end)?;
            }
            writeln!(out)?;
        }
        out.flush()?;
        return Ok(());
    }

    for i in 0..1024 {
        let _ = detector.detect(rows[i % rows.len()])?;
    }
    let mut samples = Vec::with_capacity(records);
    let mut found = 0;
    let started = Instant::now();
    for i in 0..records {
        let mut due = started;
        if rate != 0 {
            due += Duration::from_nanos((i as u64 + 1) * 1_000_000_000 / rate);
            sleep(due.saturating_duration_since(Instant::now()));
        }
        let begin = Instant::now();
        let spans = detector.detect(rows[i % rows.len()])?;
        let end = Instant::now();
        found += spans.len();
        samples.push((end.duration_since(begin), end.duration_since(due)));
    }
    let elapsed = started.elapsed();
    writeln!(out, "{}\t{found}", elapsed.as_nanos())?;
    for (service, arrival) in samples {
        writeln!(out, "{}\t{}", service.as_nanos(), arrival.as_nanos())?;
    }
    out.flush()?;
    Ok(())
}

/// Convert the shared absent-model marker into an optional file.
fn weight(path: &str) -> Option<&Path> {
    if path == "-" {
        return None;
    }
    Some(Path::new(path))
}
