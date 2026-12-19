//! Serialize and flush IPC on one writer, not on the media thread.
//! Telemetry never waits for queue capacity; control events keep FIFO ordering.
use serde_json::{Value, json};
use std::{
    io::{self, BufWriter, Write},
    sync::{Arc, mpsc, atomic::{AtomicUsize, AtomicU64, Ordering}},
    thread::{self, JoinHandle},
};

const CAPACITY: usize = 64;
const TELEMETRY_LIMIT: usize = 16;
enum Message { Event(Value, bool), Shutdown }

#[derive(Clone)]
pub(crate) struct Sender {
    tx: mpsc::SyncSender<Message>,
    telemetry_pending: Arc<AtomicUsize>,
    dropped: Arc<AtomicU64>,
}
impl Sender {
    pub fn send(&self, mut event: Value) {
        let telemetry = matches!(event.get("event").and_then(Value::as_str),
            Some("capture_metrics" | "transport_metrics" | "audio_onset"));
        if telemetry {
            // Reserve the remaining slots for commands, faults and volume state.
            let mut cur = self.telemetry_pending.load(Ordering::Relaxed);
            loop {
                if cur >= TELEMETRY_LIMIT {
                    self.dropped.fetch_add(1, Ordering::Relaxed);
                    return;
                }
                match self.telemetry_pending.compare_exchange_weak(
                    cur,
                    cur + 1,
                    Ordering::Relaxed,
                    Ordering::Relaxed,
                ) {
                    Ok(_) => break,
                    Err(actual) => cur = actual,
                }
            }
            event["ipc_diagnostics_dropped"] = json!(self.dropped.load(Ordering::Relaxed));
            if self.tx.try_send(Message::Event(event, true)).is_err() {
                self.telemetry_pending.fetch_sub(1, Ordering::Relaxed);
                self.dropped.fetch_add(1, Ordering::Relaxed);
            }
        } else {
            // Preserve important events. A prolonged control-pipe outage can still
            // exert backpressure; it is not hidden by unbounded buffering.
            let _ = self.tx.send(Message::Event(event, false));
        }
    }
}
pub(crate) struct Output {
    pub sender: Sender,
    worker: Option<JoinHandle<()>>,
}
impl Output {
    pub fn start(writer: impl Write + Send + 'static) -> io::Result<Self> {
        let (tx, rx) = mpsc::sync_channel(CAPACITY);
        let pending = Arc::new(AtomicUsize::new(0));
        let child_pending = pending.clone();
        let worker = thread::Builder::new().name("ipc-output".into()).spawn(move || {
            let mut writer = BufWriter::new(writer);
            while let Ok(Message::Event(event, telemetry)) = rx.recv() {
                if telemetry { child_pending.fetch_sub(1, Ordering::Relaxed); }
                if serde_json::to_writer(&mut writer, &event).is_err()
                    || writer.write_all(b"\n").is_err() || writer.flush().is_err() {
                    break;
                }
            }
        })?;
        Ok(Self { sender: Sender { tx, telemetry_pending: pending,
            dropped: Arc::new(AtomicU64::new(0)) }, worker: Some(worker) })
    }
}
impl Drop for Output {
    fn drop(&mut self) {
        // Main drops the session first, so no producer can enqueue after this.
        let _ = self.sender.tx.send(Message::Shutdown);
        if let Some(worker) = self.worker.take() { let _ = worker.join(); }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{sync::Mutex, time::Duration};

    struct PausedWriter {
        data: Arc<Mutex<Vec<u8>>>,
        ready: Option<mpsc::Sender<()>>,
        release: mpsc::Receiver<()>,
    }
    impl Write for PausedWriter {
        fn write(&mut self, bytes: &[u8]) -> io::Result<usize> {
            if let Some(ready) = self.ready.take() {
                ready.send(()).unwrap();
                self.release.recv_timeout(Duration::from_secs(3)).unwrap();
            }
            // Exercise partial writes as well as a slow consumer.
            let count = bytes.len().min(7);
            self.data.lock().unwrap().extend_from_slice(&bytes[..count]);
            Ok(count)
        }
        fn flush(&mut self) -> io::Result<()> { Ok(()) }
    }
    #[test]
    fn paused_consumer_bounds_telemetry_and_preserves_control_order() {
        let data = Arc::new(Mutex::new(Vec::new()));
        let (ready, wait) = mpsc::channel();
        let (release, gate) = mpsc::channel();
        let output = Output::start(PausedWriter { data: data.clone(), ready: Some(ready), release: gate }).unwrap();
        output.sender.send(json!({"event":"streaming","session_id":"test"}));
        wait.recv_timeout(Duration::from_secs(3)).unwrap();
        for n in 0..50 { output.sender.send(json!({"event":"transport_metrics","n":n})); }
        assert_eq!(output.sender.telemetry_pending.load(Ordering::Relaxed), TELEMETRY_LIMIT);
        assert_eq!(output.sender.dropped.load(Ordering::Relaxed), 34);
        output.sender.send(json!({"event":"device_volume","volume":20}));
        output.sender.send(json!({"event":"stopped"}));
        release.send(()).unwrap();
        drop(output);
        let bytes = data.lock().unwrap().clone();
        let lines: Vec<Value> = std::str::from_utf8(&bytes).unwrap().lines()
            .map(|line| serde_json::from_str(line).unwrap()).collect();
        assert_eq!(lines.len(), 19);
        assert_eq!(lines[0]["event"], "streaming");
        for n in 0..16 { assert_eq!(lines[n + 1]["n"], n); }
        assert_eq!(lines[17]["event"], "device_volume");
        assert_eq!(lines[18]["event"], "stopped");
    }
    struct Broken;
    impl Write for Broken {
        fn write(&mut self, _: &[u8]) -> io::Result<usize> { Err(io::ErrorKind::BrokenPipe.into()) }
        fn flush(&mut self) -> io::Result<()> { Ok(()) }
    }
    #[test]
    fn closed_pipe_does_not_leave_shutdown_waiting_on_a_dead_writer() {
        let output = Output::start(Broken).unwrap();
        output.sender.send(json!({"event":"hello"}));
        drop(output);
    }
}
