using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Aurora.WinUI;

/// <summary>
/// Earliest process entry point enforcing strict single-instance execution before any WinUI
/// window, tray icon, or backend process is created. Secondary launches notify the primary
/// instance over a local named pipe to restore and foreground its main window, then exit.
/// </summary>
public static class Program
{
    private const string MutexName = @"Local\AuroraMusicWindows.SingleInstance.Mutex";
    private const string PipeName = "AuroraMusicWindows.SingleInstance.Pipe";
    private const uint ASFW_ANY = 0xFFFFFFFF;

    private static CancellationTokenSource? _pipeCts;
    private static Mutex? _instanceMutex;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);

    [STAThread]
    public static void Main(string[] args)
    {
        // Installer/script clean-shutdown helper: signal running instance to dispose tray + exit,
        // never launch a new window even if no instance is currently running.
        if (args.Any(a => string.Equals(a, "--quit-running", StringComparison.OrdinalIgnoreCase)))
        {
            TrySignalPrimaryInstance("QUIT", timeoutMs: 1500);
            return;
        }

        var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
            mutex.Dispose();
            try { AllowSetForegroundWindow(ASFW_ANY); } catch { }
            // Retry briefly in case the primary instance is still initializing its pipe listener.
            for (var attempt = 0; attempt < 4; attempt++)
            {
                if (TrySignalPrimaryInstance("ACTIVATE", timeoutMs: 600)) break;
                Thread.Sleep(150);
            }
            return;
        }

        _instanceMutex = mutex;
        StartPipeServer();
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            App.CleanupOnProcessExit();
            StopPipeServer();
        };

        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(_ =>
            {
                var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                new App();
            });
        }
        finally
        {
            App.CleanupOnProcessExit();
            StopPipeServer();
            try { mutex.ReleaseMutex(); } catch { }
            mutex.Dispose();
            _instanceMutex = null;
        }
    }

    private static bool TrySignalPrimaryInstance(string command, int timeoutMs)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(timeoutMs);
            var bytes = Encoding.UTF8.GetBytes(command + "\n");
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void StartPipeServer()
    {
        _pipeCts = new CancellationTokenSource();
        var ct = _pipeCts.Token;
        var thread = new Thread(() => PipeServerLoop(ct))
        {
            Name = "aurora-single-instance-pipe",
            IsBackground = true,
        };
        thread.Start();
    }

    public static void StopPipeServer()
    {
        var cts = Interlocked.Exchange(ref _pipeCts, null);
        if (cts is null) return;
        try { cts.Cancel(); } catch { }
        try { cts.Dispose(); } catch { }
    }

    private static void PipeServerLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                server.WaitForConnectionAsync(ct).GetAwaiter().GetResult();
                using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(1500);
                var buffer = new char[32];
                int count = 0;
                while (count < buffer.Length && reader.ReadAsync(buffer.AsMemory(count, 1), deadline.Token).AsTask().GetAwaiter().GetResult() == 1)
                    if (buffer[count++] == '\n') break;
                var line = new string(buffer, 0, count).Trim();
                if (string.Equals(line, "ACTIVATE", StringComparison.OrdinalIgnoreCase))
                {
                    App.ActivateExistingWindow();
                }
                else if (string.Equals(line, "QUIT", StringComparison.OrdinalIgnoreCase))
                {
                    App.RequestGracefulExit();
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                if (!ct.IsCancellationRequested) continue;
                break;
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) break;
                Services.AppLogger.Diag("Program.PipeServer", $"Pipe loop transient error: {ex.Message}");
                ct.WaitHandle.WaitOne(200);
            }
        }
    }
}
