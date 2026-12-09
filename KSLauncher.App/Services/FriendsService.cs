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

internal sealed class CloudSyncResponse
{
    public bool Ok { get; set; }
    public long ServerTime { get; set; }
    public List<CloudFriendDto>? Friends { get; set; }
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

        // При старте все друзья считаются оффлайн до получения свежего ответа от сервера или LAN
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

    private static string? TryNormalizeKsCode(string raw)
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

    public async Task<FriendProfile> AddFriendAsync(string identifier, string workerBaseUrl, CancellationToken cancellationToken = default)
    {
        var raw = (identifier ?? "").Trim();
        if (string.IsNullOrWhiteSpace(raw))
            throw new ArgumentException("Введите ник или ID друга (например KS-12345678).");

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
        if (!string.IsNullOrWhiteSpace(workerBaseUrl) && Uri.TryCreate(workerBaseUrl.Trim(), UriKind.Absolute, out var root))
        {
            bool networkSucceeded = false;
            List<CloudFriendDto>? matches = null;
            try
            {
                using var resp = await Http.GetAsync(new Uri(root, $"/v1/friends/lookup?q={Uri.EscapeDataString(query)}"), cancellationToken);
                if (resp.IsSuccessStatusCode)
                {
                    networkSucceeded = true;
                    var dto = await resp.Content.ReadFromJsonAsync<CloudLookupResponse>(ReadJsonOptions, cancellationToken);
                    matches = dto?.Matches;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }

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

            if (matches != null && matches.Count >= 1)
            {
                var match = matches[0];
                var resolvedId = TryNormalizeKsCode(match.FriendId ?? "") ?? code ?? throw new InvalidOperationException("Сервер вернул некорректный ID друга.");
                if (resolvedId.Equals(_data.MyFriendCode, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Нельзя добавить собственный KS Friend ID в друзья.");

                var resolvedNick = !string.IsNullOrWhiteSpace(match.Username) ? match.Username! : $"Игрок {resolvedId[3..]}";
                var resolvedSystem = !string.IsNullOrWhiteSpace(match.AccountSystem) ? match.AccountSystem! : "Offline";

                FriendProfile added;
                lock (_syncLock)
                {
                    var existing = _data.Friends.FirstOrDefault(f => f.FriendId.Equals(resolvedId, StringComparison.OrdinalIgnoreCase));
                    if (existing != null)
                    {
                        if (!IsPlaceholderUsername(resolvedNick, resolvedId))
                            existing.Username = resolvedNick;
                        existing.AccountSystem = resolvedSystem;
                        if (match.Presence != null)
                            existing.Presence = match.Presence;
                        Save();
                        FriendsChanged?.Invoke();
                        throw new InvalidOperationException($"Друг {existing.Username} ({existing.FriendId}) уже добавлен в список.");
                    }

                    added = new FriendProfile
                    {
                        FriendId = resolvedId,
                        Username = resolvedNick,
                        AccountSystem = resolvedSystem,
                        IsTestFriend = false,
                        AddedAt = DateTime.UtcNow,
                        LastSeenUtc = match.LastSeenAt > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(match.LastSeenAt).UtcDateTime : null,
                        Presence = match.Presence ?? new FriendPresence { IsOnline = false }
                    };
                    if (added.Presence.IsOnline)
                        _lastCloudOnlineUtc[added.FriendId] = DateTime.UtcNow;
                    _data.Friends.Insert(0, added);
                }

                Save();
                FriendsChanged?.Invoke();
                TriggerCloudSync();
                return added;
            }

            // Если сервер доступен, но по нику (не по KS-ID) никого не нашли — лучше предупредить, а не выдумывать фейковый ID
            if (networkSucceeded && code == null)
            {
                throw new InvalidOperationException(
                    $"Игрок с ником «{cleanNick}» ещё не зарегистрирован в сети KS Friends.\nПопросите друга открыть лаунчер (v0.3.6+) или добавьте его по ID (например KS-12345678).");
            }
        }

        var localFriend = AddFriend(identifier);
        TriggerCloudSync();
        return localFriend;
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

        // 2. LAN Broadcaster + LAN timeout sweep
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

                    // Если LAN-друг замолчал и его нет в облаке — переводим в "Не в сети"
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

        // 3. Cloud Sync loop (работает через интернет между любыми ПК)
        _ = Task.Run(async () =>
        {
            // Короткая пауза, чтобы InitializeAsync успел загрузить профиль и настройки Worker URL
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

    // Сохраняем обратную совместимость сигнатуры, если вызывается где-то напрямую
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
        List<string> friendIds;
        lock (_syncLock)
        {
            friendIds = _data.Friends.Select(f => f.FriendId).ToList();
        }

        var payload = new
        {
            friendId = _data.MyFriendCode,
            username = string.IsNullOrWhiteSpace(my.Username) ? "Player" : my.Username.Trim(),
            accountSystem = string.IsNullOrWhiteSpace(my.AccountSystem) ? "Offline" : my.AccountSystem,
            presence = my.Presence,
            friendIds
        };

        using var response = await Http.PostAsJsonAsync(new Uri(root, "/v1/friends/sync"), payload, cancellationToken);
        if (!response.IsSuccessStatusCode) return;

        var syncRes = await response.Content.ReadFromJsonAsync<CloudSyncResponse>(ReadJsonOptions, cancellationToken);
        if (syncRes == null) return;

        bool uiDirty = false;
        bool profileSavedDirty = false;
        var now = DateTime.UtcNow;

        if (syncRes.Friends != null)
        {
            lock (_syncLock)
            {
                foreach (var dto in syncRes.Friends)
                {
                    if (string.IsNullOrWhiteSpace(dto.FriendId)) continue;
                    var existing = _data.Friends.FirstOrDefault(f =>
                        f.FriendId.Equals(dto.FriendId, StringComparison.OrdinalIgnoreCase));
                    if (existing == null) continue;

                    // Обновляем реальный ник друга, как только он стал известен
                    if (!IsPlaceholderUsername(dto.Username, existing.FriendId) &&
                        !string.Equals(existing.Username, dto.Username!.Trim(), StringComparison.Ordinal))
                    {
                        existing.Username = dto.Username!.Trim();
                        profileSavedDirty = true;
                        uiDirty = true;
                    }

                    if (!string.IsNullOrWhiteSpace(dto.AccountSystem) &&
                        !string.Equals(existing.AccountSystem, dto.AccountSystem, StringComparison.Ordinal))
                    {
                        existing.AccountSystem = dto.AccountSystem!;
                        profileSavedDirty = true;
                        uiDirty = true;
                    }

                    if (dto.LastSeenAt > 0)
                        existing.LastSeenUtc = DateTimeOffset.FromUnixTimeMilliseconds(dto.LastSeenAt).UtcDateTime;

                    var cloudPresence = dto.Presence ?? new FriendPresence();
                    bool lanFresh = _lastLanSeenUtc.TryGetValue(existing.FriendId, out var lanAt) &&
                                    (now - lanAt) <= LanFreshTimeout;

                    if (cloudPresence.IsOnline)
                    {
                        _lastCloudOnlineUtc[existing.FriendId] = now;
                    }
                    else
                    {
                        _lastCloudOnlineUtc.Remove(existing.FriendId);
                    }

                    if (cloudPresence.IsOnline)
                    {
                        // Если LAN-пакет свежий и у него есть локальный LAN IP, а у облака нет — сохраняем LAN IP
                        var mergedIp = !string.IsNullOrWhiteSpace(cloudPresence.ServerIp)
                            ? cloudPresence.ServerIp
                            : (lanFresh ? existing.Presence.ServerIp : null);
                        if (existing.Presence.IsOnline != true ||
                            existing.Presence.IsPlaying != cloudPresence.IsPlaying ||
                            !string.Equals(existing.Presence.ServerIp, mergedIp, StringComparison.Ordinal) ||
                            !string.Equals(existing.Presence.GameVersion, cloudPresence.GameVersion, StringComparison.Ordinal) ||
                            !string.Equals(existing.Presence.Loader, cloudPresence.Loader, StringComparison.Ordinal))
                        {
                            uiDirty = true;
                        }
                        cloudPresence.ServerIp = mergedIp;
                        existing.Presence = cloudPresence;
                    }
                    else if (!lanFresh)
                    {
                        if (existing.Presence.IsOnline || existing.Presence.IsPlaying || !string.IsNullOrEmpty(existing.Presence.ServerIp))
                            uiDirty = true;
                        existing.Presence = new FriendPresence { IsOnline = false, IsPlaying = false };
                    }
                }
            }
        }

        if (profileSavedDirty) Save();

        if (syncRes.Invites != null)
        {
            foreach (var inv in syncRes.Invites)
            {
                AddIncomingInvite(inv);
            }
        }

        if (uiDirty)
            FriendsChanged?.Invoke();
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
            foreach (var tid in targets)
            {
                try
                {
                    await Http.PostAsJsonAsync(new Uri(root, "/v1/friends/invite"), new
                    {
                        toFriendId = tid,
                        invite
                    });
                }
                catch { }
            }
        }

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
