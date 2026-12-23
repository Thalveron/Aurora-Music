using System;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Aurora.WinUI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.NowPlaying;
using AuroraWinUI.Features.Tray;

namespace AuroraWinUI.Features.Shell;

/// <summary>
/// Earliest process entry point enforcing strict single-instance execution before any WinUI
/// window, tray icon, or backend process is created. Secondary launches notify the primary
/// instance over a local named pipe to restore and foreground its main window, then exit.
/// </summary>
public static class Program
{
    private const string MutexName = @"Local\AuroraMusicWindows.SingleInstance.Mutex";
    private const string UpdatingMutexName = @"Local\AuroraMusicUpdating";
    private const string PipeName = "AuroraMusicWindows.SingleInstance.Pipe";
    private const uint ASFW_ANY = 0xFFFFFFFF;
    private const uint SYNCHRONIZE = 0x00100000;
    private const uint MUTEX_MODIFY_STATE = 0x0001;
    private const uint WAIT_OBJECT_0 = 0x00000000;
    private const uint WAIT_ABANDONED = 0x00000080;
    private const uint WAIT_TIMEOUT = 0x00000102;
    private const int ERROR_ACCESS_DENIED = 5;
    private const uint MB_OK = 0x00000000;
    private const uint MB_ICONINFORMATION = 0x00000040;
    private const uint MB_SETFOREGROUND = 0x00010000;
    private const uint MB_TOPMOST = 0x00040000;

    private static CancellationTokenSource? _pipeCts;
    private static Mutex? _instanceMutex;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string lpText, string lpCaption, uint uType);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenMutexW(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseMutex(IntPtr hMutex);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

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

        // Guard against manual relaunch while the NSIS silent updater (/S /AURORAUPDATE) is actively
        // overwriting files: exit before claiming the single-instance mutex or initializing WinUI/JVM.
        if (IsSilentUpdateInProgress())
        {
            ShowUpdatingNotice();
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

    private static bool IsSilentUpdateInProgress()
    {
        var handle = OpenMutexW(SYNCHRONIZE | MUTEX_MODIFY_STATE, false, UpdatingMutexName);
        if (handle == IntPtr.Zero)
        {
            // Access denied means the named mutex exists in this session under an elevated updater.
            return Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED;
        }

        try
        {
            var wait = WaitForSingleObject(handle, 0);
            if (wait == WAIT_TIMEOUT)
            {
                return true;
            }
            if (wait == WAIT_OBJECT_0 || wait == WAIT_ABANDONED)
            {
                ReleaseMutex(handle);
            }
            return false;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static void ShowUpdatingNotice()
    {
        var message = GetUpdatingNoticeMessage(ResolveEarlyLocaleCode());
        MessageBoxW(IntPtr.Zero, message, "Aurora Music", MB_OK | MB_ICONINFORMATION | MB_SETFOREGROUND | MB_TOPMOST);
    }

    private static string ResolveEarlyLocaleCode()
    {
        try
        {
            var cachePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AuroraMusicWindows",
                "locale.txt");
            if (File.Exists(cachePath))
            {
                var raw = File.ReadAllText(cachePath).Trim();
                if (raw.Length > 0)
                {
                    var sep = raw.IndexOf('|');
                    var token = sep >= 0 ? raw[(sep + 1)..].Trim() : raw;
                    if (token.Length > 0) return token;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return CultureInfo.CurrentUICulture.Name;
        }
        return CultureInfo.CurrentUICulture.Name;
    }

    private static string GetUpdatingNoticeMessage(string rawTag)
    {
        var tag = (rawTag ?? "").Trim().Replace('_', '-').ToLowerInvariant();
        if (tag.StartsWith("zh", StringComparison.Ordinal))
        {
            return tag.Contains("-tw", StringComparison.Ordinal) ||
                   tag.Contains("-hk", StringComparison.Ordinal) ||
                   tag.Contains("-mo", StringComparison.Ordinal) ||
                   tag.Contains("hant", StringComparison.Ordinal)
                ? "Aurora Music 正在更新中，請稍候片刻，更新完成後將自動啟動。"
                : "Aurora Music 正在更新中，请稍候片刻，更新完成后将自动启动。";
        }
        if (tag.StartsWith("de", StringComparison.Ordinal))
            return "Aurora Music wird derzeit aktualisiert. Bitte warten Sie einen Moment — die App startet danach automatisch.";
        if (tag.StartsWith("fr", StringComparison.Ordinal))
            return "Aurora Music est en cours de mise à jour. Veuillez patienter un instant, il démarrera automatiquement une fois terminé.";
        if (tag.StartsWith("ru", StringComparison.Ordinal))
            return "Aurora Music сейчас обновляется. Пожалуйста, подождите — приложение запустится автоматически после завершения.";
        if (tag.StartsWith("es", StringComparison.Ordinal))
            return "Aurora Music se está actualizando. Espera un momento: se iniciará automáticamente al finalizar.";
        if (tag.StartsWith("pt-br", StringComparison.Ordinal))
            return "O Aurora Music está sendo atualizado. Aguarde um momento — ele será iniciado automaticamente ao concluir.";
        if (tag.StartsWith("pt", StringComparison.Ordinal))
            return "O Aurora Music está a ser atualizado. Aguarde um momento — iniciará automaticamente ao concluir.";
        if (tag.StartsWith("ja", StringComparison.Ordinal))
            return "Aurora Music を更新中です。しばらくお待ちください。更新完了後に自動で起動します。";
        if (tag.StartsWith("ko", StringComparison.Ordinal))
            return "Aurora Music을 업데이트하는 중입니다. 잠시만 기다려 주세요. 완료되면 자동으로 실행됩니다.";
        if (tag.StartsWith("nl", StringComparison.Ordinal))
            return "Aurora Music wordt bijgewerkt. Even geduld — de app start automatisch zodra de update klaar is.";
        if (tag.StartsWith("it", StringComparison.Ordinal))
            return "Aurora Music è in fase di aggiornamento. Attendi un momento: si avvierà automaticamente al termine.";
        if (tag.StartsWith("pl", StringComparison.Ordinal))
            return "Trwa aktualizacja Aurora Music. Poczekaj chwilę — aplikacja uruchomi się automatycznie po zakończeniu.";
        if (tag.StartsWith("uk", StringComparison.Ordinal))
            return "Aurora Music зараз оновлюється. Зачекайте трохи — після завершення плеєр запуститься автоматично.";
        if (tag.StartsWith("cs", StringComparison.Ordinal))
            return "Aurora Music se právě aktualizuje. Chvíli prosím počkejte — po dokončení se spustí automaticky.";
        if (tag.StartsWith("sv", StringComparison.Ordinal))
            return "Aurora Music uppdateras just nu. Vänta en stund — appen startar automatiskt när uppdateringen är klar.";
        if (tag.StartsWith("hu", StringComparison.Ordinal))
            return "Az Aurora Music frissítése folyamatban van. Kérjük várjon egy pillanatot — a végén automatikusan elindul.";
        return "Aurora Music is currently updating. Please wait a moment — it will launch automatically once the update finishes.";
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
                AuroraWinUI.Core.AppLogger.Diag("Program.PipeServer", $"Pipe loop transient error: {ex.Message}");
                ct.WaitHandle.WaitOne(200);
            }
        }
    }
}
