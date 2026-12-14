using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KSLauncher.App.Services;

public sealed record FriendModInfo(
    string Slug,
    string Title,
    string? ProjectId = null
);

public sealed record FriendModpackInfo(
    string ProjectId,
    string Slug,
    string Title,
    string Version,
    string Loader
);

public sealed class FriendPresence
{
    public bool IsOnline { get; set; }
    public bool IsPlaying { get; set; }
    public string? ServerName { get; set; }
    public string? ServerIp { get; set; }
    public int ServerPort { get; set; } = 25565;
    public string? GameVersion { get; set; }
    public string? Loader { get; set; } = "vanilla";
    public List<FriendModInfo> Mods { get; set; } = new();
    public FriendModpackInfo? Modpack { get; set; }
    public bool IsLocalHostedServer { get; set; }

    public bool HasMods => Mods.Count > 0;
    public bool HasModpack => Modpack != null;
    public bool CanJoinServer => IsOnline && !string.IsNullOrWhiteSpace(ServerIp);
}

public sealed class FriendProfile
{
    public string FriendId { get; set; } = "";
    public string Username { get; set; } = "";
    public string AccountSystem { get; set; } = "Offline";
    public bool IsTestFriend { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastSeenUtc { get; set; }
    public FriendPresence Presence { get; set; } = new();

    public string SystemBadge => AccountSystem switch
    {
        "KS System" => "KS",
        "Microsoft" => "MS",
        "Ely.by" => "ELY",
        _ => "OFFLINE"
    };

    public string OnlineBadgeText => Presence.IsOnline ? "В сети" : "Не в сети";
    public string OnlineBadgeBg => Presence.IsOnline ? "#143025" : "#1C211E";
    public string OnlineBadgeBorder => Presence.IsOnline ? "#245C45" : "#2D3631";

    public string StatusText
    {
        get
        {
            if (!Presence.IsOnline) return "Не в сети";
            if (!Presence.IsPlaying) return "В сети • в лаунчере";
            if (Presence.HasModpack)
                return $"В сети • сборка «{Presence.Modpack!.Title}» ({Presence.GameVersion})";
            if (Presence.HasMods)
                return $"В сети • сервер {Presence.ServerName ?? Presence.ServerIp} • {Presence.GameVersion} ({Presence.Loader}, {Presence.Mods.Count} мод.)";
            if (!string.IsNullOrWhiteSpace(Presence.ServerIp))
                return $"В сети • сервер {Presence.ServerName ?? Presence.ServerIp} • {Presence.GameVersion} ({Presence.Loader})";
            return $"В сети • играет в Minecraft {Presence.GameVersion} ({Presence.Loader})";
        }
    }

    public string StatusColor => !Presence.IsOnline ? "#6B7B73" : (Presence.IsPlaying ? "#34D399" : "#38BDF8");
    public string AvatarGlyph => string.IsNullOrWhiteSpace(Username) ? "✦" : Username.Trim()[0].ToString().ToUpperInvariant();
    public string AvatarStart => AvatarPaletteFor(Username, false);
    public string AvatarEnd => AvatarPaletteFor(Username, true);
    public static string AvatarPaletteFor(string name, bool end)
    {
        string[][] colors = [["#F97316", "#DB2777"], ["#06B6D4", "#4F46E5"], ["#84CC16", "#0D9488"], ["#F43F5E", "#7C3AED"], ["#EAB308", "#EA580C"], ["#14B8A6", "#2563EB"]];
        var i = (uint)StringComparer.OrdinalIgnoreCase.GetHashCode(name ?? "") % (uint)colors.Length;
        return colors[i][end ? 1 : 0];
    }
}

public sealed class FriendRequestItem
{
    public string RequestId { get; set; } = "";
    public string FriendId { get; set; } = "";
    public string Username { get; set; } = "";
    public string AccountSystem { get; set; } = "Offline";
    public bool IsOnline { get; set; }
    public long CreatedAt { get; set; }
    public string AvatarGlyph => string.IsNullOrWhiteSpace(Username) ? "✦" : Username.Trim()[0].ToString().ToUpperInvariant();
    public string AvatarStart => FriendProfile.AvatarPaletteFor(Username, false);
    public string AvatarEnd => FriendProfile.AvatarPaletteFor(Username, true);

    public string SystemBadge => AccountSystem switch
    {
        "KS System" => "KS",
        "Microsoft" => "MS",
        "Ely.by" => "ELY",
        _ => "OFFLINE"
    };

    public string OnlineBadgeText => IsOnline ? "В сети" : "Не в сети";
    public string StatusColor => IsOnline ? "#34D399" : "#6B7B73";
    public string OnlineBadgeBg => IsOnline ? "#143025" : "#1C211E";
    public string OnlineBadgeBorder => IsOnline ? "#245C45" : "#2D3631";
}

public sealed class FriendInvite
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string FromFriendId { get; set; } = "";
    public string FromUsername { get; set; } = "";
    public string FromAccountSystem { get; set; } = "Offline";
    public string ServerName { get; set; } = "";
    public string ServerIp { get; set; } = "";
    public int ServerPort { get; set; } = 25565;
    public string GameVersion { get; set; } = "1.20.4";
    public string Loader { get; set; } = "fabric";
    public List<FriendModInfo> Mods { get; set; } = new();
    public FriendModpackInfo? Modpack { get; set; }
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;

    public string Description => Modpack != null
        ? $"{FromUsername} ({FromAccountSystem}) зовёт вас в сборку «{Modpack.Title}» ({GameVersion} • {Loader}) на сервер {ServerIp}:{ServerPort}"
        : $"{FromUsername} ({FromAccountSystem}) зовёт вас на сервер {ServerIp}:{ServerPort} ({GameVersion} • {Loader})";
}

public sealed record FriendRequestSendResult(bool AutoAccepted, string TargetFriendId, string TargetUsername);

internal sealed class FriendsStoreData
{
    public string MyFriendCode { get; set; } = "";
    public List<FriendProfile> Friends { get; set; } = new();
}

internal sealed class LanPacket
{
    public string Kind { get; set; } = "presence"; // "presence" | "invite" | "offline"
    public string FriendId { get; set; } = "";
    public string Username { get; set; } = "";
    public string AccountSystem { get; set; } = "";
    public string? TargetFriendId { get; set; }
    public FriendPresence? Presence { get; set; }
    public FriendInvite? Invite { get; set; }
}

internal sealed class CloudFriendDto
{
    public string? FriendId { get; set; }
    public string? Username { get; set; }
    public string? AccountSystem { get; set; }
    public long LastSeenAt { get; set; }
    public FriendPresence? Presence { get; set; }
}

internal sealed class CloudListsResponse
{
    public bool Ok { get; set; }
    public string? Status { get; set; }
    public string? Error { get; set; }
    public long ServerTime { get; set; }
    public List<CloudFriendDto>? Friends { get; set; }
    public List<FriendRequestItem>? IncomingRequests { get; set; }
    public List<FriendRequestItem>? OutgoingRequests { get; set; }
    public List<FriendInvite>? Invites { get; set; }
}

internal sealed class CloudLookupResponse
{
    public List<CloudFriendDto>? Matches { get; set; }
}

public sealed class FriendsService : IDisposable
{
    private const int LanPort = 25577;
    private static readonly TimeSpan LanFreshTimeout = TimeSpan.FromSeconds(20);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions ReadJsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    private readonly string _filePath;
    private readonly object _syncLock = new();
    private FriendsStoreData _data = new();
    private List<FriendRequestItem> _incomingRequests = new();
    private List<FriendRequestItem> _outgoingRequests = new();
    private UdpClient? _udpListener;
    private CancellationTokenSource? _syncCts;
    private readonly SemaphoreSlim _cloudSyncSignal = new(0, 1);
    private Func<string>? _getWorkerUrl;
    private Func<(string Username, string AccountSystem, FriendPresence Presence)>? _getMyState;
    private readonly List<FriendInvite> _pendingInvites = new();
    private readonly HashSet<string> _seenInviteIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _lastLanSeenUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _lastCloudOnlineUtc = new(StringComparer.OrdinalIgnoreCase);

    public event Action? FriendsChanged;
    public event Action<FriendInvite>? InviteReceived;

    public string MyFriendCode => _data.MyFriendCode;
    public IReadOnlyList<FriendProfile> Friends
    {
        get { lock (_syncLock) return _data.Friends.ToList(); }
    }
    public IReadOnlyList<FriendRequestItem> IncomingRequests
    {
        get { lock (_syncLock) return _incomingRequests.ToList(); }
    }
    public IReadOnlyList<FriendRequestItem> OutgoingRequests
    {
        get { lock (_syncLock) return _outgoingRequests.ToList(); }
    }
    public IReadOnlyList<FriendInvite> PendingInvites
    {
        get { lock (_syncLock) return _pendingInvites.ToList(); }
    }

    public FriendsService()
    {
        _filePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KSLauncher", "ks-friends.json");
        Load();
    }

    private void Load()
    {
        if (File.Exists(_filePath))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<FriendsStoreData>(File.ReadAllText(_filePath), ReadJsonOptions);
                if (loaded != null)
                {
                    _data = loaded;
                }
            }
            catch { }
        }

        if (string.IsNullOrWhiteSpace(_data.MyFriendCode) || !IsEightDigitKsCode(_data.MyFriendCode))
        {
            _data.MyFriendCode = GenerateFriendCode();
            Save();
        }

        foreach (var f in _data.Friends)
        {
            f.Presence ??= new FriendPresence();
            f.Presence.IsOnline = false;
            f.Presence.IsPlaying = false;
        }

        if (_data.Friends.RemoveAll(f => f.IsTestFriend) > 0)
        {
            Save();
        }
    }

    private static bool IsEightDigitKsCode(string code)
    {
        if (!code.StartsWith("KS-", StringComparison.OrdinalIgnoreCase)) return false;
        var digits = code[3..];
        return digits.Length == 8 && digits.All(char.IsDigit);
    }

    public static string? TryNormalizeKsCode(string raw)
    {
        var trimmed = raw.Trim().ToUpperInvariant();
        if (trimmed.StartsWith("KS-", StringComparison.Ordinal) && trimmed.Length == 11 && trimmed[3..].All(char.IsDigit))
            return trimmed;
        if (trimmed.Length == 8 && trimmed.All(char.IsDigit))
            return $"KS-{trimmed}";
        return null;
    }

    private static bool IsPlaceholderUsername(string? username, string friendId)
    {
        if (string.IsNullOrWhiteSpace(username)) return true;
        var codeDigits = friendId.StartsWith("KS-", StringComparison.OrdinalIgnoreCase) && friendId.Length == 11 ? friendId[3..] : friendId;
        return username.Equals($"Игрок {codeDigits}", StringComparison.OrdinalIgnoreCase)
            || username.Equals(friendId, StringComparison.OrdinalIgnoreCase);
    }

    private void Save()
    {
        try
        {
            FriendsStoreData snapshot;
            lock (_syncLock)
            {
                snapshot = new FriendsStoreData
                {
                    MyFriendCode = _data.MyFriendCode,
                    Friends = _data.Friends.ToList()
                };
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            File.WriteAllText(_filePath, JsonSerializer.Serialize(snapshot, JsonOptions));
        }
        catch { }
    }

    private static string GenerateFriendCode()
    {
        var num = RandomNumberGenerator.GetInt32(10_000_000, 100_000_000);
        return $"KS-{num}";
    }

    public async Task<FriendRequestSendResult> SendFriendRequestAsync(string identifier, string workerBaseUrl, CancellationToken cancellationToken = default)
    {
        var raw = (identifier ?? "").Trim();
        if (string.IsNullOrWhiteSpace(raw))
            throw new ArgumentException("Введите ник или ID друга (например KS-12345678).");

        if (string.IsNullOrWhiteSpace(workerBaseUrl) || !Uri.TryCreate(workerBaseUrl.Trim(), UriKind.Absolute, out var root))
            throw new InvalidOperationException("Не настроен адрес сервера KS Friends.");

        var code = TryNormalizeKsCode(raw);
        var cleanNick = raw;
        if (code == null)
        {
            if (cleanNick.EndsWith(".ms", StringComparison.OrdinalIgnoreCase)) cleanNick = cleanNick[..^3];
            else if (cleanNick.EndsWith(".ely", StringComparison.OrdinalIgnoreCase)) cleanNick = cleanNick[..^4];
            else if (cleanNick.EndsWith(".ks", StringComparison.OrdinalIgnoreCase)) cleanNick = cleanNick[..^3];
            else if (cleanNick.EndsWith(".offline", StringComparison.OrdinalIgnoreCase)) cleanNick = cleanNick[..^8];
        }

        var query = code ?? cleanNick;
        List<CloudFriendDto>? matches = null;
        using (var lookupResp = await Http.GetAsync(new Uri(root, $"/v1/friends/lookup?q={Uri.EscapeDataString(query)}"), cancellationToken))
        {
            if (!lookupResp.IsSuccessStatusCode)
                throw new InvalidOperationException($"Не удалось найти игрока в KS Friends (HTTP {(int)lookupResp.StatusCode}).");
            var dto = await lookupResp.Content.ReadFromJsonAsync<CloudLookupResponse>(ReadJsonOptions, cancellationToken);
            matches = dto?.Matches ?? new List<CloudFriendDto>();
        }

        if (matches != null && matches.Count > 1 && code == null)
        {
            var lines = matches.Select(m =>
            {
                var st = m.Presence?.IsOnline == true ? "В сети" : "Не в сети";
                return $"• {m.Username} ({m.FriendId} • {m.AccountSystem} • {st})";
            });
            throw new InvalidOperationException(
                $"Найдено несколько игроков с ником «{cleanNick}»:\n{string.Join("\n", lines)}\n\nЧтобы не перепутать друга, введите его точный KS-ID.");
        }

        string targetId;
        string targetNick;
        if (matches != null && matches.Count >= 1)
        {
            var m = matches[0];
            targetId = TryNormalizeKsCode(m.FriendId ?? "") ?? code ?? throw new InvalidOperationException("Сервер вернул некорректный ID друга.");
            targetNick = !string.IsNullOrWhiteSpace(m.Username) ? m.Username! : $"Игрок {targetId[3..]}";
        }
        else
        {
            throw new InvalidOperationException(
                code != null
                    ? $"ID {code} пока не найден. Попросите друга открыть лаунчер и подключиться к KS Friends, затем повторите поиск."
                    : $"Игрок с ником «{cleanNick}» не найден в сети KS Friends. Попросите друга открыть лаунчер и подключиться к KS Friends.");
        }

        if (targetId.Equals(_data.MyFriendCode, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Нельзя отправить запрос в друзья самому себе.");

        using var reqResp = await Http.PostAsJsonAsync(new Uri(root, "/v1/friends/request"), new
        {
            fromFriendId = _data.MyFriendCode,
            targetFriendId = targetId
        }, cancellationToken);

        var body = await reqResp.Content.ReadAsStringAsync(cancellationToken);
        CloudListsResponse? lists = null;
        try { lists = JsonSerializer.Deserialize<CloudListsResponse>(body, ReadJsonOptions); } catch { }

        if (!reqResp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(!string.IsNullOrWhiteSpace(lists?.Error)
                ? lists!.Error
                : $"Не удалось отправить запрос в друзья (HTTP {(int)reqResp.StatusCode}).");
        }

        if (lists != null)
            ApplyCloudLists(lists, DateTime.UtcNow);

        bool accepted = string.Equals(lists?.Status, "accepted", StringComparison.OrdinalIgnoreCase);
        return new FriendRequestSendResult(accepted, targetId, targetNick);
    }

    public async Task<bool> RespondFriendRequestAsync(string fromFriendId, bool accept, string workerBaseUrl, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workerBaseUrl) || !Uri.TryCreate(workerBaseUrl.Trim(), UriKind.Absolute, out var root))
            throw new InvalidOperationException("Не настроен сервер KS Friends.");

        using var resp = await Http.PostAsJsonAsync(new Uri(root, "/v1/friends/requests/respond"), new
        {
            myFriendId = _data.MyFriendCode,
            fromFriendId,
            action = accept ? "accept" : "decline"
        }, cancellationToken);

        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        CloudListsResponse? lists = null;
        try { lists = JsonSerializer.Deserialize<CloudListsResponse>(body, ReadJsonOptions); } catch { }

        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(!string.IsNullOrWhiteSpace(lists?.Error)
                ? lists!.Error
                : $"Ошибка обработки заявки (HTTP {(int)resp.StatusCode}).");
        }

        if (lists != null)
            ApplyCloudLists(lists, DateTime.UtcNow);
        return accept;
    }

    public async Task CancelOutgoingRequestAsync(string toFriendId, string workerBaseUrl, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workerBaseUrl) || !Uri.TryCreate(workerBaseUrl.Trim(), UriKind.Absolute, out var root))
            return;

        using var resp = await Http.PostAsJsonAsync(new Uri(root, "/v1/friends/requests/cancel"), new
        {
            myFriendId = _data.MyFriendCode,
            toFriendId
        }, cancellationToken);

        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Не удалось отменить запрос (HTTP {(int)resp.StatusCode}): {body}");
        var lists = JsonSerializer.Deserialize<CloudListsResponse>(body, ReadJsonOptions);
        if (lists != null) ApplyCloudLists(lists, DateTime.UtcNow);
    }

    public async Task RemoveFriendAsync(string friendId, string workerBaseUrl, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workerBaseUrl) || !Uri.TryCreate(workerBaseUrl.Trim(), UriKind.Absolute, out var root))
            throw new InvalidOperationException("Не настроен сервер KS Friends.");
        using var resp = await Http.PostAsJsonAsync(new Uri(root, "/v1/friends/remove"), new
        {
            myFriendId = _data.MyFriendCode,
            targetFriendId = friendId
        }, cancellationToken);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Не удалось удалить друга (HTTP {(int)resp.StatusCode}): {body}");
        var lists = JsonSerializer.Deserialize<CloudListsResponse>(body, ReadJsonOptions);
        if (lists == null) throw new InvalidOperationException("KS Friends вернул пустой ответ.");
        ApplyCloudLists(lists, DateTime.UtcNow);
    }

    public FriendProfile AddFriend(string identifier)
    {
        var raw = (identifier ?? "").Trim();
        if (string.IsNullOrWhiteSpace(raw))
            throw new ArgumentException("Введите ник или ID друга (например KS-12345678).");

        string username = raw;
        string friendId;
        string system = "Offline";

        var code = TryNormalizeKsCode(raw);
        if (code != null)
        {
            friendId = code;
            username = $"Игрок {code[3..]}";
        }
        else
        {
            if (raw.EndsWith(".ms", StringComparison.OrdinalIgnoreCase)) { username = raw[..^3]; system = "Microsoft"; }
            else if (raw.EndsWith(".ely", StringComparison.OrdinalIgnoreCase)) { username = raw[..^4]; system = "Ely.by"; }
            else if (raw.EndsWith(".ks", StringComparison.OrdinalIgnoreCase)) { username = raw[..^3]; system = "KS System"; }
            else if (raw.EndsWith(".offline", StringComparison.OrdinalIgnoreCase)) { username = raw[..^8]; system = "Offline"; }

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(username.ToLowerInvariant()));
            var num = (BitConverter.ToUInt32(hash, 0) % 90_000_000) + 10_000_000;
            friendId = $"KS-{num}";
        }

        if (friendId.Equals(_data.MyFriendCode, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Нельзя добавить собственный KS Friend ID в друзья.");

        FriendProfile friend;
        lock (_syncLock)
        {
            if (_data.Friends.Any(f => f.FriendId.Equals(friendId, StringComparison.OrdinalIgnoreCase)
                                      || (!IsPlaceholderUsername(username, friendId) && f.Username.Equals(username, StringComparison.OrdinalIgnoreCase))))
            {
                throw new InvalidOperationException($"Друг {username} ({friendId}) уже добавлен в список.");
            }

            friend = new FriendProfile
            {
                FriendId = friendId,
                Username = username,
                AccountSystem = system,
                IsTestFriend = false,
                AddedAt = DateTime.UtcNow,
                Presence = new FriendPresence { IsOnline = false }
            };

            _data.Friends.Insert(0, friend);
        }

        Save();
        FriendsChanged?.Invoke();
        return friend;
    }

    public static string EncodeInviteCode(FriendInvite invite)
    {
        var json = JsonSerializer.Serialize(invite);
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"KSINV:{b64}";
    }

    public static FriendInvite? TryDecodeInviteCode(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("KSINV:", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var b64 = trimmed[6..].Replace('-', '+').Replace('_', '/');
            switch (b64.Length % 4)
            {
                case 2: b64 += "=="; break;
                case 3: b64 += "="; break;
            }
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
            return JsonSerializer.Deserialize<FriendInvite>(json, ReadJsonOptions);
        }
        catch { return null; }
    }

    public void RemoveFriend(string friendId)
    {
        lock (_syncLock)
        {
            _data.Friends.RemoveAll(f => f.FriendId.Equals(friendId, StringComparison.OrdinalIgnoreCase));
            _lastLanSeenUtc.Remove(friendId);
            _lastCloudOnlineUtc.Remove(friendId);
        }
        Save();
        FriendsChanged?.Invoke();
    }

    public void DismissInvite(string inviteId)
    {
        lock (_syncLock)
        {
            _pendingInvites.RemoveAll(i => i.Id == inviteId);
        }
        FriendsChanged?.Invoke();
    }

    public void AddIncomingInvite(FriendInvite invite)
    {
        if (invite == null || string.IsNullOrWhiteSpace(invite.Id)) return;
        lock (_syncLock)
        {
            if (!_seenInviteIds.Add(invite.Id)) return;
            _pendingInvites.Insert(0, invite);
        }
        InviteReceived?.Invoke(invite);
        FriendsChanged?.Invoke();
    }

    public void StartSync(
        Func<string> getWorkerUrl,
        Func<(string Username, string AccountSystem, FriendPresence Presence)> getMyState)
    {
        _getWorkerUrl = getWorkerUrl;
        _getMyState = getMyState;
        if (_syncCts != null) return;

        _syncCts = new CancellationTokenSource();
        var token = _syncCts.Token;

        // 1. LAN UDP Listener
        _ = Task.Run(async () =>
        {
            try
            {
                _udpListener = new UdpClient();
                _udpListener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udpListener.Client.Bind(new IPEndPoint(IPAddress.Any, LanPort));

                while (!token.IsCancellationRequested)
                {
                    var result = await _udpListener.ReceiveAsync(token);
                    var json = Encoding.UTF8.GetString(result.Buffer);
                    var packet = JsonSerializer.Deserialize<LanPacket>(json, ReadJsonOptions);
                    if (packet == null || packet.FriendId.Equals(_data.MyFriendCode, StringComparison.OrdinalIgnoreCase)) continue;

                    if (packet.Kind == "presence" && packet.Presence != null)
                    {
                        bool profileChanged = false;
                        bool found = false;
                        lock (_syncLock)
                        {
                            var existing = _data.Friends.FirstOrDefault(f =>
                                f.FriendId.Equals(packet.FriendId, StringComparison.OrdinalIgnoreCase));
                            if (existing != null)
                            {
                                found = true;
                                if (!IsPlaceholderUsername(packet.Username, packet.FriendId) &&
                                    !string.Equals(existing.Username, packet.Username, StringComparison.Ordinal))
                                {
                                    existing.Username = packet.Username.Trim();
                                    profileChanged = true;
                                }
                                if (!string.IsNullOrWhiteSpace(packet.AccountSystem) &&
                                    !string.Equals(existing.AccountSystem, packet.AccountSystem, StringComparison.Ordinal))
                                {
                                    existing.AccountSystem = packet.AccountSystem;
                                    profileChanged = true;
                                }
                                existing.Presence = packet.Presence;
                                existing.LastSeenUtc = DateTime.UtcNow;
                                if (packet.Presence.IsOnline)
                                    _lastLanSeenUtc[existing.FriendId] = DateTime.UtcNow;
                                else
                                    _lastLanSeenUtc.Remove(existing.FriendId);
                            }
                        }
                        if (profileChanged) Save();
                        if (found) FriendsChanged?.Invoke();
                    }
                    else if (packet.Kind == "offline")
                    {
                        bool changed = false;
                        lock (_syncLock)
                        {
                            var existing = _data.Friends.FirstOrDefault(f =>
                                f.FriendId.Equals(packet.FriendId, StringComparison.OrdinalIgnoreCase));
                            if (existing != null)
                            {
                                _lastLanSeenUtc.Remove(existing.FriendId);
                                if (!_lastCloudOnlineUtc.ContainsKey(existing.FriendId))
                                {
                                    existing.Presence.IsOnline = false;
                                    existing.Presence.IsPlaying = false;
                                    existing.Presence.ServerIp = null;
                                    changed = true;
                                }
                            }
                        }
                        if (changed) FriendsChanged?.Invoke();
                    }
                    else if (packet.Kind == "invite" && packet.Invite != null)
                    {
                        if (string.IsNullOrWhiteSpace(packet.TargetFriendId) ||
                            packet.TargetFriendId.Equals(_data.MyFriendCode, StringComparison.OrdinalIgnoreCase))
                        {
                            AddIncomingInvite(packet.Invite);
                        }
                    }
                }
            }
            catch { }
        }, token);

        // 2. LAN Broadcaster + timeout sweep
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var state = getMyState();
                    var packet = new LanPacket
                    {
                        Kind = "presence",
                        FriendId = _data.MyFriendCode,
                        Username = state.Username,
                        AccountSystem = state.AccountSystem,
                        Presence = state.Presence
                    };
                    BroadcastPacket(packet);

                    bool expiredAny = false;
                    var now = DateTime.UtcNow;
                    lock (_syncLock)
                    {
                        foreach (var f in _data.Friends)
                        {
                            if (!f.Presence.IsOnline) continue;
                            bool lanFresh = _lastLanSeenUtc.TryGetValue(f.FriendId, out var lanAt) && (now - lanAt) <= LanFreshTimeout;
                            bool cloudFresh = _lastCloudOnlineUtc.TryGetValue(f.FriendId, out var cloudAt) && (now - cloudAt) <= TimeSpan.FromSeconds(45);
                            if (!lanFresh && !cloudFresh)
                            {
                                f.Presence.IsOnline = false;
                                f.Presence.IsPlaying = false;
                                f.Presence.ServerIp = null;
                                expiredAny = true;
                            }
                        }
                    }
                    if (expiredAny) FriendsChanged?.Invoke();
                }
                catch { }
                try { await Task.Delay(5000, token); } catch { break; }
            }
        }, token);

        // 3. Cloud Sync loop
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(1200, token); } catch { return; }

            while (!token.IsCancellationRequested)
            {
                try
                {
                    await SyncCloudOnceAsync(token);
                }
                catch (OperationCanceledException) { break; }
                catch { }

                try
                {
                    await _cloudSyncSignal.WaitAsync(TimeSpan.FromSeconds(10), token);
                }
                catch (OperationCanceledException) { break; }
            }
        }, token);
    }

    public void StartLanSync(Func<(string Username, string AccountSystem, FriendPresence Presence)> getMyState)
        => StartSync(() => "https://kslauncher-api.nerck522.workers.dev/", getMyState);

    public void TriggerCloudSync()
    {
        try
        {
            if (_cloudSyncSignal.CurrentCount == 0)
                _cloudSyncSignal.Release();
        }
        catch { }
    }

    public async Task SyncCloudNowAsync(CancellationToken cancellationToken = default)
        => await SyncCloudOnceAsync(cancellationToken);

    private async Task SyncCloudOnceAsync(CancellationToken cancellationToken)
    {
        var baseUrl = _getWorkerUrl?.Invoke();
        var getState = _getMyState;
        if (string.IsNullOrWhiteSpace(baseUrl) || getState == null) return;
        if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var root)) return;

        var my = getState();
        var payload = new
        {
            friendId = _data.MyFriendCode,
            username = string.IsNullOrWhiteSpace(my.Username) ? "Player" : my.Username.Trim(),
            accountSystem = string.IsNullOrWhiteSpace(my.AccountSystem) ? "Offline" : my.AccountSystem,
            presence = my.Presence
        };

        using var response = await Http.PostAsJsonAsync(new Uri(root, "/v1/friends/sync"), payload, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException($"Не удалось обновить KS Friends (HTTP {(int)response.StatusCode}): {body}");
        }

        var syncRes = await response.Content.ReadFromJsonAsync<CloudListsResponse>(ReadJsonOptions, cancellationToken);
        if (syncRes == null) throw new InvalidOperationException("KS Friends вернул пустой ответ.");

        ApplyCloudLists(syncRes, DateTime.UtcNow);
    }

    private void ApplyCloudLists(CloudListsResponse res, DateTime now)
    {
        bool uiDirty = false;
        bool profileSavedDirty = false;

        lock (_syncLock)
        {
            if (res.Friends != null)
            {
                var nextFriends = new List<FriendProfile>(res.Friends.Count);
                var oldById = _data.Friends.ToDictionary(f => f.FriendId, StringComparer.OrdinalIgnoreCase);

                foreach (var dto in res.Friends)
                {
                    if (string.IsNullOrWhiteSpace(dto.FriendId)) continue;
                    var fid = dto.FriendId.Trim().ToUpperInvariant();
                    oldById.TryGetValue(fid, out var existing);

                    var resolvedNick = !IsPlaceholderUsername(dto.Username, fid)
                        ? dto.Username!.Trim()
                        : (existing != null && !IsPlaceholderUsername(existing.Username, fid) ? existing.Username : $"Игрок {fid[3..]}");
                    var resolvedSys = !string.IsNullOrWhiteSpace(dto.AccountSystem)
                        ? dto.AccountSystem!
                        : (existing?.AccountSystem ?? "Offline");

                    var cloudPresence = dto.Presence ?? new FriendPresence();
                    bool lanFresh = _lastLanSeenUtc.TryGetValue(fid, out var lanAt) && (now - lanAt) <= LanFreshTimeout;
                    if (cloudPresence.IsOnline)
                        _lastCloudOnlineUtc[fid] = now;
                    else
                        _lastCloudOnlineUtc.Remove(fid);

                    FriendPresence mergedPresence;
                    if (cloudPresence.IsOnline)
                    {
                        if (string.IsNullOrWhiteSpace(cloudPresence.ServerIp) && lanFresh && existing != null)
                            cloudPresence.ServerIp = existing.Presence.ServerIp;
                        mergedPresence = cloudPresence;
                    }
                    else if (lanFresh && existing != null)
                    {
                        mergedPresence = existing.Presence;
                    }
                    else
                    {
                        mergedPresence = new FriendPresence { IsOnline = false, IsPlaying = false };
                    }

                    if (existing == null ||
                        !string.Equals(existing.Username, resolvedNick, StringComparison.Ordinal) ||
                        !string.Equals(existing.AccountSystem, resolvedSys, StringComparison.Ordinal))
                    {
                        profileSavedDirty = true;
                        uiDirty = true;
                    }
                    else if (existing.Presence.IsOnline != mergedPresence.IsOnline ||
                             existing.Presence.IsPlaying != mergedPresence.IsPlaying ||
                             !string.Equals(existing.Presence.ServerIp, mergedPresence.ServerIp, StringComparison.Ordinal) ||
                             !string.Equals(existing.Presence.GameVersion, mergedPresence.GameVersion, StringComparison.Ordinal) ||
                             !string.Equals(existing.Presence.Loader, mergedPresence.Loader, StringComparison.Ordinal))
                    {
                        uiDirty = true;
                    }

                    nextFriends.Add(new FriendProfile
                    {
                        FriendId = fid,
                        Username = resolvedNick,
                        AccountSystem = resolvedSys,
                        IsTestFriend = false,
                        AddedAt = existing?.AddedAt ?? now,
                        LastSeenUtc = dto.LastSeenAt > 0
                            ? DateTimeOffset.FromUnixTimeMilliseconds(dto.LastSeenAt).UtcDateTime
                            : existing?.LastSeenUtc,
                        Presence = mergedPresence
                    });
                }

                if (nextFriends.Count != _data.Friends.Count ||
                    !nextFriends.Select(x => x.FriendId).SequenceEqual(_data.Friends.Select(x => x.FriendId), StringComparer.OrdinalIgnoreCase))
                {
                    profileSavedDirty = true;
                    uiDirty = true;
                }

                _data.Friends = nextFriends;
            }

            if (res.IncomingRequests != null)
            {
                if (!RequestsEqual(_incomingRequests, res.IncomingRequests))
                    uiDirty = true;
                _incomingRequests = res.IncomingRequests;
            }

            if (res.OutgoingRequests != null)
            {
                if (!RequestsEqual(_outgoingRequests, res.OutgoingRequests))
                    uiDirty = true;
                _outgoingRequests = res.OutgoingRequests;
            }
        }

        if (profileSavedDirty) Save();

        if (res.Invites != null)
        {
            foreach (var inv in res.Invites)
                AddIncomingInvite(inv);
        }

        if (uiDirty)
            FriendsChanged?.Invoke();
    }

    private static bool RequestsEqual(IReadOnlyList<FriendRequestItem> a, IReadOnlyList<FriendRequestItem> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i].FriendId, b[i].FriendId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(a[i].Username, b[i].Username, StringComparison.Ordinal) ||
                a[i].IsOnline != b[i].IsOnline)
            {
                return false;
            }
        }
        return true;
    }

    public async Task<FriendInvite> SendInviteAsync(
        FriendProfile? target,
        string myUsername,
        string mySystem,
        FriendPresence myPresence,
        string? workerBaseUrl = null)
    {
        var invite = new FriendInvite
        {
            FromFriendId = _data.MyFriendCode,
            FromUsername = myUsername,
            FromAccountSystem = mySystem,
            ServerName = myPresence.ServerName ?? $"Сервер {myUsername}",
            ServerIp = myPresence.ServerIp ?? GetLocalLanIp(),
            ServerPort = myPresence.ServerPort,
            GameVersion = myPresence.GameVersion ?? "1.20.4",
            Loader = myPresence.Loader ?? "vanilla",
            Mods = myPresence.Mods,
            Modpack = myPresence.Modpack
        };

        var packet = new LanPacket
        {
            Kind = "invite",
            FriendId = _data.MyFriendCode,
            Username = myUsername,
            AccountSystem = mySystem,
            TargetFriendId = target?.FriendId,
            Invite = invite
        };
        BroadcastPacket(packet);

        var urlStr = workerBaseUrl ?? _getWorkerUrl?.Invoke();
        if (!string.IsNullOrWhiteSpace(urlStr) && Uri.TryCreate(urlStr.Trim(), UriKind.Absolute, out var root))
        {
            var targets = target != null
                ? new[] { target.FriendId }
                : Friends.Select(f => f.FriendId).ToArray();
            var failedTargets = new List<string>();
            foreach (var tid in targets)
            {
                try
                {
                    using var response = await Http.PostAsJsonAsync(new Uri(root, "/v1/friends/invite"), new
                    {
                        toFriendId = tid,
                        invite
                    });
                    if (!response.IsSuccessStatusCode)
                        failedTargets.Add(tid);
                }
                catch { failedTargets.Add(tid); }
            }
            if (failedTargets.Count > 0)
                throw new InvalidOperationException($"Не удалось доставить приглашение игрокам: {string.Join(", ", failedTargets)}.");
        }
        else if (target != null)
            throw new InvalidOperationException("Не настроен адрес сервера KS Friends.");

        return invite;
    }

    public void SendInvite(FriendProfile? target, string myUsername, string mySystem, FriendPresence myPresence)
        => _ = SendInviteAsync(target, myUsername, mySystem, myPresence);

    private static void BroadcastPacket(LanPacket packet)
    {
        try
        {
            using var client = new UdpClient { EnableBroadcast = true };
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(packet));
            client.Send(bytes, bytes.Length, new IPEndPoint(IPAddress.Broadcast, LanPort));
        }
        catch { }
    }

    public static string GetLocalLanIp()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0);
            socket.Connect("8.8.8.8", 65530);
            if (socket.LocalEndPoint is IPEndPoint endPoint)
                return endPoint.Address.ToString();
        }
        catch { }
        return "127.0.0.1";
    }

    public async Task GoOfflineAsync(string? workerBaseUrl = null)
    {
        try
        {
            BroadcastPacket(new LanPacket { Kind = "offline", FriendId = _data.MyFriendCode });
        }
        catch { }

        var urlStr = workerBaseUrl ?? _getWorkerUrl?.Invoke();
        if (string.IsNullOrWhiteSpace(urlStr) || !Uri.TryCreate(urlStr.Trim(), UriKind.Absolute, out var root))
            return;

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
            await Http.PostAsJsonAsync(new Uri(root, "/v1/friends/offline"), new { friendId = _data.MyFriendCode }, cts.Token);
        }
        catch { }
    }

    public void Dispose()
    {
        try { _syncCts?.Cancel(); } catch { }
        try { _udpListener?.Close(); } catch { }
        try { _udpListener?.Dispose(); } catch { }
    }
}
