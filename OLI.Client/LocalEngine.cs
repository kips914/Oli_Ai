using System.Diagnostics;
using System.IO;
using OLI.Core;

namespace OLI.Client;

/// <summary>
/// Owns the llama-server process started from the model folder.
///
/// The rule the user asked for: a .gguf dropped into the "модели" folder is what gets served.
/// This class is the only place that starts and stops that process, so there is exactly one
/// engine at a time — a second llama-server on port 8080 fails with "address already in use"
/// and the chat then talks to the wrong (old) model.
/// </summary>
public sealed class LocalEngine : IDisposable
{
    private Process? _process;
    private readonly object _lock = new();

    /// <summary>Port llama-server listens on. Kept in one place: settings.LlamaBaseUrl matches it.</summary>
    public const int Port = 8080;

    public bool IsRunning
    {
        get
        {
            lock (_lock) return _process is { HasExited: false };
        }
    }

    public int ProcessId
    {
        get
        {
            lock (_lock) return _process is { HasExited: false } process ? process.Id : 0;
        }
    }

    /// <summary>One-line description of what is being served, for the status bar.</summary>
    public string Status { get; private set; } = "Движок не запущен.";

    /// <summary>
    /// Stops whatever is listening on the engine port, then starts llama-server with the
    /// chosen file. Returns true when the process is up; <paramref name="message"/> always
    /// explains what happened in Russian.
    /// </summary>
    public bool Start(OliSettings settings, LocalModel model, out string message)
    {
        var plan = EngineLauncher.Plan(model, settings, Port);
        if (!plan.CanStart)
        {
            Status = plan.Problem;
            message = plan.Problem;
            return false;
        }

        Stop();                 // no two engines
        KillPortHolder(Port);   // someone else's engine from a previous version

        var logFile = Path.Combine(AppPaths.LogsRoot, "engine.log");
        var process = EngineLauncher.Start(plan, settings.LlamaServerPath, out var error, logFile);
        if (process is null)
        {
            Status = error;
            message = error;
            return false;
        }

        lock (_lock) _process = process;
        Status = "Движок запущен: " + plan.Explain;
        message = Status + $" Лог: {logFile}";
        OliLog.Info("ENGINE", Status);
        return true;
    }

    /// <summary>
    /// Starts the model from the folder if there is one. Used at app start and after the
    /// user drops a new file in: nothing to configure, nothing to download.
    /// </summary>
    public bool StartFromFolder(OliSettings settings, out string message, out LocalModel? model)
    {
        model = LocalModelFolder.Pick(settings.LocalModelPath);
        if (model is null)
        {
            var folder = LocalModelFolder.Ensure();
            Status = $"В папке моделей пока пусто: {folder}";
            message = Status;
            return false;
        }

        return Start(settings, model, out message);
    }

    public void Stop()
    {
        Process? process;
        lock (_lock)
        {
            process = _process;
            _process = null;
        }
        if (process is null) return;

        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex)
        {
            OliLog.Warning("ENGINE", "Остановка движка: " + ex.Message);
        }
        finally
        {
            process.Dispose();
            Status = "Движок остановлен.";
            OliLog.Info("ENGINE", Status);
        }
    }

    /// <summary>
    /// Kills a llama-server left over from an earlier run (or from scripts\start-llama.ps1).
    /// Without this the new model never loads and the chat keeps answering with the old one.
    /// </summary>
    public static int KillPortHolder(int port)
    {
        var killed = 0;
        try
        {
            var owner = PortGuard.FindOwner(port);
            if (owner is not { ProcessId: > 0 }) return 0;
            if (!owner.ProcessName.Contains("llama", StringComparison.OrdinalIgnoreCase) &&
                !owner.ProcessName.Contains("ollama", StringComparison.OrdinalIgnoreCase))
                return 0;

            using var stale = Process.GetProcessById(owner.ProcessId);
            stale.Kill(entireProcessTree: true);
            stale.WaitForExit(3000);
            killed++;
            OliLog.Info("ENGINE", $"Остановлен старый движок {owner.ProcessName} (PID {owner.ProcessId}) на порту {port}");
        }
        catch (Exception ex)
        {
            OliLog.Warning("ENGINE", "Не удалось освободить порт движка: " + ex.Message);
        }
        return killed;
    }

    public void Dispose() => Stop();
}
