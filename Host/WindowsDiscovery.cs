using System.Collections.Concurrent;
using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using AirToss.Core;
namespace AirToss.Services;
// Windows DNS-SD callbacks are rooted statically; native context is an opaque token, never a GC pointer.
public sealed class WindowsDiscovery : IDiscoveryService
{
    private readonly object _sync = new();
    private readonly Dictionary<string, (ServiceRecord Record, DateTime Expires, DateTime ResolvedUtc)> _records = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _instances = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _lastAttemptUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (Operation Op, DateTime StartedUtc)> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Operation> _browsers = [];
    private System.Threading.Timer? _timer;
    private bool _disposed;
    private long _epoch;
    private uint _interfaceIndex;
    private string? _networkKey;
    private System.Threading.Timer? _networkTimer;
    public event Action<IReadOnlyList<Receiver>>? Changed;
    public event Action<string>? Failed;
    public void Start()
    {
        _networkTimer = new(_ => Restart(), null, Timeout.Infinite, Timeout.Infinite);
        NetworkChange.NetworkAddressChanged += NetworkChanged;
        Restart();
        _timer = new(_ => Refresh(), null, DiscoveryPolicy.RefreshInterval, DiscoveryPolicy.RefreshInterval);
    }
    private void NetworkChanged(object? sender, EventArgs args)
    {
        lock (_sync) { if (!_disposed) _networkTimer?.Change(300, Timeout.Infinite); }
    }
    // When exactly one LAN uplink is available, browse and resolve on that interface.
    // With multiple LANs, Windows DNS-SD can discover on all eligible interfaces.
    private static (uint Index, string Key) NetworkSelection()
    {
        try
        {
            var lan = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.SupportsMulticast &&
                    n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
                .Select(n => n.GetIPProperties())
                .Where(p => p.GatewayAddresses.Count > 0 && p.GetIPv4Properties() != null)
                .Select(p => (Index: (uint)p.GetIPv4Properties()!.Index, Addresses: string.Join(",", p.UnicastAddresses
                    .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).Select(a => a.Address.ToString()))))
                .Where(n => n.Addresses.Length > 0).OrderBy(n => n.Index).ToArray();
            return (lan.Length == 1 ? lan[0].Index : 0, string.Join("|", lan));
        }
        catch (NetworkInformationException) { return (0, ""); }
    }
    private void Restart()
    {
        Operation[] old;
        long epoch;
        uint interfaceIndex;
        var selected = NetworkSelection();
        lock (_sync)
        {
            if (_disposed) return;
            if (_networkKey == selected.Key && _browsers.Count > 0) return;
            _interfaceIndex = selected.Index;
            interfaceIndex = _interfaceIndex;
            _networkKey = selected.Key;
            epoch = ++_epoch;
            old = Operation.All.Values.Where(o => ReferenceEquals(o.Owner, this)).ToArray();
            _browsers.Clear();
            _records.Clear();
            _instances.Clear();
            _lastAttemptUtc.Clear();
            _pending.Clear();
        }
        // Cancel outside the cache lock: completion callbacks may need that lock.
        foreach (var operation in old) operation.Dispose();
        var created = new List<Operation>(2);
        lock (_sync)
        {
            if (_disposed || epoch != _epoch) return;
            foreach (var type in new[] { "_airplay._tcp.local", "_raop._tcp.local" })
            {
                var operation = new Operation(this, type, type, epoch, false);
                _browsers.Add(operation);
                created.Add(operation);
            }
        }
        foreach (var operation in created)
        {
            var status = operation.Start(interfaceIndex);
            if (status is not (0 or 9506))
            {
                operation.Dispose();
                Failed?.Invoke(L.Format("Receiver discovery failed: {0}. You can add a receiver manually.", new Win32Exception((int)status).Message));
            }
        }
        Publish();
    }
    private void Refresh()
    {
        var now = DateTime.UtcNow;
        List<Operation>? timedOut = null;
        var toResolve = new List<(string Instance, string Type)>();
        bool changed = false;
        lock (_sync)
        {
            if (_disposed) return;
            foreach (var key in _pending.Where(p => DiscoveryPolicy.IsPendingExpired(p.Value.StartedUtc, now)).Select(p => p.Key).ToArray())
            {
                if (_pending.Remove(key, out var entry))
                {
                    (timedOut ??= []).Add(entry.Op);
                }
            }
            foreach (var key in _records.Where(p => p.Value.Expires <= now).Select(p => p.Key).ToArray())
            {
                _records.Remove(key);
                _instances.Remove(key);
                _lastAttemptUtc.Remove(key);
                changed = true;
            }
            foreach (var item in _instances)
            {
                DateTime? expires = _records.TryGetValue(item.Key, out var rec) ? rec.Expires : null;
                DateTime? lastAttempt = _lastAttemptUtc.TryGetValue(item.Key, out var attempt) ? attempt : null;
                if (DiscoveryPolicy.ShouldResolveOnRefresh(_pending.ContainsKey(item.Key), expires, lastAttempt, now))
                {
                    toResolve.Add((item.Key, item.Value));
                }
            }
        }
        if (timedOut is not null)
        {
            foreach (var op in timedOut) op.Dispose();
        }
        if (changed) Publish();
        foreach (var item in toResolve) Resolve(item.Instance, item.Type);
    }
    private void Browse(Operation operation, uint status, IntPtr records)
    {
        List<Operation>? cancelled = null;
        List<string>? toResolve = null;
        bool changed = false;
        try
        {
            if (status != 0) return;
            var now = DateTime.UtcNow;
            for (var item = records; item != IntPtr.Zero; item = Marshal.ReadIntPtr(item))
            {
                // DNS_RECORDW x64: next/name pointers, type/data size, flags/TTL/reserved, data union.
                if (Marshal.ReadInt16(item, 16) != 12) continue;
                var instance = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item, 32));
                if (string.IsNullOrEmpty(instance)) continue;
                lock (_sync)
                {
                    if (_disposed || operation.Epoch != _epoch) return;
                    if (Marshal.ReadInt32(item, 24) == 0)
                    {
                        if (_records.Remove(instance)) changed = true;
                        _instances.Remove(instance);
                        _lastAttemptUtc.Remove(instance);
                        if (_pending.Remove(instance, out var stale))
                        {
                            (cancelled ??= []).Add(stale.Op);
                        }
                        continue;
                    }
                    _instances[instance] = operation.Type;
                    bool hasValidRecord = _records.TryGetValue(instance, out var existing) && existing.Expires > now;
                    DateTime? lastResolved = hasValidRecord ? existing.ResolvedUtc : null;
                    if (DiscoveryPolicy.ShouldResolveOnBrowse(_pending.ContainsKey(instance), hasValidRecord, lastResolved, now))
                    {
                        (toResolve ??= []).Add(instance);
                    }
                }
            }
            if (cancelled is not null)
            {
                foreach (var stale in cancelled) stale.Dispose();
            }
            if (toResolve is not null)
            {
                foreach (var instance in toResolve) Resolve(instance, operation.Type);
            }
            if (changed) Publish();
        }
        catch (Exception error) { Failed?.Invoke(L.Format("Receiver discovery: {0}", error.Message)); }
        finally { if (records != IntPtr.Zero) DnsRecordListFree(records, 1); }
    }
    private void Resolve(string instance, string type)
    {
        Operation operation;
        uint interfaceIndex;
        lock (_sync)
        {
            if (_disposed || _pending.ContainsKey(instance)) return;
            var now = DateTime.UtcNow;
            operation = new Operation(this, instance, type, _epoch, true);
            interfaceIndex = _interfaceIndex;
            _pending[instance] = (operation, now);
            _lastAttemptUtc[instance] = now;
        }
        // Start outside _sync so native DNS-SD RPC never blocks cache updates or inline callbacks.
        var status = operation.Start(interfaceIndex);
        if (status is not (0 or 9506))
        {
            lock (_sync)
            {
                if (_pending.TryGetValue(instance, out var current) && current.Op.Token == operation.Token)
                {
                    _pending.Remove(instance);
                }
            }
            operation.Dispose();
        }
    }
    private void Resolved(Operation operation, uint status, IntPtr result)
    {
        bool changed = false;
        try
        {
            lock (_sync)
            {
                if (_disposed || operation.Epoch != _epoch || !_pending.TryGetValue(operation.Name, out var entry) || entry.Op.Token != operation.Token) return;
                _pending.Remove(operation.Name);
                if (status != 0 || result == IntPtr.Zero || !_instances.ContainsKey(operation.Name)) return;
                var info = Marshal.PtrToStructure<ServiceInstance>(result);
                if (info.Ipv4 == IntPtr.Zero || info.Port == 0 || info.Count > 256) return;
                var address = new byte[4];
                Marshal.Copy(info.Ipv4, address, 0, 4);
                var txt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < info.Count; i++)
                {
                    var key = Marshal.PtrToStringUni(Marshal.ReadIntPtr(info.Keys, i * IntPtr.Size));
                    var value = Marshal.PtrToStringUni(Marshal.ReadIntPtr(info.Values, i * IntPtr.Size));
                    if (key is not null) txt[key] = value ?? "";
                }
                var now = DateTime.UtcNow;
                _records[operation.Name] = (new(operation.Name, operation.Type, new IPAddress(address).ToString(), info.Port, txt), now + DiscoveryPolicy.RecordTtl, now);
                changed = true;
            }
            if (changed) Publish();
        }
        catch (Exception error) { Failed?.Invoke(L.Format("Resolving receiver: {0}", error.Message)); }
        finally { if (result != IntPtr.Zero) DnsServiceFreeInstance(result); operation.Complete(); }
    }
    private void Publish()
    {
        IReadOnlyList<Receiver> receivers;
        lock (_sync) { if (_disposed) return; receivers = ReceiverAggregator.Build(_records.Values.Select(p => p.Record)); }
        Changed?.Invoke(receivers);
    }
    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= NetworkChanged;
        _timer?.Dispose();
        Operation[] operations;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            ++_epoch;
            _networkTimer?.Dispose();
            operations = Operation.All.Values.Where(o => ReferenceEquals(o.Owner, this)).ToArray();
            _browsers.Clear();
            _pending.Clear();
        }
        foreach (var operation in operations) operation.Dispose();
    }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void BrowseCallback(uint status, IntPtr context, IntPtr records);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void ResolveCallback(uint status, IntPtr context, IntPtr instance);
    private static readonly BrowseCallback BrowseThunk = (status, context, records) =>
    {
        if (Operation.All.TryGetValue(context.ToInt64(), out var op)) op.Owner.Browse(op, status, records);
        else if (records != IntPtr.Zero) DnsRecordListFree(records, 1);
    };
    private static readonly ResolveCallback ResolveThunk = (status, context, result) =>
    {
        if (Operation.All.TryGetValue(context.ToInt64(), out var op)) op.Owner.Resolved(op, status, result);
        else if (result != IntPtr.Zero) DnsServiceFreeInstance(result);
    };
    private sealed class Operation : IDisposable
    {
        public static readonly ConcurrentDictionary<long, Operation> All = new();
        private static long _nextToken;
        public long Token { get; } = Interlocked.Increment(ref _nextToken);
        public WindowsDiscovery Owner { get; }
        public string Name { get; }
        public string Type { get; }
        public long Epoch { get; }
        private readonly bool _resolve;
        private readonly object _opSync = new();
        private IntPtr _name;
        private IntPtr _cancel;
        private bool _inStart;
        private bool _startReturned;
        private bool _nativePending;
        private bool _cancelIssued;
        private bool _completed;
        private bool _disposed;
        private bool _freed;
        public Operation(WindowsDiscovery owner, string name, string type, long epoch, bool resolve)
        {
            Owner = owner;
            Name = name;
            Type = type;
            Epoch = epoch;
            _resolve = resolve;
            _name = Marshal.StringToHGlobalUni(name);
            _cancel = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(_cancel, IntPtr.Zero);
            All[Token] = this;
        }
        public uint Start(uint interfaceIndex)
        {
            IntPtr namePtr, cancelPtr;
            lock (_opSync)
            {
                if (_disposed || _completed || _freed) return 1223;
                _inStart = true;
                namePtr = _name;
                cancelPtr = _cancel;
            }
            var request = new ServiceRequest
            {
                Version = 1,
                InterfaceIndex = interfaceIndex,
                QueryName = namePtr,
                Callback = _resolve ? Marshal.GetFunctionPointerForDelegate(ResolveThunk) : Marshal.GetFunctionPointerForDelegate(BrowseThunk),
                Context = new(Token)
            };
            uint status;
            try
            {
                status = _resolve ? DnsServiceResolve(ref request, cancelPtr) : DnsServiceBrowse(ref request, cancelPtr);
            }
            catch
            {
                lock (_opSync) { _inStart = false; _startReturned = true; }
                FinishIfReady();
                throw;
            }
            bool cancelNow = false;
            IntPtr cancelHandle = IntPtr.Zero;
            lock (_opSync)
            {
                _inStart = false;
                _startReturned = true;
                if (status == 9506 && !_completed)
                {
                    _nativePending = true;
                    if (_disposed && !_cancelIssued)
                    {
                        _cancelIssued = true;
                        _nativePending = false;
                        cancelNow = true;
                        cancelHandle = _cancel;
                    }
                }
            }
            if (cancelNow)
            {
                if (_resolve) DnsServiceResolveCancel(cancelHandle);
                else DnsServiceBrowseCancel(cancelHandle);
            }
            FinishIfReady();
            return status;
        }
        public void Complete()
        {
            lock (_opSync)
            {
                if (_completed) return;
                _completed = true;
                _nativePending = false;
            }
            All.TryRemove(Token, out _);
            FinishIfReady();
        }
        public void Dispose()
        {
            bool cancelNow = false;
            IntPtr cancelHandle = IntPtr.Zero;
            lock (_opSync)
            {
                if (_disposed) return;
                _disposed = true;
                if (_nativePending && !_completed && !_cancelIssued && !_inStart)
                {
                    _cancelIssued = true;
                    _nativePending = false;
                    cancelNow = true;
                    cancelHandle = _cancel;
                }
            }
            All.TryRemove(Token, out _);
            if (cancelNow)
            {
                if (_resolve) DnsServiceResolveCancel(cancelHandle);
                else DnsServiceBrowseCancel(cancelHandle);
            }
            FinishIfReady();
        }
        private void FinishIfReady()
        {
            IntPtr namePtr, cancelPtr;
            lock (_opSync)
            {
                if (_freed || _inStart || (!_completed && !_disposed)) return;
                if (!_startReturned && !_disposed) return;
                _freed = true;
                namePtr = _name;
                cancelPtr = _cancel;
                _name = _cancel = IntPtr.Zero;
            }
            if (namePtr != IntPtr.Zero) Marshal.FreeHGlobal(namePtr);
            if (cancelPtr != IntPtr.Zero) Marshal.FreeHGlobal(cancelPtr);
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct ServiceRequest { public uint Version, InterfaceIndex; public IntPtr QueryName, Callback, Context; }
    [StructLayout(LayoutKind.Sequential)] private struct ServiceInstance { public IntPtr InstanceName, HostName, Ipv4, Ipv6; public ushort Port, Priority, Weight; public int Count; public IntPtr Keys, Values; public uint InterfaceIndex; }
    [DllImport("dnsapi.dll")] private static extern uint DnsServiceBrowse(ref ServiceRequest request, IntPtr cancel);
    [DllImport("dnsapi.dll")] private static extern uint DnsServiceResolve(ref ServiceRequest request, IntPtr cancel);
    [DllImport("dnsapi.dll")] private static extern uint DnsServiceBrowseCancel(IntPtr cancel);
    [DllImport("dnsapi.dll")] private static extern uint DnsServiceResolveCancel(IntPtr cancel);
    [DllImport("dnsapi.dll")] private static extern void DnsRecordListFree(IntPtr records, int freeType);
    [DllImport("dnsapi.dll")] private static extern void DnsServiceFreeInstance(IntPtr instance);
}
