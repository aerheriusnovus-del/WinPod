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
    pub capture_frames: u64,
    pub max_queue_age_ms: f64,
    pub capture_to_send_p95_ms: Option<f64>,
    pub last_audio_qpc_ns: u64,
    pub input_rate: u32,
}
struct State {
    frames: VecDeque<Frame>,
    capacity: usize,
    target: usize,
    error: Option<String>,
    metrics: Metrics,
    ages: VecDeque<f64>,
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
        let target = rate as usize * 20 / 1000;
        let state = Arc::new(Mutex::new(State {
            frames: VecDeque::with_capacity(capacity),
            capacity,
            target,
            error: None,
            metrics: Metrics::default(),
            ages: VecDeque::with_capacity(4000),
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
        let mut underrun = false;
        {
            let mut s = lock_state(&self.state);
            if let Some(e) = &s.error { anyhow::bail!("capture stopped: {e}"); }
            for frame in &mut frames {
                if let Some(value) = s.frames.pop_front() {
                    *frame = value;
                } else {
                    underrun = true;
                }
            }
        }
        // Convert outside the capture lock, into the sender's reusable buffer.
        let mut marker = None;
        let mut last_audio = None;
        let mut ages = [0.0f64; FRAMES];
        let mut max_age = 0.0f64;
        for (i, frame) in frames.iter().enumerate() {
            if frame.left.abs().max(frame.right.abs()) > 0.004 {
                last_audio = Some(frame.qpc);
                marker.get_or_insert(frame.qpc);
            }
            let age = now.saturating_sub(frame.qpc) as f64 / 1e6;
            ages[i] = age;
            max_age = max_age.max(age);
            for (channel, sample) in [frame.left, frame.right].into_iter().enumerate() {
                let value = (sample * gain).clamp(-1.0, 1.0);
                let offset = i * 4 + channel * 2;
                out[offset..offset + 2].copy_from_slice(&((value * 32767.0).round() as i16).to_be_bytes());
            }
        }
        let mut s = lock_state(&self.state);
        if let Some(qpc) = last_audio { s.metrics.last_audio_qpc_ns = qpc; }
        s.metrics.max_queue_age_ms = s.metrics.max_queue_age_ms.max(max_age);
        for age in ages {
            if s.ages.len() == 4000 { s.ages.pop_front(); }
            s.ages.push_back(age);
        }
        if underrun {
            s.metrics.underrun_packets += 1;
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
        let cutoff = qpc_ns().saturating_sub(20_000_000);
        while s.frames.front().is_some_and(|frame| frame.qpc < cutoff) || s.frames.len() > s.target {
            s.frames.pop_front();
            s.metrics.dropped_frames += 1;
        }
    }
    pub fn metrics(&self) -> Metrics {
        let (mut metrics, mut ages) = {
            let s = lock_state(&self.state);
            (s.metrics.clone(), s.ages.iter().copied().collect::<Vec<_>>())
        };
        // Sorting diagnostics must not hold up capture or packet production.
        ages.sort_by(f64::total_cmp);
        metrics.capture_to_send_p95_ms = ages.get(ages.len() * 95 / 100).copied();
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
    // Prefer the shared engine period; fall back to documented shared initialization.
    let initialized = if let Ok(client3) = client.cast::<IAudioClient3>() {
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
        .and_then(|_| unsafe { client3.InitializeSharedAudioStream(flags, default, pointer, None) })
    } else {
        Err(windows::core::Error::from_hresult(windows::core::HRESULT(
            -1,
        )))
    };
    let initialized = initialized.or_else(|_| unsafe {
        client.Initialize(AUDCLNT_SHAREMODE_SHARED, flags, 200_000, 0, pointer, None)
    });
    unsafe { CoTaskMemFree(Some(pointer.cast())) };
    initialized?;
    validate_capture_format(channels, rate, tag, bits, spec.nBlockAlign as usize)?;
    if stop.load(Ordering::Acquire) {
        return Ok(());
    }
    unsafe { client.SetEventHandle(event.0) }?;
    let reader: IAudioCaptureClient = unsafe { client.GetService() }?;
    let chunk = (rate / 100) as usize;
    let mut resampler = SincFixedIn::<f32>::new(
        stream_rate as f64 / rate as f64,
        1.001,
        SincInterpolationParameters {
            sinc_len: 64,
            f_cutoff: 0.9,
            interpolation: SincInterpolationType::Cubic,
            oversampling_factor: 128,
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
    lock_state(state).metrics.input_rate = rate;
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
            for i in 0..frames as usize {
                for (channel, input) in inputs.iter_mut().enumerate() {
                    let value = if silent || bytes.is_empty() {
                        0.0
                    } else {
                        let offset = i * spec.nBlockAlign as usize
                            + channel.min(channels - 1) * bits as usize / 8;
                        let b = &bytes[offset..offset + bits as usize / 8];
                        match (tag, bits) {
                            (3, 32) => f32::from_le_bytes(b.try_into().unwrap()),
                            (1, 16) => i16::from_le_bytes(b.try_into().unwrap()) as f32 / 32768.0,
                            (1, 24) => {
                                i32::from_le_bytes([0, b[0], b[1], b[2]]) as f32 / 2147483648.0
                            }
                            (1, 32) => {
                                i32::from_le_bytes(b.try_into().unwrap()) as f32 / 2147483648.0
                            }
                            _ => unreachable!(),
                        }
                    };
                    input.push_back(if value.is_finite() { value } else { 0.0 });
                }
                input_times.push_back(timestamp + i as u64 * 1_000_000_000 / rate as u64);
            }
            unsafe { reader.ReleaseBuffer(frames) }?;
            last_packet = Instant::now();
            lock_state(state).metrics.capture_frames += frames as u64;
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
            let make = || SincFixedIn::<f32>::new(
                44100.0 / rate as f64, 1.001,
                SincInterpolationParameters { sinc_len: 64, f_cutoff: 0.9,
                    interpolation: SincInterpolationType::Cubic, oversampling_factor: 128,
                    window: WindowFunction::BlackmanHarris2 },
                (rate / 100) as usize, 2).unwrap();
            let mut reference = make();
            let mut reusable = make();
            let mut output = reusable.output_buffer_allocate(true);
            let mut input = vec![vec![0.0f32; (rate / 100) as usize]; 2];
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
    const TARGET: usize = crate::rtp::RATE as usize * 20 / 1000;
    fn source() -> Loopback {
        Loopback {
            state: Arc::new(Mutex::new(State {
                frames: VecDeque::new(),
                capacity: CAPACITY,
                target: TARGET,
                error: None,
                metrics: Metrics::default(),
                ages: VecDeque::new(),
            })),
            stop: Arc::new(AtomicBool::new(false)),
            worker: None,
        }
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
