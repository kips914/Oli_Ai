namespace OLI.Core;

/// <summary>One GGUF file the user dropped into the model folder.</summary>
public sealed record LocalModel(string Path, string FileName, long SizeBytes, string Quantization, string Architecture, int ContextSize)
{
    /// <summary>Human name without the technical tail: "Qwen3.5-4B-Q4_K_M" → "Qwen3.5 4B".</summary>
    public string DisplayName
    {
        get
        {
            var name = FileName.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
                ? FileName[..^5]
                : FileName;

            // Cut the quantization tail: -Q4_K_M, .IQ4_XS, -q8_0 and friends.
            var quantStart = name.LastIndexOf("-Q", StringComparison.OrdinalIgnoreCase);
            if (quantStart < 0) quantStart = name.LastIndexOf(".Q", StringComparison.OrdinalIgnoreCase);
            if (quantStart < 0) quantStart = name.LastIndexOf("-IQ", StringComparison.OrdinalIgnoreCase);
            if (quantStart < 0) quantStart = name.LastIndexOf('.'); // "model.q8_0"
            if (quantStart > 0) name = name[..quantStart];

            if (name.EndsWith("-GGUF", StringComparison.OrdinalIgnoreCase)) name = name[..^5];
            return name.Replace('-', ' ').Replace('_', ' ').Trim();
        }
    }

    public string Describe => SizeBytes > 0
        ? $"{DisplayName} · {Quantization} · {TextFormats.Size(SizeBytes)}"
        : $"{DisplayName} · {Quantization}";

    /// <summary>
    /// A tail part of a multi-file split ("…-00002-of-00003.gguf"). Part 00001 is the model
    /// itself: llama-server is given that file and follows the rest by name.
    /// </summary>
    public bool IsSplitPart => SplitPartIndex > 1;
    public int SplitPartIndex =>
        System.Text.RegularExpressions.Regex.Match(FileName, @"-(\d{5})-of-\d{5}", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } m
            ? int.Parse(m.Groups[1].Value)
            : 0;
}

/// <summary>Size formatting shared by the UI and the logs.</summary>
public static class TextFormats
{
    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} ГБ",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} МБ",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0} КБ",
        _ => $"{bytes} Б",
    };
}

/// <summary>
/// The "модели" folder: the user drops a GGUF in, OLI serves it.
///
/// This is deliberately dumb and predictable — no download manager, no hidden cache. The
/// file the user sees in Explorer is the file llama-server loads, and the folder path is
/// printed in the UI so there is nothing to guess.
/// </summary>
public static class LocalModelFolder
{
    /// <summary>Gigabytes below which a file is certainly not a usable model (a broken download).</summary>
    public const long MinimumPlausibleBytes = 100L * 1024 * 1024;

    /// <summary>Every .gguf in the folder and its subfolders, biggest first, without split tails.</summary>
    public static IReadOnlyList<LocalModel> Scan(string? folder = null)
    {
        var root = folder ?? AppPaths.ModelsRoot;
        var found = new List<LocalModel>();
        if (!Directory.Exists(root)) return found;

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(root, "*.gguf", SearchOption.AllDirectories);
        }
        catch (Exception ex)
        {
            OliLog.Warning("MODELS", "Не удалось прочитать папку моделей: " + ex.Message);
            return found;
        }

        foreach (var path in files)
        {
            var model = Inspect(path);
            if (model is not null) found.Add(model);
        }

        // A split model is one model: keep part 1, hide 00002-of-00003.
        return found
            .Where(m => !m.IsSplitPart)
            .OrderByDescending(m => m.SizeBytes)
            .ToList();
    }

    /// <summary>Reads one file's header and name. Returns null for anything unusable.</summary>
    public static LocalModel? Inspect(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;

            var header = ReadHeader(path);
            var quantization = GuessQuantization(info.Name);
            return new LocalModel(
                info.FullName,
                info.Name,
                info.Length,
                quantization.Length > 0 ? quantization : (header.MagicOk ? "GGUF" : "не GGUF"),
                header.Architecture,
                header.ContextSize);
        }
        catch (Exception ex)
        {
            OliLog.Warning("MODELS", $"Файл {Path.GetFileName(path)} не прочитан: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// True when the first four bytes are "GGUF". This single check saves the user from the
    /// classic failure: a .gguf that is actually an HTML page from a failed download
    /// (llama-server then dies with "failed to load model").
    /// </summary>
    public static bool LooksLikeGguf(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> magic = stackalloc byte[4];
            return stream.Read(magic) == 4 &&
                   magic[0] == (byte)'G' && magic[1] == (byte)'G' &&
                   magic[2] == (byte)'U' && magic[3] == (byte)'F';
        }
        catch
        {
            return false;
        }
    }

    public static string GuessQuantization(string fileName)
    {
        var upper = fileName.ToUpperInvariant();
        string[] known =
        [
            "Q8_K", "Q8_0", "Q6_K", "Q5_K_M", "Q5_K_S", "Q5_1", "Q5_0",
            "Q4_K_M", "Q4_K_S", "Q4_1", "Q4_0", "Q3_K_M", "Q3_K_S", "Q2_K",
            "IQ4_XS", "IQ4_NL", "IQ3_XXS", "IQ3_M", "IQ2_M", "IQ2_XS", "BF16", "F16", "F32",
        ];
        return known.FirstOrDefault(upper.Contains) ?? "";
    }

    /// <summary>Picks the model to serve: the file the user chose, else the biggest valid one.</summary>
    public static LocalModel? Pick(string? preferredPath, string? folder = null, long minimumBytes = MinimumPlausibleBytes)
    {
        var all = Scan(folder);
        if (all.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(preferredPath))
        {
            var exact = all.FirstOrDefault(m =>
                string.Equals(m.Path, preferredPath, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(m.FileName, Path.GetFileName(preferredPath), StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact;
        }
        // Never hand llama-server a file that is obviously broken when a good one exists.
        return all.FirstOrDefault(m => LooksLikeGguf(m.Path) && m.SizeBytes >= minimumBytes) ??
               all.FirstOrDefault(m => LooksLikeGguf(m.Path)) ??
               all[0];
    }

    /// <summary>
    /// Why llama-server will fail with this file, or an empty string when it looks fine.
    /// <paramref name="minimumBytes"/> is a parameter so tests can use tiny files while the
    /// real rule stays "a model smaller than 100 MB is an unfinished download".
    /// </summary>
    public static string Problem(LocalModel model, long minimumBytes = MinimumPlausibleBytes)
    {
        if (!LooksLikeGguf(model.Path))
            return $"{model.FileName} — это не GGUF-модель (файл повреждён или скачался как страница сайта).";
        if (model.SizeBytes < minimumBytes)
            return $"{model.FileName} слишком мал ({TextFormats.Size(model.SizeBytes)}) — скачивание не завершилось.";
        return "";
    }

    /// <summary>Creates the folder and puts a short read-me next to the models.</summary>
    public static string Ensure(string? folder = null)
    {
        var root = folder ?? AppPaths.ModelsRoot;
        Directory.CreateDirectory(root);
        var readme = Path.Combine(root, "ЧТО-СЮДА-КЛАСТЬ.txt");
        if (File.Exists(readme)) return root;

        try
        {
            File.WriteAllText(readme,
                "Папка моделей OLI\r\n" +
                "==================\r\n\r\n" +
                "1. Скопируйте сюда файл модели с расширением .gguf (например qwen2.5-7b-instruct-q4_k_m.gguf).\r\n" +
                "2. В OLI: Настройки → Модель → «Обновить список» → выберите файл.\r\n" +
                "3. Нажмите «Запустить движок» — OLI поднимет llama-server с этим файлом.\r\n\r\n" +
                "Что важно:\r\n" +
                "  • файл должен быть целым: OLI проверит заголовок GGUF и размер;\r\n" +
                "  • папки внутри тоже просматриваются — можно раскладывать по семействам;\r\n" +
                "  • разбитые модели (…-00001-of-00003.gguf) достаточно положить все части в одну папку;\r\n" +
                "  • модели не удаляются при обновлении OLI и при сбросе настроек.\r\n");
        }
        catch (Exception ex)
        {
            OliLog.Warning("MODELS", "Не удалось создать подсказку в папке моделей: " + ex.Message);
        }
        return root;
    }

    // ---------------------------------------------------------------- header

    private readonly record struct Header(bool MagicOk, string Architecture, int ContextSize);

    /// <summary>
    /// Minimal GGUF header read: magic, version, and the general.architecture /
    /// general.context_length metadata when they are easy to reach. Never throws.
    /// </summary>
    private static Header ReadHeader(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);
            if (stream.Length < 24) return new Header(false, "", 0);

            var magic = reader.ReadBytes(4);
            if (magic.Length != 4 || magic[0] != 'G' || magic[1] != 'G' || magic[2] != 'U' || magic[3] != 'F')
                return new Header(false, "", 0);

            var version = reader.ReadUInt32();
            if (version is < 1 or > 10) return new Header(true, "", 0);

            _ = reader.ReadUInt64(); // tensor count
            var kvCount = reader.ReadUInt64();

            var architecture = "";
            var context = 0;
            // Header metadata is small; a handful of entries is enough to find the two we want.
            for (ulong i = 0; i < kvCount && i < 96 && stream.Position < stream.Length; i++)
            {
                var key = ReadString(reader);
                if (key.Length == 0) break;
                var type = reader.ReadUInt32();

                object? value;
                switch (type)
                {
                    case 0: value = reader.ReadByte(); break;
                    case 1: value = reader.ReadSByte(); break;
                    case 2: value = reader.ReadUInt16(); break;
                    case 3: value = reader.ReadInt16(); break;
                    case 4: value = reader.ReadUInt32(); break;
                    case 5: value = reader.ReadInt32(); break;
                    case 6: value = reader.ReadSingle(); break;
                    case 7: value = reader.ReadBoolean(); break;
                    case 8: value = ReadString(reader); break;
                    case 10: value = reader.ReadUInt64(); break;
                    case 11: value = reader.ReadInt64(); break;
                    case 12: value = reader.ReadDouble(); break;
                    default:
                        // Arrays (tokenizer vocab, huge) and unknown types: stop reading here.
                        return new Header(true, architecture, context);
                }

                if (key == "general.architecture" && value is string text) architecture = text;
                else if (key == "general.context_length" && value is not null)
                {
                    try { context = Convert.ToInt32(value); } catch { /* keep 0 */ }
                }
                else if (key.EndsWith(".context_length", StringComparison.Ordinal) && context == 0 && value is not null)
                {
                    try { context = Convert.ToInt32(value); } catch { /* keep 0 */ }
                }
            }

            return new Header(true, architecture, context);
        }
        catch
        {
            return new Header(false, "", 0);
        }
    }

    private static string ReadString(BinaryReader reader)
    {
        var length = reader.ReadUInt64();
        if (length == 0 || length > 4096) return "";
        var bytes = reader.ReadBytes((int)length);
        return System.Text.Encoding.UTF8.GetString(bytes);
    }
}
