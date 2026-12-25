//! Native loopback -> one resampler -> time-bounded PCM queue.
use crate::{
    rtsp::Cancellation,
    rtp::FRAMES,
    wasapi::{Mmcss, qpc_ns},
};
use anyhow::{Context, Result, ensure};
use rubato::{
    Resampler, SincFixedIn, SincInterpolationParameters, SincInterpolationType, WindowFunction,
};
use serde::Serialize;
use std::{
    collections::VecDeque,
    sync::{
        Arc, Mutex,
        atomic::{AtomicBool, Ordering},
        mpsc,
    },
    thread::{self, JoinHandle},
    time::{Duration, Instant},
};
use windows::{
    Win32::{
        Devices::FunctionDiscovery::PKEY_Device_FriendlyName,
        Foundation::{CloseHandle, WAIT_OBJECT_0},
        Media::Audio::*,
        System::{
            Com::{StructuredStorage::*, *},
            Threading::*,
        },
    },
    core::Interface,
};
#[derive(Clone, Copy)]
struct Frame {
    left: f32,
    right: f32,
    qpc: u64,
}
#[derive(Default, Clone, Serialize)]
pub struct Metrics {
    pub dropped_frames: u64,
    pub underrun_packets: u64,
    pub real_underruns: u64,
    pub capture_frames: u64,
    pub max_queue_age_ms: f64,
    pub capture_to_send_p95_ms: Option<f64>,
    pub last_audio_qpc_ns: u64,
    pub input_rate: u32,
    pub requested_period_frames: u32,
    pub actual_period_frames: u32,
    pub target_queue_ms: f64,
    pub init_path: &'static str,
}
struct AgeHistogram {
    buckets: [u32; 201],
    count: u64,
    window_max_ms: f64,
    last_p95_ms: Option<f64>,
}
impl Default for AgeHistogram {
    fn default() -> Self {
        Self {
            buckets: [0; 201],
            count: 0,
            window_max_ms: 0.0,
            last_p95_ms: None,
        }
    }
}
impl AgeHistogram {
    fn record(&mut self, age_ms: f64) {
        let clamped = if age_ms.is_finite() && age_ms > 0.0 {
            age_ms
        } else {
            0.0
        };
        let idx = ((clamped * 2.0).floor() as usize).min(200);
        self.buckets[idx] = self.buckets[idx].saturating_add(1);
        self.count = self.count.saturating_add(1);
        if clamped > self.window_max_ms {
            self.window_max_ms = clamped;
        }
    }
    fn take_p95(&mut self) -> Option<f64> {
        if self.count == 0 {
            return self.last_p95_ms;
        }
        let target = (self.count * 95).div_ceil(100);
        let mut seen = 0u64;
        let mut p95 = self.window_max_ms;
        for (i, &bucket) in self.buckets.iter().enumerate() {
            seen += u64::from(bucket);
            if seen >= target {
                p95 = if i == 200 {
                    self.window_max_ms
                } else {
                    (i as f64 + 0.5) * 0.5
                };
                break;
            }
        }
        self.last_p95_ms = Some(p95);
        self.buckets.fill(0);
        self.count = 0;
        self.window_max_ms = 0.0;
        Some(p95)
    }
}
const FADE_FRAMES: usize = 32;
#[derive(Clone, Copy)]
struct TpdfDither {
    state: u64,
}
impl TpdfDither {
    const fn new(seed: u64) -> Self {
        Self {
            state: if seed == 0 {
                0x9E37_79B9_7F4A_7C15
            } else {
                seed
            },
        }
    }
    fn next_unit(&mut self) -> f32 {
        let mut x = self.state;
        x ^= x << 13;
        x ^= x >> 7;
        x ^= x << 17;
        self.state = x;
        (x >> 40) as f32 / 16_777_216.0
    }
    fn next_lsb(&mut self) -> f32 {
        self.next_unit() - self.next_unit()
    }
}
/// Smooth C1 knee above -0.18 dBFS to tame Sinc inter-sample peaks without hard clipping.
pub(crate) fn soft_limit(x: f32) -> f32 {
    if !x.is_finite() {
        return 0.0;
    }
    let ax = x.abs();
    if ax <= 0.98 {
        return x;
    }
    x.signum() * (0.98 + 0.02 * ((ax - 0.98) / 0.02).tanh())
}
/// Standard energy-balanced downmix to stereo so 5.1/7.1 center, LFE, and surrounds are preserved.
pub(crate) fn downmix_to_stereo(ch: &[f32]) -> (f32, f32) {
    const SQRT_HALF: f32 = std::f32::consts::FRAC_1_SQRT_2;
    const LFE_WEIGHT: f32 = 0.35;
    match ch.len() {
        0 => (0.0, 0.0),
        1 => (ch[0], ch[0]),
        2 => (ch[0], ch[1]),
        3 => {
            let norm = 1.0 / (1.0 + SQRT_HALF);
            (
                (ch[0] + SQRT_HALF * ch[2]) * norm,
                (ch[1] + SQRT_HALF * ch[2]) * norm,
            )
        }
        4 => {
            let norm = 1.0 / (1.0 + SQRT_HALF);
            (
                (ch[0] + SQRT_HALF * ch[2]) * norm,
                (ch[1] + SQRT_HALF * ch[3]) * norm,
            )
        }
        5 => {
            let norm = 1.0 / (1.0 + 2.0 * SQRT_HALF);
            (
                (ch[0] + SQRT_HALF * (ch[2] + ch[3])) * norm,
                (ch[1] + SQRT_HALF * (ch[2] + ch[4])) * norm,
            )
        }
        6 => (
            (ch[0] + SQRT_HALF * ch[2] + LFE_WEIGHT * ch[3] + SQRT_HALF * ch[4]) * 0.5,
            (ch[1] + SQRT_HALF * ch[2] + LFE_WEIGHT * ch[3] + SQRT_HALF * ch[5]) * 0.5,
        ),
        7 => (
            (ch[0] + SQRT_HALF * ch[2] + LFE_WEIGHT * ch[3] + 0.5 * (ch[4] + ch[6])) * 0.5,
            (ch[1] + SQRT_HALF * ch[2] + LFE_WEIGHT * ch[3] + 0.5 * (ch[5] + ch[6])) * 0.5,
        ),
        _ => (
            (ch[0] + SQRT_HALF * ch[2] + LFE_WEIGHT * ch[3] + 0.5 * (ch[4] + ch[6])) * 0.5,
            (ch[1] + SQRT_HALF * ch[2] + LFE_WEIGHT * ch[3] + 0.5 * (ch[5] + ch[7])) * 0.5,
        ),
    }
}
struct State {
    frames: VecDeque<Frame>,
    capacity: usize,
    target: usize,
    target_min: usize,
    learned_floor: usize,
    target_max: usize,
    rate: u32,
    last_capture_qpc_ns: u64,
    stable_packets: u32,
    audio_polish: bool,
    dither: TpdfDither,
    last_sample: (f32, f32),
    in_underrun: bool,
    fade_in_remaining: usize,
    error: Option<String>,
    metrics: Metrics,
    histogram: AgeHistogram,
}
fn lock_state<T>(mutex: &Mutex<T>) -> std::sync::MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(|poisoned| poisoned.into_inner())
}
impl State {
    fn push_frame(&mut self, frame: Frame) {
        if self.frames.len() >= self.capacity {
            self.frames.pop_front();
            self.metrics.dropped_frames += 1;
        }
        self.frames.push_back(frame);
    }
}
struct SignalOnDrop(mpsc::SyncSender<()>);
impl Drop for SignalOnDrop {
    fn drop(&mut self) {
        let _ = self.0.try_send(());
    }
}
pub(crate) fn validate_capture_format(
    channels: usize,
    rate: u32,
    tag: u16,
    bits: u16,
    block_align: usize,
) -> Result<()> {
    ensure!(
        channels > 0 && channels <= 8 && (8000..=192000).contains(&rate),
        "unsupported capture format"
    );
    ensure!(
        (tag == 3 && bits == 32) || (tag == 1 && [16, 24, 32].contains(&bits)),
        "unsupported capture sample type"
    );
    let min_block_align = channels.saturating_mul(bits as usize / 8);
    ensure!(block_align >= min_block_align, "unsupported capture block alignment");
    Ok(())
}
fn wait_startup(
    rx: &mpsc::Receiver<std::result::Result<(), String>>,
    done_rx: &mpsc::Receiver<()>,
    stop: &AtomicBool,
    worker: JoinHandle<()>,
    cancel: Option<&Cancellation>,
    timeout: Duration,
) -> Result<JoinHandle<()>> {
    let deadline = Instant::now() + timeout;
    loop {
        if cancel.is_some_and(Cancellation::is_cancelled) {
            stop.store(true, Ordering::Release);
            if done_rx.recv_timeout(Duration::from_millis(500)).is_ok() {
                let _ = worker.join();
            }
            return Err(crate::rtsp::WireError::Cancelled.into());
        }
        let slice = deadline
            .saturating_duration_since(Instant::now())
            .min(Duration::from_millis(50));
        match rx.recv_timeout(slice) {
            Ok(Ok(())) => return Ok(worker),
            Ok(Err(message)) => {
                stop.store(true, Ordering::Release);
                if done_rx.recv_timeout(Duration::from_millis(500)).is_ok() {
                    let _ = worker.join();
                }
                anyhow::bail!("loopback initialization: {message}");
            }
            Err(mpsc::RecvTimeoutError::Timeout) => {
                if Instant::now() >= deadline {
                    stop.store(true, Ordering::Release);
                    if done_rx.recv_timeout(Duration::from_millis(500)).is_ok() {
                        let _ = worker.join();
                    }
                    anyhow::bail!("loopback initialization timed out");
                }
            }
            Err(mpsc::RecvTimeoutError::Disconnected) => {
                stop.store(true, Ordering::Release);
                if done_rx.recv_timeout(Duration::from_millis(500)).is_ok() {
                    let _ = worker.join();
                }
                anyhow::bail!("loopback initialization worker exited unexpectedly");
            }
        }
    }
}
pub struct Loopback {
    state: Arc<Mutex<State>>,
    stop: Arc<AtomicBool>,
    worker: Option<JoinHandle<()>>,
}
impl Loopback {
    pub fn start(endpoint: Option<String>, rate: u32) -> Result<Self> {
        Self::start_with_cancel(endpoint, rate, None)
    }
    pub fn start_with_cancel(
        endpoint: Option<String>,
        rate: u32,
        cancel: Option<Cancellation>,
    ) -> Result<Self> {
        let capacity = rate as usize * 60 / 1000;
        let target = (rate as usize * 10 / 1000).max(FRAMES);
        let target_max = (rate as usize * 24 / 1000).max(target);
        let state = Arc::new(Mutex::new(State {
            frames: VecDeque::with_capacity(capacity),
            capacity,
            target,
            target_min: target,
            learned_floor: target,
            target_max,
            rate,
            last_capture_qpc_ns: 0,
            stable_packets: 0,
            audio_polish: true,
            dither: TpdfDither::new(0x9E37_79B9_7F4A_7C15),
            last_sample: (0.0, 0.0),
            in_underrun: false,
            fade_in_remaining: 0,
            error: None,
            metrics: Metrics {
                target_queue_ms: target as f64 * 1000.0 / f64::from(rate.max(1)),
                ..Metrics::default()
            },
            histogram: AgeHistogram::default(),
        }));
        let stop = Arc::new(AtomicBool::new(false));
        let child_stop = stop.clone();
        let child_state = state.clone();
        let (tx, rx) = mpsc::sync_channel(1);
        let (done_tx, done_rx) = mpsc::sync_channel(1);
        let worker = thread::Builder::new()
            .name("wasapi-loopback".into())
            .spawn(move || {
                let _done = SignalOnDrop(done_tx);
                if let Err(e) = capture(endpoint, rate, child_stop, &child_state, &tx) {
                    let message = format!("{e:#}");
                    lock_state(&child_state).error = Some(message.clone());
                    let _ = tx.try_send(Err(message));
                }
            })?;
        let worker = wait_startup(
            &rx,
            &done_rx,
            &stop,
            worker,
            cancel.as_ref(),
            Duration::from_secs(3),
        )?;
        Ok(Self {
            state,
            stop,
            worker: Some(worker),
        })
    }
    pub fn ready(&self) -> Result<bool> {
        let s = lock_state(&self.state);
        if let Some(e) = &s.error {
            anyhow::bail!("{e}");
        }
        Ok(s.frames.len() >= s.target)
    }
    pub fn packet_into(&self, gain: f32, out: &mut [u8]) -> Result<Option<u64>> {
        ensure!(out.len() == FRAMES * 4, "wrong PCM output length");
        let now = qpc_ns();
        let mut frames = [Frame { left: 0.0, right: 0.0, qpc: now }; FRAMES];
        let mut valid_count = 0usize;
        let mut underrun = false;
        let (audio_polish, mut dither, mut last_sample, mut in_underrun, mut fade_in_remaining) = {
            let mut s = lock_state(&self.state);
            if let Some(e) = &s.error { anyhow::bail!("capture stopped: {e}"); }
            for frame in &mut frames {
                if let Some(value) = s.frames.pop_front() {
                    *frame = value;
                    valid_count += 1;
                } else {
                    underrun = true;
                }
            }
            (
                s.audio_polish,
                s.dither,
                s.last_sample,
                s.in_underrun,
                s.fade_in_remaining,
            )
        };
        // Convert outside the capture lock, into the sender's reusable buffer.
        let mut marker = None;
        let mut last_audio = None;
        let mut ages = [0.0f64; FRAMES];
        let mut max_age = 0.0f64;
        let recovery_anchor = last_sample;
        let recovery_span = fade_in_remaining;
        for (i, frame) in frames.iter().enumerate() {
            if frame.left.abs().max(frame.right.abs()) > 0.004 {
                last_audio = Some(frame.qpc);
                marker.get_or_insert(frame.qpc);
            }
            let age = now.saturating_sub(frame.qpc) as f64 / 1e6;
            ages[i] = age;
            max_age = max_age.max(age);
            let (mut l, mut r) = (frame.left * gain, frame.right * gain);
            if audio_polish {
                if i < valid_count {
                    if in_underrun || fade_in_remaining > 0 {
                        if in_underrun {
                            in_underrun = false;
                            fade_in_remaining = FADE_FRAMES;
                        }
                        let span = recovery_span.max(FADE_FRAMES);
                        let done = span.saturating_sub(fade_in_remaining) + 1;
                        let alpha = (done as f32 / span as f32).clamp(0.0, 1.0);
                        l = recovery_anchor.0 + (l - recovery_anchor.0) * alpha;
                        r = recovery_anchor.1 + (r - recovery_anchor.1) * alpha;
                        fade_in_remaining = fade_in_remaining.saturating_sub(1);
                    }
                    last_sample = (l, r);
                } else {
                    let k = i - valid_count;
                    if k < FADE_FRAMES {
                        let env = 1.0 - ((k + 1) as f32 / FADE_FRAMES as f32);
                        l = last_sample.0 * env;
                        r = last_sample.1 * env;
                    } else {
                        l = 0.0;
                        r = 0.0;
                    }
                    in_underrun = true;
                    fade_in_remaining = FADE_FRAMES;
                }
            }
            for (channel, raw) in [l, r].into_iter().enumerate() {
                let value = soft_limit(raw);
                let quantized = if audio_polish && value != 0.0 {
                    (value * 32767.0 + dither.next_lsb())
                        .round()
                        .clamp(-32768.0, 32767.0) as i16
                } else {
                    (value * 32767.0).round() as i16
                };
                let offset = i * 4 + channel * 2;
                out[offset..offset + 2].copy_from_slice(&quantized.to_be_bytes());
            }
        }
        if audio_polish && underrun {
            last_sample = (0.0, 0.0);
        }
        let mut s = lock_state(&self.state);
        if audio_polish {
            s.dither = dither;
            s.last_sample = last_sample;
            s.in_underrun = in_underrun;
            s.fade_in_remaining = fade_in_remaining;
        }
        if let Some(qpc) = last_audio { s.metrics.last_audio_qpc_ns = qpc; }
        s.metrics.max_queue_age_ms = s.metrics.max_queue_age_ms.max(max_age);
        for age in ages {
            s.histogram.record(age);
        }
        // Only treat an underrun as real (and raise queue depth) when WASAPI is actively delivering packets.
        let capture_active =
            s.last_capture_qpc_ns > 0 && now.saturating_sub(s.last_capture_qpc_ns) <= 50_000_000;
        if underrun {
            s.metrics.underrun_packets += 1;
            if capture_active {
                let step_1ms = (s.rate as usize / 1000).max(1);
                let step_2ms = (s.rate as usize / 500).max(1);
                s.metrics.real_underruns += 1;
                s.stable_packets = 0;
                s.learned_floor = (s.target + step_1ms).min(s.target_max).max(s.learned_floor);
                s.target = (s.target + step_2ms).min(s.target_max);
            }
        } else if capture_active && s.target > s.learned_floor {
            s.stable_packets = s.stable_packets.saturating_add(1);
            if s.stable_packets >= 12_000 {
                let step_1ms = (s.rate as usize / 1000).max(1);
                s.target = s.target.saturating_sub(step_1ms).max(s.learned_floor);
                s.stable_packets = 0;
            }
        }
        Ok(marker)
    }
    #[cfg(test)]
    fn packet(&self, gain: f32) -> Result<(Vec<u8>, Option<u64>)> {
        let mut out = vec![0; FRAMES * 4];
        let marker = self.packet_into(gain, &mut out)?;
        Ok((out, marker))
    }
    /// Restore the capture queue to its normal target after a scheduler stall.
    pub fn discard_stale(&self) {
        let mut s = lock_state(&self.state);
        let target_ns = (s.target as u64).saturating_mul(1_000_000_000) / u64::from(s.rate.max(1));
        let cutoff = qpc_ns().saturating_sub(target_ns.max(12_000_000));
        let mut dropped = 0usize;
        while s.frames.front().is_some_and(|frame| frame.qpc < cutoff) || s.frames.len() > s.target {
            s.frames.pop_front();
            s.metrics.dropped_frames += 1;
            dropped += 1;
        }
        if s.audio_polish && dropped > 0 {
            let fade = s.frames.len().min(FADE_FRAMES);
            let anchor = s.last_sample;
            for i in 0..fade {
                let alpha = (i + 1) as f32 / (fade + 1) as f32;
                let frame = &mut s.frames[i];
                frame.left = anchor.0 + (frame.left - anchor.0) * alpha;
                frame.right = anchor.1 + (frame.right - anchor.1) * alpha;
            }
        }
    }
    /// Trim excess frames accumulated before streaming starts while keeping a full target cushion.
    pub fn trim_to_target(&self) {
        let mut s = lock_state(&self.state);
        while s.frames.len() > s.target {
            s.frames.pop_front();
        }
    }
    pub fn metrics(&self) -> Metrics {
        let mut s = lock_state(&self.state);
        let p95 = s.histogram.take_p95();
        let target_ms = s.target as f64 * 1000.0 / f64::from(s.rate.max(1));
        let mut metrics = s.metrics.clone();
        metrics.capture_to_send_p95_ms = p95;
        metrics.target_queue_ms = target_ms;
        metrics
    }
}
impl Drop for Loopback {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
        if let Some(w) = self.worker.take() {
            let _ = w.join();
        }
    }
}
struct ComGuard;
impl Drop for ComGuard {
    fn drop(&mut self) {
        unsafe { CoUninitialize() }
    }
}
struct AudioGuard(IAudioClient);
impl Drop for AudioGuard {
    fn drop(&mut self) {
        unsafe {
            let _ = self.0.Stop();
        }
    }
}
struct EventGuard(windows::Win32::Foundation::HANDLE);
impl Drop for EventGuard {
    fn drop(&mut self) {
        unsafe {
            let _ = CloseHandle(self.0);
        }
    }
}
pub(crate) fn choose_shared_period(
    default: u32,
    fundamental: u32,
    minimum: u32,
    maximum: u32,
    rate: u32,
) -> u32 {
    if default == 0 {
        return 0;
    }
    if minimum == 0 || minimum >= default {
        return default;
    }
    let floor = ((u64::from(rate) * 2) / 1000).max(1) as u32;
    let desired = minimum.max(floor).min(default);
    let aligned = if fundamental > 0 {
        desired.div_ceil(fundamental).saturating_mul(fundamental)
    } else {
        desired
    };
    if maximum >= minimum {
        aligned.clamp(minimum, maximum.min(default))
    } else {
        default
    }
}
pub(crate) fn choose_resampler_chunk(rate: u32, actual_period: u32) -> usize {
    let cap = ((rate / 250) as usize).max(64);
    if actual_period == 0 {
        return cap;
    }
    let p = actual_period as usize;
    if (64..=256).contains(&p) {
        return p;
    }
    for div in 2..=8 {
        if p % div == 0 && (64..=240).contains(&(p / div)) {
            return p / div;
        }
    }
    cap
}
pub(crate) fn choose_min_target_frames(stream_rate: u32, actual_period_out: usize) -> usize {
    let base_10ms = (stream_rate as usize * 10 / 1000).max(FRAMES);
    let period_floor = if actual_period_out > 0 {
        actual_period_out + FRAMES / 2
    } else {
        base_10ms
    };
    let cap_24ms = (stream_rate as usize * 24 / 1000).max(base_10ms);
    base_10ms.max(period_floor).min(cap_24ms)
}
fn find_device(enumerator: &IMMDeviceEnumerator, name: Option<&str>) -> Result<IMMDevice> {
    let Some(name) = name.filter(|s| !s.is_empty()) else {
        return Ok(unsafe { enumerator.GetDefaultAudioEndpoint(eRender, eConsole) }?);
    };
    let devices = unsafe { enumerator.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE) }?;
    for i in 0..unsafe { devices.GetCount() }? {
        let device = unsafe { devices.Item(i) }?;
        let id = unsafe { device.GetId() }?;
        let identifier = unsafe { id.to_string() }?;
        unsafe { CoTaskMemFree(Some(id.0.cast())) };
        if identifier == name {
            return Ok(device);
        }
        let store = unsafe { device.OpenPropertyStore(STGM_READ) }?;
        let mut value = unsafe { store.GetValue(&PKEY_Device_FriendlyName) }?;
        let text = unsafe { PropVariantToStringAlloc(&value) };
        let friendly = match text {
            Ok(text) => {
                let result = unsafe { text.to_string() };
                unsafe { CoTaskMemFree(Some(text.0.cast())) };
                result.ok()
            }
            Err(_) => None,
        };
        unsafe { PropVariantClear(&mut value) }?;
        if friendly.as_deref() == Some(name) {
            return Ok(device);
        }
    }
    anyhow::bail!("capture endpoint unavailable: {name}")
}
fn capture(
    endpoint: Option<String>,
    stream_rate: u32,
    stop: Arc<AtomicBool>,
    state: &Arc<Mutex<State>>,
    ready: &mpsc::SyncSender<std::result::Result<(), String>>,
) -> Result<()> {
    unsafe { CoInitializeEx(None, COINIT_MULTITHREADED).ok() }?;
    let _com = ComGuard;
    let _priority = Mmcss::new();
    let enumerator: IMMDeviceEnumerator =
        unsafe { CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL) }?;
    let device = find_device(&enumerator, endpoint.as_deref())?;
    let client: IAudioClient = unsafe { device.Activate(CLSCTX_ALL, None) }?;
    let pointer = unsafe { client.GetMixFormat() }?;
    let spec = unsafe { pointer.read_unaligned() };
    let channels = spec.nChannels as usize;
    let bits = spec.wBitsPerSample;
    let rate = spec.nSamplesPerSec;
    let tag = if spec.wFormatTag == 0xfffe {
        unsafe { (pointer as *const WAVEFORMATEXTENSIBLE).read_unaligned() }
            .SubFormat
            .data1 as u16
    } else {
        spec.wFormatTag
    };
    let flags = AUDCLNT_STREAMFLAGS_LOOPBACK
        | AUDCLNT_STREAMFLAGS_EVENTCALLBACK
        | AUDCLNT_STREAMFLAGS_NOPERSIST;
    let event = EventGuard(unsafe { CreateEventW(None, false, false, None) }?);
    // Prefer a low-latency shared engine period (~2 ms floor), falling back to default and standard shared init.
    let mut requested_period_frames = 0u32;
    let mut actual_period_frames = 0u32;
    let mut init_path = "legacy_shared";
    let client3_opt = client.cast::<IAudioClient3>().ok();
    let initialized = if let Some(client3) = &client3_opt {
        let (mut default, mut fundamental, mut minimum, mut maximum) = (0, 0, 0, 0);
        unsafe {
            client3.GetSharedModeEnginePeriod(
                pointer,
                &mut default,
                &mut fundamental,
                &mut minimum,
                &mut maximum,
            )
        }
        .and_then(|_| {
            let preferred = choose_shared_period(default, fundamental, minimum, maximum, rate);
            requested_period_frames = preferred;
            let attempt =
                unsafe { client3.InitializeSharedAudioStream(flags, preferred, pointer, None) };
            if attempt.is_ok() {
                init_path = if preferred != default {
                    "shared_low_latency"
                } else {
                    "shared_default"
                };
                attempt
            } else if preferred != default {
                requested_period_frames = default;
                let fallback =
                    unsafe { client3.InitializeSharedAudioStream(flags, default, pointer, None) };
                if fallback.is_ok() {
                    init_path = "shared_default";
                }
                fallback
            } else {
                attempt
            }
        })
    } else {
        Err(windows::core::Error::from_hresult(windows::core::HRESULT(
            -1,
        )))
    };
    let initialized = initialized.or_else(|_| {
        init_path = "legacy_shared";
        unsafe { client.Initialize(AUDCLNT_SHAREMODE_SHARED, flags, 200_000, 0, pointer, None) }
    });
    unsafe { CoTaskMemFree(Some(pointer.cast())) };
    initialized?;
    if let Some(client3) = &client3_opt {
        let mut current_fmt: *mut WAVEFORMATEX = std::ptr::null_mut();
        let mut current_period = 0u32;
        if unsafe { client3.GetCurrentSharedModeEnginePeriod(&mut current_fmt, &mut current_period) }
            .is_ok()
        {
            actual_period_frames = current_period;
            if !current_fmt.is_null() {
                unsafe { CoTaskMemFree(Some(current_fmt.cast())) };
            }
        }
    }
    validate_capture_format(channels, rate, tag, bits, spec.nBlockAlign as usize)?;
    if stop.load(Ordering::Acquire) {
        return Ok(());
    }
    unsafe { client.SetEventHandle(event.0) }?;
    let reader: IAudioCaptureClient = unsafe { client.GetService() }?;
    let chunk = choose_resampler_chunk(rate, actual_period_frames);
    let mut resampler = SincFixedIn::<f32>::new(
        stream_rate as f64 / rate as f64,
        1.001,
        SincInterpolationParameters {
            sinc_len: 128,
            f_cutoff: 0.945,
            interpolation: SincInterpolationType::Cubic,
            oversampling_factor: 256,
            window: WindowFunction::BlackmanHarris2,
        },
        chunk,
        2,
    )?;
    let mut input = vec![vec![0.0f32; chunk]; 2];
    let mut output = resampler.output_buffer_allocate(true);
    let mut inputs = [VecDeque::<f32>::new(), VecDeque::<f32>::new()];
    let mut input_times = VecDeque::new();
    if stop.load(Ordering::Acquire) {
        return Ok(());
    }
    unsafe { client.Start() }?;
    let _audio = AudioGuard(client);
    {
        let effective_period = if actual_period_frames > 0 {
            actual_period_frames
        } else {
            rate / 100
        };
        let actual_period_out = (u64::from(effective_period) * u64::from(stream_rate)
            / u64::from(rate.max(1))) as usize;
        let min_target = choose_min_target_frames(stream_rate, actual_period_out);
        let mut s = lock_state(state);
        s.target_min = min_target;
        s.learned_floor = s.learned_floor.max(min_target);
        s.target = s.target.max(min_target);
        s.target_max = s.target_max.max(min_target);
        s.metrics.input_rate = rate;
        s.metrics.requested_period_frames = requested_period_frames;
        s.metrics.actual_period_frames = actual_period_frames;
        s.metrics.target_queue_ms = s.target as f64 * 1000.0 / f64::from(stream_rate.max(1));
        s.metrics.init_path = init_path;
    }
    let _ = ready.send(Ok(()));
    let mut last_packet = Instant::now();
    while !stop.load(Ordering::Acquire) {
        if unsafe { WaitForSingleObject(event.0, 50) } != WAIT_OBJECT_0 {
            // Silent render endpoints may emit no loopback packets. Sender pads silence.
            if last_packet.elapsed() > Duration::from_secs(2) {
                unsafe { reader.GetNextPacketSize() }.context("capture endpoint disconnected")?;
            }
            continue;
        }
        while unsafe { reader.GetNextPacketSize() }? > 0 {
            let (mut data, mut frames, mut flags, mut position, mut qpc) =
                (std::ptr::null_mut(), 0, 0, 0, 0);
            unsafe {
                reader.GetBuffer(
                    &mut data,
                    &mut frames,
                    &mut flags,
                    Some(&mut position),
                    Some(&mut qpc),
                )
            }?;
            let silent = flags & AUDCLNT_BUFFERFLAGS_SILENT.0 as u32 != 0;
            let timestamp = if flags & AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR.0 as u32 != 0 {
                qpc_ns().saturating_sub(frames as u64 * 1_000_000_000 / rate as u64)
            } else {
                qpc * 100
            };
            if flags & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY.0 as u32 != 0 {
                inputs[0].clear();
                inputs[1].clear();
                input_times.clear();
                resampler.reset();
            }
            let frame_bytes = (frames as usize).saturating_mul(spec.nBlockAlign as usize);
            let bytes = if data.is_null() {
                &[][..]
            } else {
                unsafe { std::slice::from_raw_parts(data, frame_bytes) }
            };
            let mut frame_ch = [0.0f32; 8];
            let sample_bytes = bits as usize / 8;
            let block_align = spec.nBlockAlign as usize;
            for i in 0..frames as usize {
                let (left, right) = if silent || bytes.is_empty() {
                    (0.0, 0.0)
                } else {
                    let count = channels.min(8);
                    for (ch_idx, slot) in frame_ch[..count].iter_mut().enumerate() {
                        let offset = i * block_align + ch_idx * sample_bytes;
                        let b = &bytes[offset..offset + sample_bytes];
                        let value = match (tag, bits) {
                            (3, 32) => f32::from_le_bytes(b.try_into().unwrap()),
                            (1, 16) => i16::from_le_bytes(b.try_into().unwrap()) as f32 / 32768.0,
                            (1, 24) => {
                                i32::from_le_bytes([0, b[0], b[1], b[2]]) as f32 / 2147483648.0
                            }
                            (1, 32) => {
                                i32::from_le_bytes(b.try_into().unwrap()) as f32 / 2147483648.0
                            }
                            _ => unreachable!(),
                        };
                        *slot = if value.is_finite() { value } else { 0.0 };
                    }
                    downmix_to_stereo(&frame_ch[..count])
                };
                inputs[0].push_back(left);
                inputs[1].push_back(right);
                input_times.push_back(timestamp + i as u64 * 1_000_000_000 / rate as u64);
            }
            unsafe { reader.ReleaseBuffer(frames) }?;
            last_packet = Instant::now();
            {
                let mut s = lock_state(state);
                s.metrics.capture_frames += frames as u64;
                s.last_capture_qpc_ns = qpc_ns();
            }
            while inputs[0].len() >= chunk {
                let start = input_times[0];
                for (buffer, queue) in input.iter_mut().zip(inputs.iter_mut()) {
                    for (sample, value) in buffer.iter_mut().zip(queue.drain(..chunk)) {
                        *sample = value;
                    }
                }
                input_times.drain(..chunk);
                let (have, target) = {
                    let s = lock_state(state);
                    (s.frames.len(), s.target)
                };
                let correction =
                    ((target as f64 - have as f64) / stream_rate as f64 * 0.01).clamp(-0.0005, 0.0005);
                resampler.set_resample_ratio_relative(1.0 + correction, true)?;
                let (_, output_frames) = resampler.process_into_buffer(&input, &mut output, None)?;
                let delay = resampler.output_delay() as u64 * 1_000_000_000 / stream_rate as u64;
                let mut shared = lock_state(state);
                for (i, (&left, &right)) in output[0][..output_frames].iter().zip(&output[1][..output_frames]).enumerate() {
                    shared.push_frame(Frame {
                        left,
                        right,
                        qpc: start.saturating_sub(delay) + i as u64 * 1_000_000_000 / stream_rate as u64,
                    });
                }
            }
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn reusable_pcm_preserves_stereo_gain_clipping_padding_and_onset() {
        let source = source();
        let timestamp = qpc_ns().saturating_sub(10_000_000);
        {
            let mut state = source.state.lock().unwrap();
            state.push_frame(Frame { left: 1.5, right: -1.5, qpc: timestamp });
            state.push_frame(Frame { left: 0.25, right: -0.5, qpc: timestamp + 1 });
        }
        let mut output = vec![0xa5; FRAMES * 4];
        assert_eq!(source.packet_into(1.0, &mut output).unwrap(), Some(timestamp));
        let samples: Vec<i16> = output.chunks_exact(2).map(|v| i16::from_be_bytes([v[0], v[1]])).collect();
        assert_eq!(&samples[..4], &[32767, -32767, 8192, -16384]);
        assert!(samples[4..].iter().all(|&sample| sample == 0));
        assert_eq!(source.metrics().underrun_packets, 1);
        source.state.lock().unwrap().push_frame(Frame { left: 0.5, right: -0.5, qpc: timestamp });
        assert!(source.packet_into(0.5, &mut output[..4]).is_err());
        assert_eq!(source.state.lock().unwrap().frames.len(), 1);
        source.packet_into(0.5, &mut output).unwrap();
        assert_eq!(&output[..4], &[0x20, 0x00, 0xe0, 0x00]);
        source.packet_into(0.5, &mut output).unwrap();
        assert!(output.iter().all(|&value| value == 0));
    }
    #[test]
    fn reusable_resampling_matches_allocating_path_with_clock_correction() {
        for rate in [44100u32, 48000] {
            let chunk = ((rate / 250) as usize).max(64);
            let make = || SincFixedIn::<f32>::new(
                44100.0 / rate as f64, 1.001,
                SincInterpolationParameters { sinc_len: 128, f_cutoff: 0.945,
                    interpolation: SincInterpolationType::Cubic, oversampling_factor: 256,
                    window: WindowFunction::BlackmanHarris2 },
                chunk, 2).unwrap();
            let mut reference = make();
            let mut reusable = make();
            let mut output = reusable.output_buffer_allocate(true);
            let mut input = vec![vec![0.0f32; chunk]; 2];
            for block in 0..100 {
                for (channel, samples) in input.iter_mut().enumerate() {
                    for (i, sample) in samples.iter_mut().enumerate() {
                        *sample = ((i + block * 17 + channel * 3) as f32 * 0.05).sin() * 0.1;
                    }
                }
                let ratio = if block % 2 == 0 { 1.0005 } else { 0.9995 };
                reference.set_resample_ratio_relative(ratio, true).unwrap();
                reusable.set_resample_ratio_relative(ratio, true).unwrap();
                let expected = reference.process(&input, None).unwrap();
                let (used, written) = reusable.process_into_buffer(&input, &mut output, None).unwrap();
                assert_eq!(used, input[0].len());
                for channel in 0..2 {
                    assert_eq!(expected[channel].as_slice(), &output[channel][..written]);
                }
                if block == 50 { reference.reset(); reusable.reset(); }
            }
        }
    }
    const CAPACITY: usize = crate::rtp::RATE as usize * 60 / 1000;
    const TARGET: usize = crate::rtp::RATE as usize * 10 / 1000;
    const TARGET_MAX: usize = crate::rtp::RATE as usize * 24 / 1000;
    fn source() -> Loopback {
        Loopback {
            state: Arc::new(Mutex::new(State {
                frames: VecDeque::new(),
                capacity: CAPACITY,
                target: TARGET,
                target_min: TARGET,
                learned_floor: TARGET,
                target_max: TARGET_MAX,
                rate: crate::rtp::RATE,
                last_capture_qpc_ns: 0,
                stable_packets: 0,
                audio_polish: false,
                dither: TpdfDither::new(0x9E37_79B9_7F4A_7C15),
                last_sample: (0.0, 0.0),
                in_underrun: false,
                fade_in_remaining: 0,
                error: None,
                metrics: Metrics::default(),
                histogram: AgeHistogram::default(),
            })),
            stop: Arc::new(AtomicBool::new(false)),
            worker: None,
        }
    }
    #[test]
    fn choose_shared_period_selects_low_latency_aligned_period() {
        assert_eq!(choose_shared_period(480, 48, 96, 480, 48000), 96);
        assert_eq!(choose_shared_period(480, 48, 48, 480, 48000), 96);
        assert_eq!(choose_shared_period(480, 64, 80, 480, 48000), 128);
        assert_eq!(choose_shared_period(480, 48, 480, 480, 48000), 480);
        assert_eq!(choose_shared_period(441, 0, 0, 441, 44100), 441);
    }
    #[test]
    fn choose_resampler_chunk_matches_low_latency_period_and_caps_large_period() {
        assert_eq!(choose_resampler_chunk(48000, 128), 128);
        assert_eq!(choose_resampler_chunk(48000, 240), 240);
        assert_eq!(choose_resampler_chunk(48000, 480), 240);
        assert_eq!(choose_resampler_chunk(44800, 448), 224);
        assert_eq!(choose_resampler_chunk(44100, 441), 147);
        assert_eq!(choose_resampler_chunk(96000, 960), 240);
        assert_eq!(choose_resampler_chunk(48000, 0), 192);
        assert_eq!(choose_resampler_chunk(44100, 160), 160);
    }
    #[test]
    fn choose_min_target_frames_scales_with_wasapi_period() {
        assert_eq!(choose_min_target_frames(48000, 128), 480);
        assert_eq!(choose_min_target_frames(48000, 480), 480 + FRAMES / 2);
        assert_eq!(choose_min_target_frames(48000, 0), 480);
        assert_eq!(choose_min_target_frames(44100, 441), 441 + FRAMES / 2);
    }
    #[test]
    fn silence_without_recent_capture_does_not_raise_target() {
        let source = source();
        let initial = source.state.lock().unwrap().target;
        for _ in 0..10 {
            let _ = source.packet(0.1).unwrap();
        }
        assert_eq!(source.state.lock().unwrap().target, initial);
        assert_eq!(source.metrics().real_underruns, 0);
        assert_eq!(source.metrics().underrun_packets, 10);
    }
    #[test]
    fn active_underrun_raises_target_and_stable_playback_decays_it() {
        let source = source();
        let initial = source.state.lock().unwrap().target;
        let step_1ms = (crate::rtp::RATE as usize / 1000).max(1);
        let step_2ms = (crate::rtp::RATE as usize / 500).max(1);
        source.state.lock().unwrap().last_capture_qpc_ns = qpc_ns();
        let _ = source.packet(0.1).unwrap();
        let after_one = source.state.lock().unwrap().target;
        let locked_floor = source.state.lock().unwrap().learned_floor;
        assert_eq!(after_one, initial + step_2ms);
        assert_eq!(locked_floor, initial + step_1ms);

        // Simulate 12000 consecutive clean packets (~90s) while capture is active.
        let feed_clean_decay = || {
            {
                let mut s = source.state.lock().unwrap();
                s.stable_packets = 11_999;
                s.last_capture_qpc_ns = qpc_ns();
                for _ in 0..FRAMES {
                    s.push_frame(Frame {
                        left: 0.1,
                        right: 0.1,
                        qpc: qpc_ns(),
                    });
                }
            }
            let _ = source.packet(0.1).unwrap();
        };
        feed_clean_decay();
        let decayed = source.state.lock().unwrap().target;
        assert_eq!(decayed, locked_floor, "decayed={decayed} floor={locked_floor}");

        // Further clean windows must not decay below the learned floor.
        feed_clean_decay();
        assert_eq!(source.state.lock().unwrap().target, locked_floor);

        source.state.lock().unwrap().last_capture_qpc_ns = qpc_ns();
        for _ in 0..20 {
            let _ = source.packet(0.1).unwrap();
        }
        let raised = source.state.lock().unwrap().target;
        assert!(raised > initial);
        assert_eq!(raised, TARGET_MAX);
        assert_eq!(source.metrics().real_underruns, 21);
    }
    #[test]
    fn histogram_tracks_full_window_p95_across_spikes() {
        let mut h = AgeHistogram::default();
        for _ in 0..19000 {
            h.record(12.0);
        }
        for _ in 0..1000 {
            h.record(48.0);
        }
        let p95 = h.take_p95().unwrap();
        assert!((11.5..=13.0).contains(&p95), "p95={p95}");
        // Even if the spike is strictly above 95th percentile, a 6% spike pushes p95 up.
        for _ in 0..18000 {
            h.record(12.0);
        }
        for _ in 0..2000 {
            h.record(48.0);
        }
        let p95_spike = h.take_p95().unwrap();
        assert!((47.5..=48.5).contains(&p95_spike), "p95_spike={p95_spike}");
    }
    #[test]
    fn underrun_pads_silence_and_can_resume_audio() {
        let source = source();
        assert!(source.packet(0.1).unwrap().0.iter().all(|b| *b == 0));
        assert_eq!(source.metrics().underrun_packets, 1);
        for _ in 0..FRAMES {
            source.state.lock().unwrap().push_frame(Frame {
                left: 0.01,
                right: 0.01,
                qpc: qpc_ns(),
            });
        }
        assert!(source.packet(0.1).unwrap().0.iter().any(|b| *b != 0));
        assert_eq!(source.metrics().underrun_packets, 1);
    }
    #[test]
    fn trim_to_target_keeps_full_target_cushion_even_with_aged_timestamps() {
        let source = source();
        let old_qpc = qpc_ns().saturating_sub(30_000_000);
        {
            let mut s = source.state.lock().unwrap();
            for _ in 0..(TARGET + 500) {
                s.push_frame(Frame {
                    left: 0.2,
                    right: -0.2,
                    qpc: old_qpc,
                });
            }
        }
        source.trim_to_target();
        assert_eq!(source.state.lock().unwrap().frames.len(), TARGET);
        assert_eq!(source.metrics().dropped_frames, 0);
        let _ = source.packet(1.0).unwrap();
        assert_eq!(source.metrics().underrun_packets, 0);

        // When queue is below target with aged timestamps, trim_to_target must not drop anything.
        {
            let mut s = source.state.lock().unwrap();
            s.frames.clear();
            for _ in 0..100 {
                s.push_frame(Frame {
                    left: 0.1,
                    right: 0.1,
                    qpc: old_qpc,
                });
            }
        }
        source.trim_to_target();
        assert_eq!(source.state.lock().unwrap().frames.len(), 100);
        assert_eq!(source.metrics().dropped_frames, 0);
    }
    #[test]
    fn overflow_and_scheduler_recovery_drop_old_frames_without_failure() {
        let source = source();
        {
            let mut s = source.state.lock().unwrap();
            for _ in 0..CAPACITY + 100 {
                s.push_frame(Frame {
                    left: 0.01,
                    right: 0.01,
                    qpc: 0,
                });
            }
            assert_eq!(s.frames.len(), CAPACITY);
        }
        assert_eq!(source.metrics().dropped_frames, 100);
        source.discard_stale();
        assert_eq!(source.metrics().dropped_frames, (CAPACITY + 100) as u64);
        assert!(source.packet(0.1).unwrap().0.iter().all(|b| *b == 0));
        assert_eq!(source.metrics().underrun_packets, 1);
    }
    #[test]
    fn validate_capture_format_checks_bounds() {
        assert!(validate_capture_format(2, 48000, 3, 32, 8).is_ok());
        assert!(validate_capture_format(2, 44100, 1, 16, 4).is_ok());
        assert!(validate_capture_format(2, 44100, 1, 24, 6).is_ok());
        assert!(validate_capture_format(8, 192000, 1, 32, 32).is_ok());
        assert!(validate_capture_format(0, 48000, 3, 32, 8).is_err());
        assert!(validate_capture_format(9, 48000, 3, 32, 36).is_err());
        assert!(validate_capture_format(2, 4000, 3, 32, 8).is_err());
        assert!(validate_capture_format(2, 48000, 3, 16, 4).is_err());
        assert!(validate_capture_format(2, 48000, 1, 8, 2).is_err());
        assert!(validate_capture_format(2, 48000, 3, 32, 4).is_err());
    }
    #[test]
    fn wait_startup_does_not_hang_on_stuck_worker_or_cancel() {
        let stop_stuck = Arc::new(AtomicBool::new(false));
        let (tx_stuck, rx_stuck) = mpsc::sync_channel::<std::result::Result<(), String>>(1);
        let (done_tx, done_rx) = mpsc::sync_channel::<()>(1);
        let (release_tx, release_rx) = mpsc::channel::<()>();
        let worker = thread::spawn(move || {
            let _done = SignalOnDrop(done_tx);
            let _ = release_rx.recv_timeout(Duration::from_secs(5));
            drop(tx_stuck);
        });
        let started = Instant::now();
        let res = wait_startup(
            &rx_stuck,
            &done_rx,
            &stop_stuck,
            worker,
            None,
            Duration::from_millis(60),
        );
        assert!(res.is_err());
        assert!(stop_stuck.load(Ordering::Acquire));
        assert!(started.elapsed() < Duration::from_secs(2));
        let _ = release_tx.send(());

        let stop_cancel = Arc::new(AtomicBool::new(false));
        let (tx_cancel, rx_cancel) = mpsc::sync_channel::<std::result::Result<(), String>>(1);
        let (done_tx2, done_rx2) = mpsc::sync_channel::<()>(1);
        let cancel = Cancellation::default();
        let cancel_worker = stop_cancel.clone();
        let worker2 = thread::spawn(move || {
            let _done = SignalOnDrop(done_tx2);
            while !cancel_worker.load(Ordering::Acquire) {
                thread::sleep(Duration::from_millis(10));
            }
            drop(tx_cancel);
        });
        cancel.cancel();
        let res2 = wait_startup(
            &rx_cancel,
            &done_rx2,
            &stop_cancel,
            worker2,
            Some(&cancel),
            Duration::from_secs(3),
        );
        assert!(res2.is_err());
        assert!(stop_cancel.load(Ordering::Acquire));
    }
    #[test]
    fn downmix_to_stereo_preserves_stereo_mono_and_surround_channels() {
        assert_eq!(downmix_to_stereo(&[0.4]), (0.4, 0.4));
        assert_eq!(downmix_to_stereo(&[0.25, -0.75]), (0.25, -0.75));
        // 4.0 quad folds rear channels into corresponding sides
        let (ql, qr) = downmix_to_stereo(&[0.0, 0.0, 1.0, 0.0]);
        assert!(ql > 0.3 && qr == 0.0);
        // 5.1 preserves center dialogue on both channels and LFE gently
        let (cl, cr) = downmix_to_stereo(&[0.0, 0.0, 1.0, 0.0, 0.0, 0.0]);
        assert!((cl - cr).abs() < 1e-6 && cl > 0.3);
        let (ll, lr) = downmix_to_stereo(&[0.0, 0.0, 0.0, 1.0, 0.0, 0.0]);
        assert!((ll - lr).abs() < 1e-6 && ll > 0.1 && ll < 0.25);
        // 7.1 folds side and back surrounds without losing them
        let (sl, sr) = downmix_to_stereo(&[0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0]);
        assert!(sl > 0.2 && sr == 0.0);
    }
    #[test]
    fn soft_limit_is_linear_below_knee_and_smoothly_saturates_overshoots() {
        assert_eq!(soft_limit(0.5), 0.5);
        assert_eq!(soft_limit(-0.98), -0.98);
        assert_eq!(soft_limit(f32::NAN), 0.0);
        let over = soft_limit(1.01);
        assert!(over > 0.98 && over < 1.01);
        assert_eq!(soft_limit(1.5), 1.0);
        assert_eq!(soft_limit(-1.5), -1.0);
    }
    #[test]
    fn tpdf_dither_is_unbiased_within_one_lsb_and_silent_on_zero() {
        let mut d = TpdfDither::new(0x1234_5678);
        let mut sum = 0.0f64;
        for _ in 0..20_000 {
            let v = d.next_lsb();
            assert!((-1.0..=1.0).contains(&v));
            sum += f64::from(v);
        }
        assert!((sum / 20_000.0).abs() < 0.03);
        let source = source();
        source.state.lock().unwrap().audio_polish = true;
        let (pcm, _) = source.packet(1.0).unwrap();
        assert!(pcm.iter().all(|&b| b == 0));
    }
    #[test]
    fn underrun_and_discard_stale_apply_click_free_fades_when_polished() {
        let source = source();
        let now = qpc_ns();
        {
            let mut s = source.state.lock().unwrap();
            s.audio_polish = true;
            for _ in 0..10 {
                s.push_frame(Frame { left: 0.8, right: -0.8, qpc: now });
            }
        }
        let (pcm, _) = source.packet(1.0).unwrap();
        let samples: Vec<i16> = pcm.chunks_exact(2).map(|b| i16::from_be_bytes([b[0], b[1]])).collect();
        // Frame 10 starts fading out from ~26214 instead of snapping straight to 0.
        assert!(samples[20] > 20_000 && samples[20] < 26_214);
        assert!(samples[20 + 62] == 0);
        // Recovery from underrun ramps smoothly back up instead of snapping to full amplitude.
        {
            let mut s = source.state.lock().unwrap();
            for _ in 0..FRAMES {
                s.push_frame(Frame { left: 0.8, right: -0.8, qpc: now });
            }
        }
        let (rec, _) = source.packet(1.0).unwrap();
        let rec_samples: Vec<i16> = rec.chunks_exact(2).map(|b| i16::from_be_bytes([b[0], b[1]])).collect();
        assert!(rec_samples[0].abs() < 2_500);
        assert!(rec_samples[64] > 24_000);
        // discard_stale crossfades kept frames from last_sample instead of leaving a step edge.
        {
            let mut s = source.state.lock().unwrap();
            for _ in 0..CAPACITY {
                s.push_frame(Frame { left: -0.6, right: -0.6, qpc: qpc_ns() });
            }
        }
        source.discard_stale();
        let first_kept = source.state.lock().unwrap().frames.front().copied().unwrap();
        assert!(first_kept.left > 0.0, "expected crossfade from positive anchor, got {}", first_kept.left);
    }
    #[test]
    fn drop_stops_running_worker_cleanly() {
        let stop = Arc::new(AtomicBool::new(false));
        let child_stop = stop.clone();
        let exited = Arc::new(AtomicBool::new(false));
        let child_exited = exited.clone();
        let worker = thread::spawn(move || {
            while !child_stop.load(Ordering::Acquire) {
                thread::sleep(Duration::from_millis(10));
            }
            child_exited.store(true, Ordering::Release);
        });
        let mut lb = source();
        lb.stop = stop;
        lb.worker = Some(worker);
        drop(lb);
        assert!(exited.load(Ordering::Acquire));
    }
}
