using System.Text.Json;
using System.Text.Json.Serialization;
using OLI.Core;

namespace OLI.Server.Accounts;

/// <summary>
/// File-backed API keys next to accounts.json.
///
/// Kept in its own file on purpose: keys are secrets with a lifecycle of their own (create,
/// revoke, expire), and mixing them into the account database makes "reset user data" and
/// backups harder to reason about.
/// </summary>
public sealed class ApiKeyStore
{
    private readonly string _file;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<ApiKeyRecord> _keys = [];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public ApiKeyStore(string file)
    {
        _file = file;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        Load();
    }

    private void Load()
    {
        try
        {
            _keys = File.Exists(_file)
                ? JsonSerializer.Deserialize<List<ApiKeyRecord>>(File.ReadAllText(_file)) ?? []
                : [];
        }
        catch (Exception ex)
        {
            OliLog.Error("SERVER", $"apikeys.json повреждён: {ex.Message}; создаю резервную копию");
            try
            {
                var backup = _file + $".corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}.bak";
                File.Copy(_file, backup, true);
            }
            catch { /* nothing else to do */ }
            _keys = [];
        }
    }

    private async Task PersistAsync()
    {
        var temp = _file + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(_keys, JsonOptions));
        File.Move(temp, _file, true);
    }

    public IReadOnlyList<ApiKeyRecord> List()
    {
        lock (_keys) return _keys.ToList();
    }

    /// <summary>
    /// Creates a key. Returns the secret exactly once — it is not stored anywhere in clear.
    /// </summary>
    public async Task<(ApiKeyRecord? Record, string Secret, string? Error)> CreateAsync(
        string name, string accountId, ApiKeyScope scope, DateTimeOffset? expiresAt)
    {
        var cleanName = (name ?? "").Trim();
        if (cleanName.Length > 64) return (null, "", "Название ключа слишком длинное (до 64 символов).");
        if (cleanName.Length == 0) cleanName = "Ключ " + DateTime.Now.ToString("dd.MM.yyyy HH:mm");

        var secret = ApiKeys.Create();
        var record = new ApiKeyRecord
        {
            Name = cleanName,
            Prefix = secret[..(ApiKeys.Prefix.Length + 4)],
            KeyHash = ApiKeys.Hash(secret),
            AccountId = accountId,
            Scope = scope,
            ExpiresAt = expiresAt,
        };

        await _gate.WaitAsync();
        try
        {
            _keys.Add(record);
            await PersistAsync();
        }
        finally { _gate.Release(); }

        OliLog.Info("SERVER", $"Создан API-ключ «{cleanName}» ({record.Prefix}…, доступ {scope})");
        return (record, secret, null);
    }

    /// <summary>Finds a key by its secret. Also records the last use, throttled to once a minute.</summary>
    public ApiKeyRecord? Resolve(string secret, out string accountId)
    {
        accountId = "";
        if (!ApiKeys.LooksLikeKey(secret)) return null;
        var hash = ApiKeys.Hash(secret);

        ApiKeyRecord? record;
        lock (_keys) record = _keys.FirstOrDefault(k => k.KeyHash == hash);
        if (record is null || record.Revoked || record.IsExpired) return null;

        accountId = record.AccountId;
        if (record.LastUsedAt is null || DateTimeOffset.UtcNow - record.LastUsedAt > TimeSpan.FromMinutes(1))
        {
            record.LastUsedAt = DateTimeOffset.UtcNow;
            // Fire and forget: a failed timestamp write must not fail the request.
            _ = PersistSafeAsync();
        }
        return record;
    }

    private async Task PersistSafeAsync()
    {
        try
        {
            await _gate.WaitAsync();
            try { await PersistAsync(); }
            finally { _gate.Release(); }
        }
        catch (Exception ex)
        {
            OliLog.Warning("SERVER", "Не удалось сохранить время использования ключа: " + ex.Message);
        }
    }

    public async Task<bool> RevokeAsync(string idOrPrefix)
    {
        await _gate.WaitAsync();
        try
        {
            var record = _keys.FirstOrDefault(k => k.Id == idOrPrefix || k.Prefix == idOrPrefix);
            if (record is null) return false;
            record.Revoked = true;
            await PersistAsync();
            OliLog.Info("SERVER", $"API-ключ «{record.Name}» ({record.Prefix}…) отозван");
            return true;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Deletes the record entirely (the hash then matches nothing).</summary>
    public async Task<bool> DeleteAsync(string idOrPrefix)
    {
        await _gate.WaitAsync();
        try
        {
            var removed = _keys.RemoveAll(k => k.Id == idOrPrefix || k.Prefix == idOrPrefix);
            if (removed == 0) return false;
            await PersistAsync();
            return true;
        }
        finally { _gate.Release(); }
    }
}
