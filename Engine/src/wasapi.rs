//! Hardware QPC timestamps, MMCSS Pro Audio priority, high-res waitable timers, and 1 ms timer resolution.
use std::{ffi::c_void, ptr, sync::OnceLock, time::Duration};
use windows::{
    Win32::{
        Foundation::HANDLE,
        System::{Performance::*, Threading::*},
    },
    core::w,
};

const PROCESS_POWER_THROTTLING_CURRENT_VERSION: u32 = 1;
const PROCESS_POWER_THROTTLING_CLASS: u32 = 4;
const PROCESS_POWER_THROTTLING_EXECUTION_SPEED: u32 = 0x0000_0001;
const PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION: u32 = 0x0000_0004;
const CREATE_WAITABLE_TIMER_HIGH_RESOLUTION: u32 = 0x0000_0002;
const TIMER_ALL_ACCESS: u32 = 0x001F_0003;
const INFINITE: u32 = 0xFFFF_FFFF;

#[repr(C)]
struct ProcessPowerThrottlingState {
    version: u32,
    control_mask: u32,
    state_mask: u32,
}

#[link(name = "winmm")]
unsafe extern "system" {
    fn timeBeginPeriod(uPeriod: u32) -> u32;
    fn timeEndPeriod(uPeriod: u32) -> u32;
}

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetCurrentProcess() -> *mut c_void;
    fn SetProcessInformation(
        h_process: *mut c_void,
        process_information_class: u32,
        process_information: *const c_void,
        process_information_size: u32,
    ) -> i32;
    fn CreateWaitableTimerExW(
        lp_timer_attributes: *const c_void,
        lp_timer_name: *const u16,
        dw_flags: u32,
        dw_desired_access: u32,
    ) -> *mut c_void;
    fn SetWaitableTimer(
        h_timer: *mut c_void,
        lp_due_time: *const i64,
        l_period: i32,
        pfn_completion_routine: *const c_void,
        lp_arg_to_completion_routine: *const c_void,
        f_resume: i32,
    ) -> i32;
    fn WaitForSingleObject(h_handle: *mut c_void, dw_milliseconds: u32) -> u32;
    fn CloseHandle(h_object: *mut c_void) -> i32;
}

fn set_power_throttling_disabled(disabled: bool) {
    let state = ProcessPowerThrottlingState {
        version: PROCESS_POWER_THROTTLING_CURRENT_VERSION,
        control_mask: if disabled {
            PROCESS_POWER_THROTTLING_EXECUTION_SPEED
                | PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION
        } else {
            0
        },
        state_mask: 0,
    };
    unsafe {
        let _ = SetProcessInformation(
            GetCurrentProcess(),
            PROCESS_POWER_THROTTLING_CLASS,
            (&state as *const ProcessPowerThrottlingState).cast::<c_void>(),
            std::mem::size_of::<ProcessPowerThrottlingState>() as u32,
        );
    }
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
        set_power_throttling_disabled(true);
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
        set_power_throttling_disabled(false);
    }
}

pub struct HighResWaiter(Option<*mut c_void>);

unsafe impl Send for HighResWaiter {}

impl Default for HighResWaiter {
    fn default() -> Self {
        Self::new()
    }
}

impl HighResWaiter {
    pub fn new() -> Self {
        let handle = unsafe {
            CreateWaitableTimerExW(
                ptr::null(),
                ptr::null(),
                CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
                TIMER_ALL_ACCESS,
            )
        };
        Self(if handle.is_null() { None } else { Some(handle) })
    }

    pub fn sleep(&self, duration: Duration) {
        if duration.is_zero() {
            return;
        }
        if let Some(handle) = self.0
            && duration >= Duration::from_micros(100)
        {
            let due_100ns: i64 = -((duration.as_nanos() / 100).max(1) as i64);
            if unsafe {
                SetWaitableTimer(handle, &due_100ns, 0, ptr::null(), ptr::null(), 0)
            } != 0
            {
                let _ = unsafe { WaitForSingleObject(handle, INFINITE) };
                return;
            }
        }
        std::thread::sleep(duration);
    }
}

impl Drop for HighResWaiter {
    fn drop(&mut self) {
        if let Some(handle) = self.0.take() {
            let _ = unsafe { CloseHandle(handle) };
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Instant;

    #[test]
    fn high_res_waiter_wakes_promptly() {
        let _timer = TimerResolution::new();
        let waiter = HighResWaiter::new();
        let start = Instant::now();
        waiter.sleep(Duration::from_millis(2));
        let elapsed = start.elapsed();
        assert!(elapsed < Duration::from_millis(50), "elapsed={elapsed:?}");
    }
}
