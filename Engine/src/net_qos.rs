//! Best-effort Windows qWAVE (WMM / DSCP) traffic classification for real-time audio and PTP.
//! Fails silently when qWAVE is unavailable so streaming never depends on QoS policy support.

#[derive(Clone, Copy, Debug)]
#[repr(u32)]
pub enum TrafficClass {
    AudioVideo = 3,
    Voice = 4,
    Control = 5,
}

#[cfg(windows)]
mod imp {
    use super::TrafficClass;
    use std::ffi::c_void;
    use std::net::{SocketAddr, TcpStream, UdpSocket};
    use std::os::windows::io::AsRawSocket;
    use std::ptr;
    use std::sync::OnceLock;

    const QOS_NON_ADAPTIVE_FLOW: u32 = 0x0000_0002;
    const AF_INET: u16 = 2;

    #[repr(C)]
    struct QosVersion {
        major: u16,
        minor: u16,
    }

    #[repr(C)]
    struct SockAddrIn {
        family: u16,
        port: u16,
        addr: [u8; 4],
        zero: [u8; 8],
    }

    type QosCreateHandleFn = unsafe extern "system" fn(*const QosVersion, *mut *mut c_void) -> i32;
    type QosCloseHandleFn = unsafe extern "system" fn(*mut c_void) -> i32;
    type QosAddSocketToFlowFn =
        unsafe extern "system" fn(*mut c_void, usize, *const SockAddrIn, u32, u32, *mut u32) -> i32;
    type QosRemoveSocketFromFlowFn =
        unsafe extern "system" fn(*mut c_void, usize, u32, u32) -> i32;

    struct QwaveApi {
        create_handle: QosCreateHandleFn,
        close_handle: QosCloseHandleFn,
        add_socket: QosAddSocketToFlowFn,
        remove_socket: QosRemoveSocketFromFlowFn,
    }

    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn LoadLibraryW(lp_lib_file_name: *const u16) -> *mut c_void;
        fn GetProcAddress(h_module: *mut c_void, lp_proc_name: *const u8) -> *const c_void;
    }

    fn qwave() -> Option<&'static QwaveApi> {
        static API: OnceLock<Option<QwaveApi>> = OnceLock::new();
        API.get_or_init(|| unsafe {
            let name: Vec<u16> = "qwave.dll\0".encode_utf16().collect();
            let module = LoadLibraryW(name.as_ptr());
            if module.is_null() {
                return None;
            }
            let create = GetProcAddress(module, b"QOSCreateHandle\0".as_ptr());
            let close = GetProcAddress(module, b"QOSCloseHandle\0".as_ptr());
            let add = GetProcAddress(module, b"QOSAddSocketToFlow\0".as_ptr());
            let remove = GetProcAddress(module, b"QOSRemoveSocketFromFlow\0".as_ptr());
            if create.is_null() || close.is_null() || add.is_null() || remove.is_null() {
                return None;
            }
            Some(QwaveApi {
                create_handle: std::mem::transmute::<*const c_void, QosCreateHandleFn>(create),
                close_handle: std::mem::transmute::<*const c_void, QosCloseHandleFn>(close),
                add_socket: std::mem::transmute::<*const c_void, QosAddSocketToFlowFn>(add),
                remove_socket: std::mem::transmute::<*const c_void, QosRemoveSocketFromFlowFn>(
                    remove,
                ),
            })
        })
        .as_ref()
    }

    pub struct QosFlow {
        handle: *mut c_void,
        socket: usize,
        flow_id: u32,
    }

    // QWAVE handles are safe to drop from the owning worker thread.
    unsafe impl Send for QosFlow {}

    impl Drop for QosFlow {
        fn drop(&mut self) {
            if let Some(api) = qwave() {
                unsafe {
                    let _ = (api.remove_socket)(self.handle, self.socket, self.flow_id, 0);
                    let _ = (api.close_handle)(self.handle);
                }
            }
        }
    }

    fn qwave_enabled() -> bool {
        std::env::var("AIRTOSS_ENABLE_QWAVE").ok().as_deref() == Some("1")
        || std::env::var("WINPOD_ENABLE_QWAVE").ok().as_deref() == Some("1")
    }

    fn attach_raw(socket: usize, dest: Option<&SockAddrIn>, class: TrafficClass) -> Option<QosFlow> {
        if !qwave_enabled() {
            return None;
        }
        let api = qwave()?;
        let version = QosVersion { major: 1, minor: 0 };
        let mut handle: *mut c_void = ptr::null_mut();
        if unsafe { (api.create_handle)(&version, &mut handle) } == 0 || handle.is_null() {
            return None;
        }
        let mut flow_id: u32 = 0;
        let dest_ptr = dest.map_or(ptr::null(), |d| d as *const SockAddrIn);
        let ok = unsafe {
            (api.add_socket)(
                handle,
                socket,
                dest_ptr,
                class as u32,
                QOS_NON_ADAPTIVE_FLOW,
                &mut flow_id,
            )
        };
        if ok == 0 {
            unsafe {
                let _ = (api.close_handle)(handle);
            }
            return None;
        }
        Some(QosFlow {
            handle,
            socket,
            flow_id,
        })
    }

    pub fn attach_connected_udp(socket: &UdpSocket, class: TrafficClass) -> Option<QosFlow> {
        attach_raw(socket.as_raw_socket() as usize, None, class)
    }

    pub fn attach_connected_tcp(socket: &TcpStream, class: TrafficClass) -> Option<QosFlow> {
        attach_raw(socket.as_raw_socket() as usize, None, class)
    }

    pub fn attach_udp_peer(
        socket: &UdpSocket,
        peer: SocketAddr,
        class: TrafficClass,
    ) -> Option<QosFlow> {
        let SocketAddr::V4(v4) = peer else {
            return None;
        };
        let dest = SockAddrIn {
            family: AF_INET,
            port: v4.port().to_be(),
            addr: v4.ip().octets(),
            zero: [0; 8],
        };
        attach_raw(socket.as_raw_socket() as usize, Some(&dest), class)
    }
}

#[cfg(not(windows))]
mod imp {
    use super::TrafficClass;
    use std::net::{SocketAddr, TcpStream, UdpSocket};

    pub struct QosFlow;

    pub fn attach_connected_udp(_socket: &UdpSocket, _class: TrafficClass) -> Option<QosFlow> {
        None
    }

    pub fn attach_connected_tcp(_socket: &TcpStream, _class: TrafficClass) -> Option<QosFlow> {
        None
    }

    pub fn attach_udp_peer(
        _socket: &UdpSocket,
        _peer: SocketAddr,
        _class: TrafficClass,
    ) -> Option<QosFlow> {
        None
    }
}

pub use imp::{QosFlow, attach_connected_tcp, attach_connected_udp, attach_udp_peer};

#[cfg(test)]
mod tests {
    use super::*;
    use std::net::{TcpListener, TcpStream, UdpSocket};

    #[test]
    fn qos_flow_attaches_or_degrades_safely_on_loopback() {
        let server_udp = UdpSocket::bind("127.0.0.1:0").unwrap();
        let peer_addr = server_udp.local_addr().unwrap();

        let client_udp = UdpSocket::bind("127.0.0.1:0").unwrap();
        let unconnected_flow = attach_udp_peer(&client_udp, peer_addr, TrafficClass::Voice);
        client_udp.connect(peer_addr).unwrap();
        let connected_flow = attach_connected_udp(&client_udp, TrafficClass::AudioVideo);

        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let tcp_addr = listener.local_addr().unwrap();
        let tcp_client = TcpStream::connect(tcp_addr).unwrap();
        let tcp_flow = attach_connected_tcp(&tcp_client, TrafficClass::Control);

        if std::env::var("AIRTOSS_ENABLE_QWAVE").ok().as_deref() != Some("1")
        && std::env::var("WINPOD_ENABLE_QWAVE").ok().as_deref() != Some("1") {
            assert!(unconnected_flow.is_none());
            assert!(connected_flow.is_none());
            assert!(tcp_flow.is_none());
        }
    }
}
