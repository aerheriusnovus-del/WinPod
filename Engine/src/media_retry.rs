//! Bounded recovery for a datagram rejected by the local nonblocking socket.
//! Keep original encrypted bytes; never change RTP timestamps or delay new media.
use serde::Serialize;
use std::{collections::VecDeque, io, time::{Duration, Instant}};

// Cover the useful playback budget, rather than discarding at 80 ms while
// a datagram could still arrive in time. Cap long-latency sessions as well.
const CAPACITY: usize = 48;
const MAX_AGE: Duration = Duration::from_millis(300);
const ARRIVAL_MARGIN: Duration = Duration::from_millis(20);

pub(crate) fn transient(error: &io::Error) -> bool {
    if matches!(
        error.kind(),
        io::ErrorKind::WouldBlock | io::ErrorKind::Interrupted | io::ErrorKind::OutOfMemory
    ) {
        return true;
    }
    #[cfg(windows)]
    if error.raw_os_error() == Some(10055) {
        return true;
    }
    #[cfg(not(windows))]
    if matches!(error.raw_os_error(), Some(105 | 55)) {
        return true;
    }
    false
}

#[derive(Default, Serialize)]
pub(crate) struct RetryStats {
    pub queued: u64,
    pub recovered: u64,
    pub expired: u64,
    pub overflow: u64,
    pub errors: u64,
    pub failed: u64,
}

struct Packet { bytes: Vec<u8>, expires: Instant }
#[derive(Default)]
pub(crate) struct MediaRetry {
    packets: VecDeque<Packet>,
    pub stats: RetryStats,
}
#[derive(Debug, PartialEq)]
pub(crate) enum RetryResult { Idle, Blocked, Progress, Sent }

impl MediaRetry {
    pub fn len(&self) -> usize { self.packets.len() }

    pub fn enqueue(&mut self, bytes: Vec<u8>, now: Instant, playback: Instant) {
        let expires = playback.checked_sub(ARRIVAL_MARGIN).unwrap_or(now).min(now + MAX_AGE);
        if expires <= now { self.stats.expired += 1; return; }
        while self.packets.front().is_some_and(|p| p.expires <= now) {
            self.packets.pop_front(); self.stats.expired += 1;
        }
        if self.packets.len() == CAPACITY {
            self.packets.pop_front(); self.stats.overflow += 1;
        }
        self.packets.push_back(Packet { bytes, expires });
        self.stats.queued += 1;
    }

    // Exactly one nonblocking attempt; caller owns the time and work budgets.
    pub fn service_one(&mut self, now: Instant,
        mut send: impl FnMut(&[u8]) -> io::Result<usize>) -> RetryResult {
        let Some(packet) = self.packets.front() else { return RetryResult::Idle; };
        if packet.expires <= now {
            self.packets.pop_front(); self.stats.expired += 1;
            return RetryResult::Progress;
        }
        match send(&packet.bytes) {
            Ok(n) if n == packet.bytes.len() => {
                self.packets.pop_front(); self.stats.recovered += 1;
                RetryResult::Sent
            }
            Err(error) if transient(&error) => {
                self.stats.errors += 1;
                RetryResult::Blocked
            }
            _ => {
                self.packets.pop_front(); self.stats.failed += 1;
                RetryResult::Progress
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn would_block_preserves_exact_datagram_then_recovers_once() {
        let now = Instant::now(); let mut q = MediaRetry::default();
        q.enqueue(vec![0x80, 0x60, 0xff, 0, 7], now, now + Duration::from_millis(200));
        assert_eq!(q.service_one(now, |_| Err(io::ErrorKind::WouldBlock.into())), RetryResult::Blocked);
        assert_eq!(q.len(), 1);
        assert_eq!(q.service_one(now + Duration::from_millis(2), |bytes| {
            assert_eq!(bytes, &[0x80, 0x60, 0xff, 0, 7]); Ok(bytes.len())
        }), RetryResult::Sent);
        assert_eq!(q.service_one(now, |_| panic!("duplicate send")), RetryResult::Idle);
        assert_eq!(q.stats.recovered, 1);
    }
    #[test]
    fn prolonged_congestion_expires_instead_of_accumulating_latency() {
        let now = Instant::now(); let mut q = MediaRetry::default();
        q.enqueue(vec![1], now, now + Duration::from_millis(500));
        assert_eq!(q.service_one(now + MAX_AGE, |_| panic!("expired packet sent")), RetryResult::Progress);
        assert_eq!(q.len(), 0); assert_eq!(q.stats.expired, 1);
    }
    #[test]
    fn wsaenobufs_is_transient_and_recovers() {
        let now = Instant::now();
        let mut q = MediaRetry::default();
        q.enqueue(vec![0x80, 0x60, 0x01, 0x02, 0x03], now, now + Duration::from_millis(240));
        let err = if cfg!(windows) {
            io::Error::from_raw_os_error(10055)
        } else {
            io::Error::from(io::ErrorKind::OutOfMemory)
        };
        assert!(transient(&err));
        assert_eq!(q.service_one(now, |_| Err(io::Error::from_raw_os_error(err.raw_os_error().unwrap_or(10055)))), RetryResult::Blocked);
        assert_eq!(q.len(), 1);
        assert_eq!(q.service_one(now + Duration::from_millis(4), |bytes| {
            assert_eq!(bytes, &[0x80, 0x60, 0x01, 0x02, 0x03]);
            Ok(bytes.len())
        }), RetryResult::Sent);
        assert_eq!(q.len(), 0);
        assert_eq!(q.stats.recovered, 1);
        assert_eq!(q.stats.errors, 1);
    }
    #[test]
    fn low_latency_playback_deadline_takes_precedence() {
        let now = Instant::now(); let mut q = MediaRetry::default();
        q.enqueue(vec![1], now, now + Duration::from_millis(25));
        assert_eq!(q.service_one(now + Duration::from_millis(5), |_| panic!("too late")), RetryResult::Progress);
        q.enqueue(vec![2], now, now + Duration::from_millis(5));
        assert_eq!(q.len(), 0); assert_eq!(q.stats.expired, 2);
    }
    #[test]
    fn queue_is_bounded_and_retains_newer_audio() {
        let now = Instant::now(); let mut q = MediaRetry::default();
        let total = CAPACITY + 8;
        for i in 0..total { q.enqueue(vec![i as u8], now, now + Duration::from_millis(200)); }
        assert_eq!(q.len(), CAPACITY); assert_eq!(q.stats.overflow, (total - CAPACITY) as u64);
        q.service_one(now, |bytes| { assert_eq!(bytes, &[(total - CAPACITY) as u8]); Ok(bytes.len()) });
    }
    #[test]
    fn permanent_errors_and_partial_datagrams_do_not_retry_forever() {
        let now = Instant::now(); let mut q = MediaRetry::default();
        for i in 0..2 { q.enqueue(vec![i, 1], now, now + Duration::from_millis(200)); }
        assert_eq!(q.service_one(now, |_| Err(io::ErrorKind::ConnectionReset.into())), RetryResult::Progress);
        assert_eq!(q.service_one(now, |_| Ok(1)), RetryResult::Progress);
        assert_eq!(q.len(), 0); assert_eq!(q.stats.failed, 2);
    }
    #[test]
    fn datagram_older_than_80ms_can_recover_within_160ms_playback_budget() {
        let now = Instant::now(); let mut q = MediaRetry::default();
        q.enqueue(vec![7], now, now + Duration::from_millis(160));
        assert_eq!(q.service_one(now + Duration::from_millis(100), |bytes| {
            assert_eq!(bytes, &[7]); Ok(bytes.len())
        }), RetryResult::Sent);
        q.enqueue(vec![8], now, now + Duration::from_millis(160));
        assert_eq!(q.service_one(now + Duration::from_millis(140), |_| panic!("playback margin violated")), RetryResult::Progress);
        assert_eq!(q.stats.recovered, 1); assert_eq!(q.stats.expired, 1);
    }
    #[test]
    fn transient_210ms_burst_recovers_only_packets_with_remaining_deadline() {
        let start = Instant::now(); let mut q = MediaRetry::default();
        for n in 0..26u8 {
            let now = start + Duration::from_millis(u64::from(n) * 8);
            q.enqueue(vec![n], now, now + Duration::from_millis(160));
            q.service_one(now, |_| Err(io::ErrorKind::WouldBlock.into()));
        }
        let mut sent = Vec::new();
        // At most four attempts per service pass, two milliseconds apart.
        for pass in 0..8 {
            let now = start + Duration::from_millis(210 + pass * 2);
            for _ in 0..4 {
                match q.service_one(now, |bytes| {
                    let deadline = start + Duration::from_millis(u64::from(bytes[0]) * 8 + 160);
                    assert!(now + ARRIVAL_MARGIN < deadline);
                    sent.push(bytes[0]); Ok(bytes.len())
                }) {
                    RetryResult::Idle => break,
                    _ => {}
                }
            }
        }
        assert_eq!(sent, (9..26u8).collect::<Vec<_>>());
        assert_eq!(q.stats.recovered, 17); assert_eq!(q.stats.expired, 9);
        assert_eq!(q.stats.overflow, 0); assert_eq!(q.len(), 0);
    }
}
