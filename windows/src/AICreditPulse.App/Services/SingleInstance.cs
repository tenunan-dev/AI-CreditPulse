using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows;

namespace AICreditPulse.App.Services;

/// <summary>
/// One tray agent per user session. A second launch (desktop shortcut, jump list
/// task, installer's "launch now", or a launch at login racing the user) forwards
/// its arguments to the running instance over a named pipe and exits.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private static readonly string UserKey =
        Convert.ToHexString(Encoding.UTF8.GetBytes(Environment.UserName)).ToLowerInvariant() +
        "." + System.Diagnostics.Process.GetCurrentProcess().SessionId;

    private static readonly string MutexName = $@"Local\AICreditPulse.{UserKey}";
    private static readonly string PipeName = $"AICreditPulse.IPC.{UserKey}";

    private Mutex? _mutex;
    private bool _ownsMutex;
    private readonly CancellationTokenSource _cts = new();
    private Task? _listener;

    public bool TryAcquire(string[] args, Action<string[]> onCommand)
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            // Never block the UI thread on a continuation that wants the UI thread.
            Task.Run(() => SendAsync(args)).GetAwaiter().GetResult();
            return false;
        }

        _listener = Task.Run(() => ListenAsync(onCommand));
        return true;
    }

    private async Task ListenAsync(Action<string[]> onCommand)
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_cts.Token);
                using var reader = new StreamReader(server, Encoding.UTF8);
                var payload = await reader.ReadToEndAsync(_cts.Token);
                var args = payload.Split('\u001f', StringSplitOptions.RemoveEmptyEntries);
                Application.Current?.Dispatcher.BeginInvoke(new Action(() => onCommand(args)));
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception)
            {
                // A failed client connection must not kill the listener.
                await Task.Delay(150);
            }
        }
    }

    private static async Task SendAsync(string[] args)
    {
        var payload = string.Join('\u001f', args);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                await using var client = new NamedPipeClientStream(
                    ".", PipeName, PipeDirection.Out, PipeOptions.Asynchronous);
                await client.ConnectAsync(350).ConfigureAwait(false);
                await using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
                await writer.WriteAsync(payload).ConfigureAwait(false);
                return;
            }
            catch (Exception)
            {
                await Task.Delay(150).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener?.Wait(300); } catch (Exception) { }
        if (_ownsMutex)
        {
            try { _mutex?.ReleaseMutex(); } catch (Exception) { }
        }
        _mutex?.Dispose();
        _cts.Dispose();
    }
}
