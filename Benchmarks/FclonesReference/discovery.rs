// A timing boundary around upstream group_files; this is a local driver, not the CLI.
use clap::Parser;
use fclones::config::{Command, Config};
use fclones::log::{Log, LogLevel, ProgressBarLength, StdLog};
use fclones::progress::{NoProgressBar, ProgressTracker};
use fclones::{group_files, write_report, DiskDevices};
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Instant;

#[derive(Default)]
struct Counts(AtomicU64);

impl ProgressTracker for Counts {
    fn inc(&self, delta: u64) {
        self.0.fetch_add(delta, Ordering::Relaxed);
    }
}

// Use upstream's progress events only in a separate, untimed verification run.
struct Probe {
    start: Instant,
    marks: Mutex<Vec<(String, u128)>>,
    scan_start_ns: AtomicU64,
    prefix: Arc<Counts>,
    suffix: Arc<Counts>,
    contents: Arc<Counts>,
}

impl Log for Probe {
    fn progress_bar(&self, name: &str, _: ProgressBarLength) -> Arc<dyn ProgressTracker> {
        if name.ends_with("Scanning files") {
            self.scan_start_ns.store(self.start.elapsed().as_nanos() as u64, Ordering::Relaxed);
        }
        if name.ends_with("Grouping by prefix") {
            self.prefix.clone()
        } else if name.ends_with("Grouping by suffix") {
            self.suffix.clone()
        } else if name.ends_with("Grouping by contents") {
            self.contents.clone()
        } else {
            Arc::new(NoProgressBar)
        }
    }

    fn log(&self, level: LogLevel, msg: String) {
        if matches!(level, LogLevel::Info) {
            self.marks.lock().unwrap().push((msg.clone(), self.start.elapsed().as_nanos()));
        }
        eprintln!("{level:?}: {msg}");
    }
}

fn main() {
    let args: Vec<_> = std::env::args().collect();
    assert!(args.len() == 4 && matches!(args[1].as_str(), "probe" | "time"));
    let probe = args[1] == "probe";
    let width = args[2].parse::<usize>().unwrap();
    assert!((1..=2).contains(&width));
    let config = Config::parse_from([
        "discovery", "group", "--format", "json", "--no-ignore", "--min", "1",
        "--max-prefix-size", "4096", "--max-suffix-size", "4096",
        "--hash-fn", "sha256", "--threads", &format!("default:{width},{width}"),
        "--threads", &format!("main:{width}"), "--", &args[3],
    ]);
    config.command.validate().unwrap();
    let Command::Group(mut group) = config.command else {
        unreachable!()
    };
    group.resolve_base_dir().unwrap();
    rayon::ThreadPoolBuilder::new()
        .num_threads(width)
        .build_global()
        .unwrap();
    let mut log = StdLog::new();
    log.no_progress = true;
    let counts = Probe {
        scan_start_ns: AtomicU64::new(0),
        prefix: Arc::default(),
        suffix: Arc::default(),
        contents: Arc::default(),
        marks: Mutex::default(),
        start: Instant::now(),
    };
    let logger: &dyn Log = if probe { &counts } else { &log };
    let start = counts.start;
    let groups = group_files(&group, logger).unwrap();
    let elapsed = start.elapsed();
    if probe {
        let devices = DiskDevices::new(&group.thread_pool_sizes());
        let device = devices.get_by_path(&group.input_paths().next().unwrap());
        eprintln!("PROBE {}", serde_json::json!({
            "scan_start_ns": counts.scan_start_ns.load(Ordering::Relaxed),
            "log_elapsed_ns": *counts.marks.lock().unwrap(),
            "total_ns": elapsed.as_nanos(),
            "disk_kind": format!("{:?}", device.disk_kind),
            "filesystem": device.file_system,
            "suffix_threshold": device.suffix_threshold().0,
            "prefix_hashes": counts.prefix.0.load(Ordering::Relaxed),
            "suffix_hashes": counts.suffix.0.load(Ordering::Relaxed),
            "full_hash_bytes": counts.contents.0.load(Ordering::Relaxed),
        }));
    } else {
        eprintln!("DISCOVERY_NS {}", elapsed.as_nanos());
    }
    write_report(&group, &log, &groups).unwrap();
}
