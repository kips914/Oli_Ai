using OLI.Core;
using OLI.Server.Accounts;

namespace OLI.Server;

/// <summary>
/// Terminal side of API keys: create, list, revoke — and print the addresses to use.
///
/// Exists because the first thing anyone does with an API is try it from a terminal. Requiring
/// the GUI to mint a key, and then a second window to find the URL, is exactly the friction
/// this removes.
/// </summary>
public static class ApiKeyCommands
{
    private static readonly string DataRoot = Path.Combine(AppPaths.DataRoot, "server");

    public static async Task<int> RunAsync(string[] args)
    {
        ConsoleUi.Prepare("OLI API-ключи");
        AppPaths.EnsureDirectories();

        var action = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        var store = new ApiKeyStore(Path.Combine(DataRoot, "apikeys.json"));
        var accounts = new AccountStore(Path.Combine(DataRoot, "accounts.json"));

        return action switch
        {
            "new" or "create" or "add" => await CreateAsync(store, accounts, args.Skip(1).ToArray()),
            "list" or "ls" => List(store),
            "revoke" => await RevokeAsync(store, args.Skip(1).ToArray()),
            "delete" or "rm" => await DeleteAsync(store, args.Skip(1).ToArray()),
            "help" or "-h" or "--help" => Help(),
            _ => Unknown(action),
        };
    }

    private static async Task<int> CreateAsync(ApiKeyStore store, AccountStore accounts, string[] args)
    {
        var name = "";
        var scope = ApiKeyScope.Chat;
        int? days = null;

        for (var i = 0; i < args.Length; i++)
        {
            var next = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                case "-n" or "--name" when next is not null: name = next; i++; break;
                case "-s" or "--scope" when next is not null:
                    if (!Enum.TryParse<ApiKeyScope>(next, true, out scope))
                    {
                        Console.Error.WriteLine($"Неизвестный доступ «{next}». Допустимо: chat, files, admin.");
                        return 2;
                    }
                    i++;
                    break;
                case "-d" or "--days" when int.TryParse(next, out var parsedDays): days = parsedDays; i++; break;
                default:
                    if (!args[i].StartsWith('-') && name.Length == 0) name = args[i];
                    break;
            }
        }

        // The key needs an account to act as. Its password is random and thrown away: nobody
        // logs in as "key-…", the key IS the credential.
        var userName = "key-" + Guid.NewGuid().ToString("N")[..10];
        var (account, error) = await accounts.RegisterAsync(userName, ApiKeys.Create() + "Aa1", name, "api-key");
        if (account is null)
        {
            Console.Error.WriteLine("Не удалось создать пользователя для ключа: " + error);
            return 1;
        }

        await accounts.SetQuotaAsync(account.Id, new ServerOptions().UserQuotaBytes);
        account.IsAdmin = scope == ApiKeyScope.Admin;

        var (record, secret, keyError) = await store.CreateAsync(
            name, account.Id, scope, days is > 0 ? DateTimeOffset.UtcNow.AddDays(days.Value) : null);
        if (record is null)
        {
            Console.Error.WriteLine(keyError ?? "Не удалось создать ключ.");
            return 1;
        }

        var port = SettingsStore.Load().Server.Port;
        var lan = NetworkAddresses.LocalDetailed().FirstOrDefault(a => a.IsWifiOrEthernet)?.Address;

        Console.WriteLine();
        Console.WriteLine(" Ключ создан. Он показывается ОДИН раз — сохраните его сейчас.");
        Console.WriteLine();
        Console.WriteLine($"   {secret}");
        Console.WriteLine();
        Console.WriteLine($" Имя:        {record.Name}");
        Console.WriteLine($" Доступ:     {record.Scope.ToString().ToLowerInvariant()}");
        var expires = record.ExpiresAt is null
            ? "бессрочно"
            : "до " + record.ExpiresAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        Console.WriteLine($" Действует:  {expires}");
        Console.WriteLine();
        Console.WriteLine(" Проверить из терминала:");
        Console.WriteLine($"   curl http://127.0.0.1:{port}/v1/models -H \\"Authorization: Bearer {secret}\\"");
        if (lan is not null)
            Console.WriteLine($"   curl http://{lan}:{port}/v1/models -H \\"Authorization: Bearer {secret}\\"");
        Console.WriteLine();
        Console.WriteLine(" В сторонней программе (Cursor, Open WebUI, ChatBox):");
        Console.WriteLine($"   адрес API: http://{(lan ?? "127.0.0.1")}:{port}/v1");
        Console.WriteLine($"   модель:    oli");
        Console.WriteLine($"   ключ:      {secret}");
        Console.WriteLine();
        return 0;
    }

    private static int List(ApiKeyStore store)
    {
        var keys = store.List();
        if (keys.Count == 0)
        {
            Console.WriteLine("Ключей пока нет. Создать: OLI.Server.exe key new -n \"Cursor\"");
            return 0;
        }

        Console.WriteLine($"{"КЛЮЧ",-14} {"ИМЯ",-24} {"ДОСТУП",-8} {"СОСТОЯНИЕ",-10} ПОСЛЕДНИЙ РАЗ");
        foreach (var key in keys.OrderBy(k => k.CreatedAt))
        {
            var used = key.LastUsedAt is null ? "никогда" : key.LastUsedAt.Value.ToLocalTime().ToString("dd.MM HH:mm");
            Console.WriteLine($"{key.Prefix + "…",-14} {Trim(key.Name, 24),-24} {key.Scope.ToString().ToLowerInvariant(),-8} {key.State,-10} {used}");
        }
        Console.WriteLine();
        Console.WriteLine("Отозвать: OLI.Server.exe key revoke <ключ или id>");
        return 0;
    }

    private static async Task<int> RevokeAsync(ApiKeyStore store, string[] args)
    {
        var id = args.FirstOrDefault(a => !a.StartsWith('-'));
        if (string.IsNullOrWhiteSpace(id))
        {
            Console.Error.WriteLine("Укажите ключ: OLI.Server.exe key revoke oli_ab12…");
            return 2;
        }
        var normalized = id.EndsWith('…') ? id[..^1] : id;
        if (!await store.RevokeAsync(normalized))
        {
            Console.Error.WriteLine("Ключ не найден. Посмотрите список: OLI.Server.exe key list");
            return 1;
        }
        Console.WriteLine("Ключ отозван: запросы с ним больше не принимаются.");
        return 0;
    }

    private static async Task<int> DeleteAsync(ApiKeyStore store, string[] args)
    {
        var id = args.FirstOrDefault(a => !a.StartsWith('-'));
        if (string.IsNullOrWhiteSpace(id))
        {
            Console.Error.WriteLine("Укажите ключ: OLI.Server.exe key delete oli_ab12…");
            return 2;
        }
        var normalized = id.EndsWith('…') ? id[..^1] : id;
        return await store.DeleteAsync(normalized)
            ? Print("Ключ удалён.")
            : Fail("Ключ не найден.");
    }

    /// <summary>Addresses to paste into a phone, a tunnel or another program.</summary>
    public static int PrintAddresses(int port)
    {
        ConsoleUi.Prepare("OLI адреса");
        var all = NetworkAddresses.LocalDetailed();

        Console.WriteLine($" OLI Server, порт {port}");
        Console.WriteLine();
        Console.WriteLine($"   на этом ПК:     http://127.0.0.1:{port}");
        foreach (var address in all.Where(a => a.IsWifiOrEthernet))
            Console.WriteLine($"   по Wi-Fi:       http://{address.Address}:{port}");
        foreach (var address in all.Where(a => !a.IsWifiOrEthernet && !NetworkAddresses.IsVirtualAddress(a.Address)))
            Console.WriteLine($"   другой интерфейс: http://{address.Address}:{port}");

        var tunnel = SettingsStore.Load().Server.Tunnel;
        var fixedAddress = TunnelAddress.Normalize(tunnel.FixedAddress);
        var publicUrl = fixedAddress.Length > 0 ? fixedAddress : tunnel.LastPublicUrl;
        if (!string.IsNullOrWhiteSpace(publicUrl))
            Console.WriteLine($"   из интернета:   {publicUrl}");

        Console.WriteLine();
        Console.WriteLine(" Для сторонних программ адрес API заканчивается на /v1:");
        Console.WriteLine($"   http://127.0.0.1:{port}/v1    (ключ: OLI.Server.exe key new)");
        Console.WriteLine();
        Console.WriteLine(" Телефону адрес вводить не нужно: «Найти мой ПК» или код подключения из пульта админа.");
        return 0;
    }

    private static int Help()
    {
        Console.WriteLine("OLI Server — ключи и адреса");
        Console.WriteLine("  key new [-n имя] [-s chat|files|admin] [--days N]   создать ключ (показывается один раз)");
        Console.WriteLine("  key list                                            список ключей");
        Console.WriteLine("  key revoke <ключ|id>                                отозвать ключ");
        Console.WriteLine("  key delete <ключ|id>                                удалить ключ");
        Console.WriteLine("  url [--port 8765]                                   адреса для телефона и /v1");
        Console.WriteLine("  serve [--port …]                                    запустить сервер");
        return 0;
    }

    private static int Unknown(string action)
    {
        Console.Error.WriteLine($"Неизвестное действие «{action}». Допустимо: new, list, revoke, delete, url.");
        return 2;
    }

    private static int Print(string message)
    {
        Console.WriteLine(message);
        return 0;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    private static string Trim(string value, int max) =>
        value.Length <= max ? value : value[..(max - 1)] + "…";
}
