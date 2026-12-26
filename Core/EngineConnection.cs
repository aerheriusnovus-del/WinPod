using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace AirToss.Core;

public interface IEngineConnection : IAsyncDisposable
{
    Task SendAsync(string session, string command, object? parameters, CancellationToken cancellation);
    ValueTask<JsonElement?> ReadAsync(CancellationToken cancellation);
}

public interface IEngineFactory
{
    IEngineConnection Open();
}

public sealed class ProcessEngineFactory(
    string executable,
    Action<string>? log = null,
    IReadOnlyDictionary<string, string>? environment = null) : IEngineFactory
{
    public IEngineConnection Open() => new ProcessEngineConnection(executable, log, environment);
}

public sealed class WarmEngineFactory(
    string executable,
    Action<string>? log = null,
    IReadOnlyDictionary<string, string>? environment = null) : IEngineFactory, IAsyncDisposable
{
    private readonly object _gate = new();
    private ProcessEngineConnection? _standby;
    private bool _warming;
    private bool _disposed;

    public void WarmUp()
    {
        lock (_gate)
        {
            if (_disposed || _warming || _standby is { IsHealthy: true })
            {
                return;
            }
            _warming = true;
        }
        _ = Task.Run(CreateStandby);
    }

    private void CreateStandby()
    {
        ProcessEngineConnection? created = null;
        try
        {
            created = new ProcessEngineConnection(executable, log, environment);
        }
        catch (Exception error)
        {
            log?.Invoke($"Engine prewarm skipped: {error.Message}");
        }

        bool keep = false;
        lock (_gate)
        {
            _warming = false;
            if (!_disposed && _standby is null && created is { IsHealthy: true })
            {
                _standby = created;
                keep = true;
            }
        }

        if (!keep && created is not null)
        {
            _ = created.DisposeAsync();
        }
    }

    public IEngineConnection Open()
    {
        ProcessEngineConnection? leased = null;
        ProcessEngineConnection? discard = null;
        lock (_gate)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(WarmEngineFactory));
            }
            if (_standby is not null)
            {
                if (_standby.IsHealthy)
                {
                    leased = _standby;
                }
                else
                {
                    discard = _standby;
                }
                _standby = null;
            }
        }

        if (discard is not null)
        {
            _ = discard.DisposeAsync();
        }

        var connection = leased ?? new ProcessEngineConnection(executable, log, environment);
        connection.DrainPending();
        return new LeasedEngineConnection(this, connection);
    }

    internal ValueTask ReleaseAsync(ProcessEngineConnection connection, bool reusable)
    {
        bool keep = false;
        lock (_gate)
        {
            if (!_disposed && reusable && _standby is null && connection.IsHealthy)
            {
                connection.DrainPending();
                _standby = connection;
                keep = true;
            }
        }

        if (keep)
        {
            return ValueTask.CompletedTask;
        }

        var disposeTask = connection.DisposeAsync();
        WarmUp();
        return disposeTask;
    }

    public async ValueTask DisposeAsync()
    {
        ProcessEngineConnection? standby;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            standby = _standby;
            _standby = null;
        }

        if (standby is not null)
        {
            await standby.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class LeasedEngineConnection(WarmEngineFactory owner, ProcessEngineConnection inner) : IEngineConnection
    {
        private int _released;
        private volatile bool _faulted;

        public async Task SendAsync(string session, string command, object? parameters, CancellationToken cancellation)
        {
            try
            {
                await inner.SendAsync(session, command, parameters, cancellation).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _faulted = true;
                throw;
            }
        }

        public async ValueTask<JsonElement?> ReadAsync(CancellationToken cancellation)
        {
            try
            {
                var item = await inner.ReadAsync(cancellation).ConfigureAwait(false);
                if (item is null)
                {
                    _faulted = true;
                }
                return item;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _faulted = true;
                throw;
            }
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
            {
                return ValueTask.CompletedTask;
            }
            return owner.ReleaseAsync(inner, !_faulted && inner.IsHealthy);
        }
    }
}

public sealed class ProcessEngineConnection : IEngineConnection
{
    private readonly Process _process;
    private readonly SemaphoreSlim _writer = new(1, 1);
    private readonly Action<string>? _log;
    private readonly Channel<JsonElement> _events = Channel.CreateUnbounded<JsonElement>(
        new UnboundedChannelOptions { SingleWriter = true, SingleReader = false });
    private readonly Task _stdout;
    private readonly Task _stderr;
    private Exception? _fault;

    public ProcessEngineConnection(
        string executable,
        Action<string>? log = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        _log = log;
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (environment is not null)
        {
            foreach (var (name, value) in environment)
            {
                start.Environment[name] = value;
            }
        }

        _process = Process.Start(start) ?? throw new IOException(L.Get("Could not start the audio engine."));
        _stdout = DrainOutputAsync();
        _stderr = DrainErrorAsync();
    }

    public bool IsHealthy
    {
        get
        {
            try
            {
                return Volatile.Read(ref _fault) is null && !_process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    public void DrainPending()
    {
        while (_events.Reader.TryRead(out _))
        {
        }
    }

    private async Task DrainOutputAsync()
    {
        try
        {
            while (await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.Length > 65536)
                {
                    var error = new IOException(L.Get("The audio engine returned too much data."));
                    Volatile.Write(ref _fault, error);
                    _events.Writer.TryComplete(error);
                    return;
                }
                using var document = JsonDocument.Parse(line);
                _events.Writer.TryWrite(document.RootElement.Clone());
            }
            _events.Writer.TryComplete();
        }
        catch (Exception error)
        {
            Volatile.Write(ref _fault, error);
            _events.Writer.TryComplete(error);
        }
    }

    private async Task DrainErrorAsync()
    {
        try
        {
            while (await _process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                _log?.Invoke(line);
            }
        }
        catch (IOException)
        {
        }
    }

    public async Task SendAsync(string session, string command, object? parameters, CancellationToken cancellation)
    {
        var request = JsonSerializer.Serialize(new
        {
            version = 1,
            id = Guid.NewGuid().ToString("N"),
            session_id = session,
            command,
            @params = parameters ?? new { }
        });
        await _writer.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            await _process.StandardInput.WriteLineAsync(request.AsMemory(), cancellation).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(cancellation).ConfigureAwait(false);
        }
        finally
        {
            _writer.Release();
        }
    }

    public async ValueTask<JsonElement?> ReadAsync(CancellationToken cancellation)
    {
        try
        {
            while (await _events.Reader.WaitToReadAsync(cancellation).ConfigureAwait(false))
            {
                if (_events.Reader.TryRead(out var item))
                {
                    return item;
                }
            }
            return null;
        }
        catch (ChannelClosedException closed) when (closed.InnerException is not null)
        {
            throw closed.InnerException;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            try
            {
                _process.StandardInput.Close();
            }
            catch (ObjectDisposedException)
            {
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await _process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (!_process.HasExited)
                {
                    _process.Kill(true);
                }
                await _process.WaitForExitAsync().ConfigureAwait(false);
            }
            await Task.WhenAll(_stdout, _stderr).ConfigureAwait(false);
        }
        finally
        {
            _events.Writer.TryComplete();
            _process.Dispose();
            _writer.Dispose();
        }
    }
}

public static class EngineJson
{
    public static string Text(this JsonElement element, string name, string fallback = "") =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : fallback;

    public static long? Integer(this JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : null;

    public static bool? Boolean(this JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    public static double? Number(this JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
            ? number
            : null;
}
