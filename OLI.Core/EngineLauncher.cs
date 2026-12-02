using System.Diagnostics;

namespace OLI.Core;

/// <summary>What the launcher decided, in words the UI can print as-is.</summary>
public sealed record EnginePlan(
    bool CanStart,
    string ModelPath,
    string DisplayName,
    IReadOnlyList<string> Arguments,
    string Problem,
    string Explain)
{
    public string CommandLine => string.Join(' ', Arguments.Select(Quote));

    private static string Quote(string value) =>
        value.Contains(' ') ? $"\"{value}\"" : value;
}

/// <summary>
/// Builds the llama-server command line for a GGUF file that lies in the model folder.
///
/// Kept separate from the process start so it can be tested without llama.cpp: the whole
/// point is that the arguments are decided in one place, from the file the user dropped in,
/// and never from a hard-coded Hugging Face spec.
/// </summary>
public static class EngineLauncher
{
    /// <summary>Default context when the file or settings say nothing sensible.</summary>
    public const int DefaultContext = 8192;

    public static EnginePlan Plan(LocalModel? model, OliSettings settings, int port = 8080, long minimumBytes = LocalModelFolder.MinimumPlausibleBytes)
    {
        if (model is null)
        {
            return new EnginePlan(false, "", "", [],
                "В папке моделей нет ни одного .gguf-файла.",
                $"Скопируйте файл модели в {AppPaths.ModelsRoot} и нажмите «Обновить список». " +
                "OLI запустит llama-server с этим файлом.");
        }

        var problem = LocalModelFolder.Problem(model, minimumBytes);
        if (problem.Length > 0)
            return new EnginePlan(false, model.Path, model.DisplayName, [], problem, problem);

        var context = settings.ContextSize > 0 ? settings.ContextSize : DefaultContext;
        // A file knows its own trained context; asking for more makes llama.cpp fall back to
        // CPU memory and look "broken". Respect the smaller of the two when the header knows.
        if (model.ContextSize > 0 && model.ContextSize < context) context = model.ContextSize;

        var gpu = Math.Clamp(settings.GpuLayers, 0, 200);
        var threads = settings.CpuThreads > 0 ? settings.CpuThreads : Math.Max(2, Environment.ProcessorCount / 2);
        var batch = settings.BatchSize > 0 ? settings.BatchSize : 128;
        var ubatch = settings.UBatchSize > 0 ? settings.UBatchSize : 64;
        var parallel = settings.Parallel > 0 ? settings.Parallel : 1;

        var args = new List<string>
        {
            "-m", model.Path,
            "--host", "127.0.0.1",
            "--port", port.ToString(),
            "--ctx-size", context.ToString(),
            "--n-gpu-layers", gpu.ToString(),
            "--batch-size", batch.ToString(),
            "--ubatch-size", ubatch.ToString(),
            "--threads", threads.ToString(),
            "--parallel", parallel.ToString(),
            "--temp", settings.Temperature.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
            "--top-p", settings.TopP.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
            "--top-k", settings.TopK.ToString(),
            "--repeat-penalty", settings.RepeatPenalty.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
            "--jinja",
            "--alias", "oli",
        };

        var explain = $"{model.DisplayName} ({TextFormats.Size(model.SizeBytes)}), контекст {context}, " +
                      (gpu == 0 ? "только CPU" : $"GPU-слоёв {gpu}") + $", порт {port}.";

        return new EnginePlan(true, model.Path, model.DisplayName, args, "", explain);
    }

    /// <summary>Where llama-server lives next to OLI.exe, or a plain name if it is on PATH.</summary>
    public static string ResolveServerExe(string? configured = null)
    {
        foreach (var candidate in Candidates(configured))
        {
            if (File.Exists(candidate)) return candidate;
        }
        return configured ?? "llama-server.exe";
    }

    private static IEnumerable<string> Candidates(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) yield return configured;

        var root = AppPaths.InstallRoot;
        yield return Path.Combine(root, "llama-server.exe");
        yield return Path.Combine(root, "third_party", "llama.cpp", "build", "bin", "Release", "llama-server.exe");
        yield return Path.Combine(root, "third_party", "llama.cpp", "build", "bin", "llama-server.exe");
        yield return "llama-server.exe";
    }

    /// <summary>
    /// Starts llama-server for the chosen file. Returns the process, or null with
    /// <paramref name="error"/> filled in — the caller shows it verbatim.
    /// </summary>
    public static Process? Start(EnginePlan plan, string? configuredExe, out string error, string? logFile = null)
    {
        error = "";
        if (!plan.CanStart)
        {
            error = plan.Problem;
            return null;
        }

        var exe = ResolveServerExe(configuredExe);
        if (!File.Exists(exe) && !OnPath(exe))
        {
            error = "llama-server.exe не найден рядом с OLI. Запустите папку «scripts\\install-oli.ps1» " +
                    "или укажите путь к llama-server.exe в настройках.";
            return null;
        }

        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(plan.ModelPath) ?? AppPaths.InstallRoot,
            };
            foreach (var argument in plan.Arguments) psi.ArgumentList.Add(argument);

            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (logFile is not null)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
                    var writer = new StreamWriter(logFile, append: true) { AutoFlush = true };
                    process.OutputDataReceived += (_, e) => { if (e.Data is not null) writer.WriteLine(e.Data); };
                    process.ErrorDataReceived += (_, e) => { if (e.Data is not null) writer.WriteLine(e.Data); };
                    process.Exited += (_, _) => { try { writer.Dispose(); } catch { } };
                }
                catch (Exception ex)
                {
                    OliLog.Warning("ENGINE", "Лог движка недоступен: " + ex.Message);
                }
            }

            if (!process.Start())
            {
                error = "Не удалось запустить llama-server.exe.";
                return null;
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            OliLog.Info("ENGINE", $"Движок запущен: {plan.ModelPath} (PID {process.Id})");
            return process;
        }
        catch (Exception ex)
        {
            error = "Ошибка запуска llama-server: " + ex.Message;
            OliLog.Error("ENGINE", ex.ToString());
            return null;
        }
    }

    private static bool OnPath(string exe) =>
        !exe.Contains(Path.DirectorySeparatorChar) &&
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(directory => File.Exists(Path.Combine(directory, exe)));
}
