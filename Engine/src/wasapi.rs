//! Hardware QPC timestamps, MMCSS Pro Audio priority, and 1 ms Windows timer resolution.
use std::sync::OnceLock;
use windows::{
    Win32::{
        Foundation::HANDLE,
        System::{Performance::*, Threading::*},
    },
    core::w,
};

#[link(name = "winmm")]
unsafe extern "system" {
    fn timeBeginPeriod(uPeriod: u32) -> u32;
    fn timeEndPeriod(uPeriod: u32) -> u32;
}

pub fn qpc_ns() -> u64 {
    static FREQUENCY: OnceLock<i64> = OnceLock::new();
    let frequency = *FREQUENCY.get_or_init(|| {
        let mut frequency = 0;
        unsafe {
            QueryPerformanceFrequency(&mut frequency).expect("QPF");
        }
        frequency
    });
    let mut count = 0;
    unsafe {
        QueryPerformanceCounter(&mut count).expect("QPC");
    }
    (count as u128 * 1_000_000_000 / frequency as u128) as u64
}

pub struct Mmcss(Option<HANDLE>);

impl Default for Mmcss {
    fn default() -> Self {
        Self::new()
    }
}

impl Mmcss {
    pub fn new() -> Self {
        let mut index = 0;
        Self(unsafe { AvSetMmThreadCharacteristicsW(w!("Pro Audio"), &mut index) }.ok())
    }
}

impl Drop for Mmcss {
    fn drop(&mut self) {
        if let Some(h) = self.0.take() {
            unsafe {
                let _ = AvRevertMmThreadCharacteristics(h);
            }
        }
    }
}

pub struct TimerResolution(bool);

impl Default for TimerResolution {
    fn default() -> Self {
        Self::new()
    }
}

impl TimerResolution {
    pub fn new() -> Self {
        Self(unsafe { timeBeginPeriod(1) } == 0)
    }
}

impl Drop for TimerResolution {
    fn drop(&mut self) {
        if self.0 {
            unsafe {
                let _ = timeEndPeriod(1);
            }
        }
    }
}
