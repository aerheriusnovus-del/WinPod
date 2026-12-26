using System.IO.Pipes;
using System.Text.Json;

namespace AirToss;

internal sealed class CommandServer : IDisposable
{
    readonly CancellationTokenSource stop = new();
    readonly Func<Command, Task<Reply>> handle;
    readonly Action exit;
    readonly SemaphoreSlim clients = new(12);

    public CommandServer(Func<Command, Task<Reply>> handle, Action exit)
    {
        this.handle = handle;
        this.exit = exit;
        _ = RunAsync();
    }

    async Task RunAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await clients.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(
                    Wire.Name,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await pipe.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                _ = Serve(pipe);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
            {
                pipe?.Dispose();
                clients.Release();
            }
        }
    }

    async Task Serve(NamedPipeServerStream pipe)
    {
        try
        {
            using (pipe)
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
            using (var input = new StreamReader(pipe, Wire.Utf8, leaveOpen: true))
            using (var output = new StreamWriter(pipe, Wire.Utf8, leaveOpen: true) { AutoFlush = true })
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var line = await input.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                if (line == null || line.Length > 8192 || JsonSerializer.Deserialize<Command>(line) is not { } command)
                {
                    return;
                }

                timeout.CancelAfter(TimeSpan.FromSeconds(Wire.Budget(command.Action) + 2));
                var result = await handle(command).WaitAsync(timeout.Token).ConfigureAwait(false);
                try
                {
                    await output.WriteLineAsync(JsonSerializer.Serialize(result).AsMemory(), timeout.Token).ConfigureAwait(false);
                }
                finally
                {
                    if (command.Action == "exit" && result.Error == null)
                    {
                        exit();
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or JsonException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            clients.Release();
        }
    }

    public void Dispose() => stop.Cancel();
}
