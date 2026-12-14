using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using KSLauncher.App.Services;
using CmlLib.Core.Auth;

namespace KSLauncher.App;

public sealed record UnifiedModItem(
    string Id,
    string Slug,
    string Title,
    string Description,
    long Downloads,
    string ProjectType,
    string Platform,
    string PlatformColor,
    object RawProject,
    string Loader = "Fabric",
    string Version = "1.20.4",
    string IconUrl = "",
    string AvatarGlyph = "✦",
    string AvatarStart = "#F97316",
    string AvatarEnd = "#8B5CF6",
    string CoverUrl = "",
    bool HasWideCover = false
);

public sealed class AiBuildSuggestion
{
    public UnifiedModItem Project { get; }
    public int Relevance { get; }
    public bool IsSelected { get; set; } = true;
    public AiBuildSuggestion(UnifiedModItem project, int relevance) { Project = project; Relevance = relevance; }
}

public sealed record HomeLaunchTarget(string Label, GameInstanceInfo? Instance);

public partial class MainWindow : Window
{
    private readonly MinecraftService _minecraft = new();
    private readonly ModrinthService _modrinth = new();
    private readonly CurseForgeService _curseforge = new();
    private readonly MinecraftVersionService _versions = new();
    private readonly OfflineProfileStore _profiles = new();
    private readonly AccountManager _accountManager = new();
    private readonly MicrosoftAccountService _microsoft = new();
    private readonly ElyAccountService _ely = new();
    private readonly AuthlibInjectorService _authlibInjector = new();
    private readonly CloudAccountService _cloud = new();
    private readonly FriendsService _friends = new();
    private readonly LocalServerService _localServers = new();
    private readonly LocalSkinServer _skinServer = new();
    private LocalServerConfig? _selectedLocalServer;
    private string? _publicIp;
    private readonly string _settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KSLauncher", "launcher-settings.json");

    private MSession? _activeMicrosoftSession;
    private MSession? _activeElySession;
    private IReadOnlyList<MinecraftVersion> _allVersions = [];
    private bool _uiReady;
    private bool _closingAfterServerStop;
    private bool _suppressVersionReload;
    private string? _backgroundPath;
    private string _accentColor = "#9333EA";
    private string _secondaryAccentColor = "#06B6D4";
    private string _pendingAccentColor = "#9333EA";
    private string _pendingSecondaryAccentColor = "#06B6D4";
    private double _backgroundDim = 0.70;
    private double _panelOpacity = 0.85;
    private string? _gameDirectory;
    private string _fxType = "none";
    private int _fxDensity = 60;
    private double _fxSpeed = 1.0;
    private bool _gradientAccent = true;
    private bool _pendingGradientAccent = true;
    private bool _selectingSecondaryWheel;
    private bool _suppressSettingsWrites;
    private bool _suppressAccountSync;
    private string _gameLanguage = "ru";
    private string _pendingLanguage = "ru";
    private string? _activeCustomInstancePath;
    private string? _lastInstancePath;
    private string? _selectedJavaPath;
    private string _elyWorkerUrl = "https://kslauncher-api.nerck522.workers.dev/";
    private string _selectedProjectType = "modpack";
    private CancellationTokenSource? _modSearchDebounce;
    private long _modSearchRequestId;
    private bool _aiBuildMode;

    private const string CurrentVersion = "0.5.4";
    private const string GitHubReleasesApi = "https://api.github.com/repos/k1nexis/KSLauncher/releases/latest";
    private DateTime? _updateSnoozeUntil;

    private Process? _runningGameProcess;
    private string? _runningInstancePath;
    private string? _runningGameVersion;
    private string? _runningGameLoader;
    private string? _joinedServerHost;
    private int _joinedServerPort = 25565;
    private bool _userRequestedStop;
    private string? _lastCrashReport;
    private string? _lastCrashExplanation;
    private string? _lastCrashInstancePath;
    private string? _lastCrashVersion;
    private string? _lastCrashLoader;
    private string? _lastCrashInstanceName;

    public MainWindow()
    {
        InitializeComponent();
        Closing += MainWindow_Closing;
        SafeLoadAppIcon();
        _uiReady = true;
        UpdateFilterTiles(ModSourceButtons, "modrinth");
        UpdateFilterTiles(ModLoaderButtons, "fabric");
        HardwareLabel.Text = JvmTuning.HardwareSummary;
        RamSlider.Value = JvmTuning.RecommendedHeapMb / 1024.0;
        PrimaryColorWheelImage.Source = CreateColorWheelBitmap(180);
        SecondaryColorWheelImage.Source = CreateColorWheelBitmap(180);
        ApplyAccentTheme();
        UpdatePendingColorPreview();
        InitializeSocialAndServers();
        _ = InitializeAsync();
    }

    private async void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_closingAfterServerStop || !_localServers.IsRunning) return;
        e.Cancel = true;
        IsEnabled = false;
        StatusText.Text = "Останавливаю сервер и сохраняю мир...";
        try
        {
            await _localServers.StopServerAsync();
            _closingAfterServerStop = true;
            Close();
        }
        catch (Exception ex)
        {
            IsEnabled = true;
            ConfirmDialog.ShowError(this, "Не удалось корректно остановить сервер", ex.Message);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const uint WM_SETICON = 0x0080;
    private static readonly IntPtr ICON_SMALL = IntPtr.Zero;
    private static readonly IntPtr ICON_BIG = (IntPtr)1;
    private System.Drawing.Icon? _windowIcon;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var streamInfo = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/kslauncher.ico"));
            if (streamInfo != null)
            {
                _windowIcon = new System.Drawing.Icon(streamInfo.Stream);
            }
            else
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                    _windowIcon = System.Drawing.Icon.ExtractAssociatedIcon(exe);
            }

            if (_windowIcon != null)
            {
                SendMessage(hwnd, WM_SETICON, ICON_SMALL, _windowIcon.Handle);
                SendMessage(hwnd, WM_SETICON, ICON_BIG, _windowIcon.Handle);
            }
        }
        catch { }
    }

    private void SafeLoadAppIcon()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
            {
                using var sysIcon = System.Drawing.Icon.ExtractAssociatedIcon(exe);
                if (sysIcon != null)
                {
                    Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                        sysIcon.Handle,
                        Int32Rect.Empty,
                        System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                    return;
                }
            }
        }
        catch { }

        try
        {
            var streamInfo = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/kslauncher.ico"));
            if (streamInfo != null)
            {
                Icon = BitmapFrame.Create(streamInfo.Stream);
            }
        }
        catch { }
    }

    private async Task InitializeAsync()
    {
        await RestoreProfileAsync();
        await RestoreSettingsAsync();
        await LoadVersionsAsync();
        if (!string.IsNullOrWhiteSpace(_lastInstancePath) && Directory.Exists(_lastInstancePath))
        {
            _activeCustomInstancePath = _lastInstancePath;
        }
        LoadLibraryInstances();
        LoadJavaRuntimes();
        LoadSavedAccounts();
        RefreshFriendsUi();
        _friends.TriggerCloudSync();
        _ = SendTelemetryAsync("launch");
        _ = RefreshServerLivePingAsync();
        _ = CheckForUpdateSilentlyAsync();

        // Периодическая проверка каждые 30 минут
        var updateTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(30)
        };
        updateTimer.Tick += async (_, _) => await CheckForUpdateSilentlyAsync();
        updateTimer.Start();
    }

    private async Task RefreshServerLivePingAsync()
    {
        try
        {
            using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            client.DefaultRequestHeaders.Add("User-Agent", "KSLauncher/0.5.4");
            string? serverIp = null;
            string serverName = "KS Network · Выживание";
            string serverDesc = "Официальный сервер KS Network";
            bool serverEnabled = false;

            try
            {
                var homeContent = await client.GetStringAsync("https://kslauncher-api.nerck522.workers.dev/v1/content/home");
                using var homeDoc = System.Text.Json.JsonDocument.Parse(homeContent);
                var rootEl = homeDoc.RootElement;
                if (rootEl.TryGetProperty("serverEnabled", out var seEl))
                {
                    serverEnabled = seEl.GetBoolean();
                }
                else
                {
                    serverEnabled = true;
                }

                if (rootEl.TryGetProperty("featuredServer", out var fs) && fs.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    if (fs.TryGetProperty("ip", out var ipEl) && !string.IsNullOrWhiteSpace(ipEl.GetString()))
                    {
                        serverIp = ipEl.GetString();
                    }
                    if (fs.TryGetProperty("name", out var nameEl) && !string.IsNullOrWhiteSpace(nameEl.GetString()))
                    {
                        serverName = nameEl.GetString()!;
                    }
                    if (fs.TryGetProperty("desc", out var descEl) && !string.IsNullOrWhiteSpace(descEl.GetString()))
                    {
                        serverDesc = descEl.GetString()!;
                    }
                }
                else
                {
                    serverEnabled = false;
                }
            }
            catch
            {
                serverEnabled = false;
            }

            if (!serverEnabled || string.IsNullOrWhiteSpace(serverIp))
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    ServerBlockHeader.Visibility = Visibility.Collapsed;
                    ServerCardBorder.Visibility = Visibility.Collapsed;
                });
                return;
            }

            await Dispatcher.InvokeAsync(() =>
            {
                ServerBlockHeader.Visibility = Visibility.Visible;
                ServerCardBorder.Visibility = Visibility.Visible;
                ServerIpText.Text = serverIp;
                ServerDescText.Text = serverDesc;
            });

            var response = await client.GetStringAsync($"https://api.mcsrvstat.us/3/{serverIp}");
            using var doc = System.Text.Json.JsonDocument.Parse(response);
            var root = doc.RootElement;
            bool isOnline = root.TryGetProperty("online", out var onlineEl) && onlineEl.GetBoolean();

            await Dispatcher.InvokeAsync(() =>
            {
                if (isOnline)
                {
                    int onlineCount = root.TryGetProperty("players", out var pl) && pl.TryGetProperty("online", out var onl) ? onl.GetInt32() : 0;
                    int maxCount = pl.TryGetProperty("max", out var mx) ? mx.GetInt32() : 500;
                    ServerStatusDot.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(16, 185, 129));
                    ServerStatusText.Text = $"В сети · {onlineCount} / {maxCount} онлайн";
                    ServerStatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(16, 185, 129));
                    ServerSubtext.Text = "⚡ Сервер доступен для игры";
                }
                else
                {
                    ServerStatusDot.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 116, 139));
                    ServerStatusText.Text = "Пока что никто не играет (0 / 500 онлайн)";
                    ServerStatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184));
                    ServerSubtext.Text = "⚡ Сервера на техобслуживании";
                }
            });
        }
        catch { }
    }

    private async Task SendTelemetryAsync(string eventType, string? customVersion = null, string? customLoader = null)
    {
        try
        {
            var machineGuid = Environment.MachineName + "_" + Environment.UserName;
            var sessionId = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(machineGuid)));
            var isGameStart = eventType == "game_start";
            var version = isGameStart ? (customVersion ?? (VersionBox.SelectedItem as MinecraftVersion)?.Id) : null;
            var loader = isGameStart ? (customLoader ?? (GameLoaderBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()) : null;
            var os = Environment.OSVersion.VersionString;

            using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            var payload = new
            {
                event_type = eventType,
                session_id = sessionId,
                version = version,
                loader = loader,
                os = os
            };
            var json = System.Text.Json.JsonSerializer.Serialize(payload);
            using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
            await client.PostAsync("https://kslauncher-api.nerck522.workers.dev/v1/telemetry/event", content);
        }
        catch { }
    }

    private async Task LoadVersionsAsync()
    {
        PlayButton.IsEnabled = false;
        StatusText.Text = "Загружаю полный список официальных релизов Minecraft…";
        try
        {
            _allVersions = await _versions.GetVersionsAsync(IncludeSnapshotsBox.IsChecked == true);
            VersionBox.ItemsSource = _allVersions;
            VersionBox.SelectedIndex = 0;
            ModVersionBox.ItemsSource = _allVersions;
            ModVersionBox.SelectedIndex = 0;
            NewInstanceVersionBox.ItemsSource = _allVersions;
            NewInstanceVersionBox.SelectedIndex = 0;
            ServerVersionBox.ItemsSource = _allVersions;
            ServerVersionBox.SelectedIndex = 0;

            StatusText.Text = IncludeSnapshotsBox.IsChecked == true
                ? $"Доступно версий Minecraft, включая snapshots и старые: {_allVersions.Count}."
                : $"Доступно релизов Minecraft: {_allVersions.Count}.";
            PlayButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Не удалось загрузить каталог версий: {ex.Message}";
        }
    }

    private async Task RestoreProfileAsync()
    {
        var profile = await _profiles.LoadAsync();
        if (profile is null) return;
        OfflineNameBox.Text = profile.Username;
        SidebarProfile.Text = $"{profile.Username} • Offline";
    }

    private async Task RestoreSettingsAsync()
    {
        _suppressSettingsWrites = true;
        try
        {
            if (!File.Exists(_settingsPath)) return;
            var settings = JsonSerializer.Deserialize<LauncherSettings>(await File.ReadAllTextAsync(_settingsPath));
            _suppressVersionReload = true;
            IncludeSnapshotsBox.IsChecked = settings?.IncludeSnapshots == true;
            _suppressVersionReload = false;

            _accentColor = IsHexColor(settings?.AccentColor) ? settings!.AccentColor! : "#9333EA";
            _secondaryAccentColor = IsHexColor(settings?.SecondaryAccentColor) ? settings!.SecondaryAccentColor! : "#06B6D4";
            _pendingAccentColor = _accentColor;
            _pendingSecondaryAccentColor = _secondaryAccentColor;
            _gradientAccent = settings?.GradientAccent ?? true;
            _pendingGradientAccent = _gradientAccent;
            GradientAccentBox.IsChecked = _pendingGradientAccent;
            UpdateColorWheelLayout();
            ApplyAccentTheme();
            UpdatePendingColorPreview();

            _backgroundDim = settings?.BackgroundDim is >= 0.05 and <= 0.9 ? settings.BackgroundDim : 0.70;
            BackgroundDimSlider.Value = _backgroundDim;
            BackgroundScrim.Opacity = _backgroundDim;
            if (BackgroundDimValueLabel != null) BackgroundDimValueLabel.Text = $"{(int)(_backgroundDim * 100)}%";

            _panelOpacity = settings?.PanelOpacity is >= 0.15 and <= 1.0 ? Math.Clamp(settings.PanelOpacity, 0.40, 1.0) : 0.85;
            if (PanelOpacitySlider != null) PanelOpacitySlider.Value = _panelOpacity;
            if (PanelOpacityValueLabel != null) PanelOpacityValueLabel.Text = $"{(int)(_panelOpacity * 100)}%";
            ApplyAccentTheme();

            if (!string.IsNullOrWhiteSpace(settings?.GameDirectory))
            {
                try
                {
                    _minecraft.SetInstancesRoot(settings.GameDirectory);
                    _gameDirectory = _minecraft.InstancesRoot;
                    if (GameDirectoryBox != null) GameDirectoryBox.Text = _gameDirectory;
                    if (GameDirectoryStatusText != null) GameDirectoryStatusText.Text = $"Игровая папка: {_gameDirectory}";
                }
                catch
                {
                    _minecraft.SetInstancesRoot(null);
                    _gameDirectory = _minecraft.InstancesRoot;
                    if (GameDirectoryBox != null) GameDirectoryBox.Text = _gameDirectory;
                    if (GameDirectoryStatusText != null) GameDirectoryStatusText.Text = $"Папка недоступна, используется: {_gameDirectory}";
                }
            }
            else
            {
                if (GameDirectoryBox != null) GameDirectoryBox.Text = _minecraft.InstancesRoot;
            }

            if (!string.IsNullOrWhiteSpace(settings?.FxType))
            {
                _fxType = settings.FxType;
                foreach (ComboBoxItem item in FxTypeBox.Items)
                {
                    if (item.Tag?.ToString() == _fxType)
                    {
                        FxTypeBox.SelectedItem = item;
                        break;
                    }
                }
            }

            _fxDensity = settings?.FxDensity is >= 20 and <= 150 ? settings.FxDensity : 60;
            if (FxDensitySlider != null) FxDensitySlider.Value = _fxDensity;
            if (FxDensityLabel != null) FxDensityLabel.Text = $"{_fxDensity} шт.";

            _fxSpeed = settings?.FxSpeed is >= 0.4 and <= 2.5 ? settings.FxSpeed : 1.0;
            if (FxSpeedSlider != null) FxSpeedSlider.Value = _fxSpeed;
            if (FxSpeedLabel != null) FxSpeedLabel.Text = $"{_fxSpeed:F1}x";

            UpdateFxHost();

            if (!string.IsNullOrWhiteSpace(settings?.GameLanguage))
            {
                _gameLanguage = settings.GameLanguage;
                _pendingLanguage = _gameLanguage;
                foreach (ComboBoxItem item in GameLanguageBox.Items)
                {
                    if (item.Tag?.ToString() == _gameLanguage)
                    {
                        GameLanguageBox.SelectedItem = item;
                        break;
                    }
                }
            }
            ApplyLauncherLanguage();

            if (!string.IsNullOrWhiteSpace(settings?.JavaPath) && File.Exists(settings.JavaPath))
            {
                _selectedJavaPath = settings.JavaPath;
            }

            if (!string.IsNullOrWhiteSpace(settings?.BackgroundPath) && File.Exists(settings.BackgroundPath))
            {
                ApplyBackground(settings.BackgroundPath);
            }

            if (!string.IsNullOrWhiteSpace(settings?.ElyWorkerUrl))
            {
                _elyWorkerUrl = settings.ElyWorkerUrl;
                ElyWorkerUrlBox.Text = _elyWorkerUrl;
                CloudUrlBox.Text = _elyWorkerUrl.TrimEnd('/');
            }
            else
            {
                ElyWorkerUrlBox.Text = _elyWorkerUrl; // default
                CloudUrlBox.Text = _elyWorkerUrl.TrimEnd('/');
            }

            // Восстанавливаем "Напомнить позже" и последний выбранный профиль/сборку
            if (settings?.UpdateSnoozeUntil.HasValue == true)
                _updateSnoozeUntil = settings.UpdateSnoozeUntil.Value;
            if (!string.IsNullOrWhiteSpace(settings?.LastInstancePath))
                _lastInstancePath = settings.LastInstancePath;
        }
        catch (Exception ex) { BackgroundStatusText.Text = $"Не удалось открыть сохранённый фон: {ex.Message}"; }
        finally { _suppressSettingsWrites = false; }
    }

    private async Task SaveSettingsAsync(string? backgroundPath)
    {
        _backgroundPath = backgroundPath;
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
        await File.WriteAllTextAsync(_settingsPath, JsonSerializer.Serialize(new LauncherSettings(
            backgroundPath,
            IncludeSnapshotsBox.IsChecked == true,
            _accentColor,
            _gradientAccent,
            _backgroundDim,
            _secondaryAccentColor,
            _gameLanguage,
            _selectedJavaPath,
            _elyWorkerUrl,
            _gameDirectory,
            _panelOpacity,
            _fxType,
            _fxDensity,
            _fxSpeed,
            _updateSnoozeUntil,
            _lastInstancePath
        ), new JsonSerializerOptions { WriteIndented = true }));
    }

    // ==========================================
    // ЗАПУСК ИГРЫ И КОНСОЛЬ ЛОГОВ
    // ==========================================

    private void GoToLibrary_Click(object sender, RoutedEventArgs e) => NavigateTo(1);

    private void CopyServerIp_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText("play.kslauncher.ru");
        StatusText.Text = "IP сервера play.kslauncher.ru скопирован в буфер обмена!";
        ConfirmDialog.ShowSuccess(this, "Сервер скопирован", "IP-адрес официального сервера play.kslauncher.ru скопирован в буфер обмена. Заходи играть!");
    }

    private void UpdateRunningStateUI()
    {
        Dispatcher.Invoke(() =>
        {
            bool isRunning = _runningGameProcess != null && !_runningGameProcess.HasExited;
            StopGameButton.Visibility = isRunning ? Visibility.Visible : Visibility.Collapsed;
            LibraryRunningBanner.Visibility = isRunning ? Visibility.Visible : Visibility.Collapsed;
            if (isRunning)
            {
                PlayButton.Visibility = Visibility.Collapsed;
                LibraryRunningTitleText.Text = $"Сборка сейчас запущена (PID {_runningGameProcess!.Id})";
                // Освобождаем GPU/CPU от фоновых эффектов лаунчера на время игры для максимального FPS
                try { if (VideoBackground.Visibility == Visibility.Visible) VideoBackground.Pause(); } catch { }
                FxHost?.Configure("none", 0, 1.0, Colors.Transparent, Colors.Transparent, false);
            }
            else
            {
                PlayButton.Visibility = Visibility.Visible;
                PlayButton.IsEnabled = true;
                try { if (VideoBackground.Visibility == Visibility.Visible) VideoBackground.Play(); } catch { }
                UpdateFxHost();
            }
        });
        _friends.TriggerCloudSync();
    }

    private void StopGame_Click(object sender, RoutedEventArgs e)
    {
        if (_runningGameProcess == null || _runningGameProcess.HasExited)
        {
            _runningGameProcess = null;
            _runningGameVersion = null;
            _runningGameLoader = null;
            _joinedServerHost = null;
            UpdateRunningStateUI();
            return;
        }

        var confirm = ConfirmDialog.Show(this, "Остановка игры",
            "Принудительно закрыть зависшее окно или фоновый процесс Minecraft?\nВсе несохранённые изменения в мире могут быть потеряны.",
            "Остановить", "Отмена", isDestructive: true);

        if (!confirm) return;

        try
        {
            _userRequestedStop = true;
            if (!_runningGameProcess.HasExited)
            {
                _runningGameProcess.Kill(entireProcessTree: true);
            }
            StatusText.Text = "Сборка Minecraft была принудительно остановлена.";
            ProgressText.Text = "ОСТАНОВЛЕНО";
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowError(this, "Ошибка остановки", $"Не удалось остановить процесс: {ex.Message}");
        }
        finally
        {
            _runningGameProcess = null;
            _runningGameVersion = null;
            _runningGameLoader = null;
            _joinedServerHost = null;
            UpdateRunningStateUI();
        }
    }

    private (bool isModCrash, string explanation, string logContent) AnalyzeCrash(string instanceRoot, string version, string loader)
    {
        string? logContent = null;
        string explanation = "Игра завершилась с ошибкой. Проверьте лог сбоя ниже.";

        var searchRoots = new[] { instanceRoot, MinecraftService.ResolveGameRoot(instanceRoot) }
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var crashCandidates = new List<FileInfo>();
        foreach (var rootDir in searchRoots)
        {
            var crashDir = Path.Combine(rootDir, "crash-reports");
            if (Directory.Exists(crashDir))
            {
                crashCandidates.AddRange(Directory.GetFiles(crashDir, "crash-*.txt").Select(f => new FileInfo(f)));
            }
            crashCandidates.AddRange(Directory.GetFiles(rootDir, "hs_err_pid*.log").Select(f => new FileInfo(f)));
        }

        var latestCrashFile = crashCandidates.OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
        if (latestCrashFile != null)
        {
            try
            {
                logContent = File.ReadAllText(latestCrashFile.FullName);
            }
            catch { }
        }

        if (string.IsNullOrWhiteSpace(logContent))
        {
            foreach (var rootDir in searchRoots)
            {
                var latestLog = Path.Combine(rootDir, "logs", "latest.log");
                if (!File.Exists(latestLog)) continue;
                try
                {
                    using var fs = new FileStream(latestLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    var len = fs.Length;
                    var offset = Math.Max(0, len - 49152);
                    fs.Seek(offset, SeekOrigin.Begin);
                    using var reader = new StreamReader(fs);
                    logContent = reader.ReadToEnd();
                    if (!string.IsNullOrWhiteSpace(logContent)) break;
                }
                catch { }
            }
        }

        if (string.IsNullOrWhiteSpace(logContent))
        {
            logContent = string.Join("\n", _minecraft.Logs.GetLogs().TakeLast(100));
        }

        if (string.IsNullOrWhiteSpace(logContent))
        {
            return (false, "Логи сбоя пусты или недоступны.", "Логи отсутствуют.");
        }

        bool isModCrash = false;

        if (logContent.Contains("DuplicateModsException", StringComparison.OrdinalIgnoreCase) ||
            logContent.Contains("Found duplicate mods", StringComparison.OrdinalIgnoreCase) ||
            logContent.Contains("Duplicate mod id", StringComparison.OrdinalIgnoreCase))
        {
            isModCrash = true;
            explanation = "В журнале загрузчика найдены повторяющиеся идентификаторы модов. Выбери конкретный файл в списке действий: он будет перемещён в _disabled_mods.";
        }
        else if (logContent.Contains("Missing or unsupported mandatory dependencies", StringComparison.OrdinalIgnoreCase) ||
                 logContent.Contains("needs language provider", StringComparison.OrdinalIgnoreCase) ||
                 (logContent.Contains("requires", StringComparison.OrdinalIgnoreCase) &&
                  (logContent.Contains("of mod '", StringComparison.OrdinalIgnoreCase) ||
                   logContent.Contains("fabric-api", StringComparison.OrdinalIgnoreCase) ||
                   logContent.Contains("kotlinforforge", StringComparison.OrdinalIgnoreCase))))
        {
            isModCrash = true;
            explanation = "Загрузчик сообщает об отсутствующей обязательной библиотеке или зависимости. Если её название распознано, выбери установку ниже; иначе выбери мод, указанный в сообщении конфликта.";
        }
        else if (logContent.Contains("LoaderExceptionModCrash", StringComparison.OrdinalIgnoreCase) ||
                 logContent.Contains("Caught exception from", StringComparison.OrdinalIgnoreCase) ||
                 logContent.Contains("NoSuchMethodError", StringComparison.OrdinalIgnoreCase))
        {
            isModCrash = true;
            var caughtMatch = Regex.Match(logContent, @"Caught exception from ([^\r\n(]+?)\s*\(([a-z0-9_\-]+)\)", RegexOptions.IgnoreCase);
            explanation = caughtMatch.Success
                ? $"Лог указывает на мод «{caughtMatch.Groups[1].Value.Trim()}» ({caughtMatch.Groups[2].Value}); возможен конфликт API или версий. Выбери файл этого мода ниже, чтобы временно отключить его."
                : $"В логе обнаружена ошибка совместимости при инициализации ({loader}). Ниже можно выбрать мод для обратимого отключения или восстановить библиотеки.";
        }
        else if (logContent.Contains("net.fabricmc.loader.impl.FormattedException") ||
                 logContent.Contains("ModResolutionException") ||
                 logContent.Contains("Incompatible mod set") ||
                 logContent.Contains("Incompatible mods found") ||
                 logContent.Contains("ModLoadingException"))
        {
            isModCrash = true;
            explanation = $"Ошибка загрузчика {loader}: обнаружены несовместимые моды или конфликт версий. Выбери конкретный мод для временного отключения либо установку распознанной библиотеки.";
        }
        else if (logContent.Contains("org.spongepowered.asm.mixin") ||
                 logContent.Contains("MixinTransformationException") ||
                 logContent.Contains("MixinApplyError") ||
                 logContent.Contains("IllegalAccessError"))
        {
            isModCrash = true;
            explanation = "Критический сбой Mixin: модификация несовместима с версией игры или загрузчика. Выбери мод для обратимого отключения.";
        }
        else if (logContent.Contains("UnsupportedClassVersionError"))
        {
            isModCrash = true;
            explanation = "Выбрана неподходящая версия Java для этой версии Minecraft/модов. Выберите Java 8 (для 1.12.2–1.16.5) или Java 17/21 (для 1.17+) в настройках.";
        }
        else if (logContent.Contains("OpenAL64.dll", StringComparison.OrdinalIgnoreCase) ||
                 logContent.Contains("EXCEPTION_ACCESS_VIOLATION", StringComparison.OrdinalIgnoreCase))
        {
            isModCrash = true;
            explanation = "Сбой нативной библиотеки аудио/графики. Починка проверит целостность файлов и библиотек запуска.";
        }
        else if (logContent.Contains("java.lang.OutOfMemoryError"))
        {
            isModCrash = true;
            explanation = "Нехватка оперативной памяти Java при инициализации модов. Увеличьте ползунок выделения ОЗУ в настройках.";
        }
        else if (loader.Equals("fabric", StringComparison.OrdinalIgnoreCase) ||
                 loader.Equals("quilt", StringComparison.OrdinalIgnoreCase) ||
                 loader.Equals("forge", StringComparison.OrdinalIgnoreCase) ||
                 loader.Equals("neoforge", StringComparison.OrdinalIgnoreCase))
        {
            if (logContent.Contains("Exception") || logContent.Contains("Error") || logContent.Contains("CRASH"))
            {
                isModCrash = true;
                explanation = $"Произошла ошибка при загрузке модификаций ({loader}). Нажмите «Починить сборку» для автоматического устранения проблемы.";
            }
        }

        var findings = logContent.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && Regex.IsMatch(line, "requires|missing|incompatible|duplicate|conflict|caught exception from|NoSuchMethodError", RegexOptions.IgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToArray();
        if (findings.Length > 0) explanation += "\n\nСтроки с причиной из лога:\n• " + string.Join("\n• ", findings.Select(x => x.Length > 200 ? x[..200] + "…" : x));
        return (isModCrash, explanation, logContent);
    }

    private async void Play_Click(object sender, RoutedEventArgs e)
    {
        var activeInst = (HomeInstanceBox?.SelectedItem as HomeLaunchTarget)?.Instance;
        if (activeInst != null)
        {
            await LaunchGameCoreAsync(activeInst.Version, activeInst.Loader, activeInst.FolderPath, null, 25565);
            return;
        }
        if (VersionBox.SelectedItem is not MinecraftVersion selectedVersion) return;
        var version = selectedVersion.Id;
        var loader = (GameLoaderBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "vanilla";
        await LaunchGameCoreAsync(version, loader, _activeCustomInstancePath, null, 25565);
    }

    private async Task LaunchGameCoreAsync(string version, string loader, string? customInstanceRoot, string? serverIp, int serverPort)
    {
        var username = OfflineNameBox.Text.Trim();
        _ = SendTelemetryAsync("game_start", version, loader);
        var ramMb = (int)RamSlider.Value * 1024;

        if (ramMb > JvmTuning.RecommendedHeapMb + 1024)
        {
            var answer = ConfirmDialog.Show(this, "Проверка памяти", "Выделено почти столько же памяти, сколько рекомендует система. Это может замедлить Windows. Продолжить?", "Продолжить", "Отмена");
            if (!answer) return;
        }

        PlayButton.IsEnabled = false;
        QuickRepairButton.Visibility = Visibility.Collapsed;
        InstallProgress.Value = 0;
        ProgressText.Text = "УСТАНОВКА";
        StatusText.Text = string.IsNullOrWhiteSpace(serverIp)
            ? $"Проверяю файлы Minecraft {version} ({loader}). При первом запуске потребуется скачать игровые файлы."
            : $"Подготовка к входу на {serverIp}:{serverPort} ({version} • {loader})...";
        _userRequestedStop = false;

        try
        {
            var session = _activeMicrosoftSession;
            string? authlibInjectorPath = null;
            string authlibApiUrl = "ely.by";
            if (session is null && _activeElySession is not null)
            {
                session = _activeElySession;
                authlibInjectorPath = await _authlibInjector.EnsureInstalledAsync();
                authlibApiUrl = "ely.by";
                SidebarProfile.Text = $"{session.Username} • Ely.by";
            }
            if (session is null)
            {
                await _profiles.SaveAsync(username);
                session = MSession.CreateOfflineSession(username);
                var activeAcc = _accountManager.GetActiveAccount();
                var isKs = activeAcc?.Type.Equals("ks", StringComparison.OrdinalIgnoreCase) == true;
                SidebarProfile.Text = isKs ? $"{username} • KS System" : $"{username} • Offline";

                if (isKs)
                {
                    try
                    {
                        var count = await _cloud.SyncLocalCosmeticsAsync(CloudUrlBox.Text);
                        CosmeticsPreviewStatus.Text = count > 0
                            ? $"Синхронизировано файлов косметики: {count}."
                            : "В KS System пока нет загруженных скинов или плащей.";
                    }
                    catch (Exception ex)
                    {
                        CosmeticsPreviewStatus.Text = $"Не удалось обновить косметику: {ex.Message}";
                    }
                    RefreshCosmeticsPreview();
                }

                if (isKs || LocalSkinServer.GetLocalCosmeticPath(username, "skin") != null ||
                    LocalSkinServer.GetLocalCosmeticPath(username, "cape") != null)
                {
                    _skinServer.EnsureStarted(CloudUrlBox.Text);
                    authlibInjectorPath = await _authlibInjector.EnsureInstalledAsync();
                    authlibApiUrl = _skinServer.BaseUrl;
                }
            }
            else if (_activeMicrosoftSession is not null)
            {
                SidebarProfile.Text = $"{session.Username} • Microsoft";
            }

            InstallProgress.IsIndeterminate = false;
            InstallProgress.Value = 0;
            var process = await _minecraft.LaunchAsync(
                version: version,
                loader: loader,
                session: session,
                ramMb: ramMb,
                stringDeduplication: StringDedupBox.IsChecked == true,
                authlibInjectorPath: authlibInjectorPath,
                customInstanceRoot: customInstanceRoot,
                gameLanguage: _gameLanguage,
                javaPath: _selectedJavaPath,
                onProcessExited: exitCode =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        _runningGameProcess = null;
                        _runningGameVersion = null;
                        _runningGameLoader = null;
                        _joinedServerHost = null;
                        UpdateRunningStateUI();
                        _ = CheckForUpdateSilentlyAsync();

                        if (_userRequestedStop)
                        {
                            StatusText.Text = "Сборка Minecraft была остановлена.";
                            ProgressText.Text = "ОСТАНОВЛЕНО";
                            return;
                        }

                        if (exitCode != 0)
                        {
                            var instanceRoot = customInstanceRoot ?? _minecraft.GetInstanceRoot(version, loader);
                            var (isModCrash, explanation, logContent) = AnalyzeCrash(instanceRoot, version, loader);

                            if (isModCrash)
                            {
                                _lastCrashReport = logContent;
                                _lastCrashExplanation = explanation;
                                _lastCrashInstancePath = instanceRoot;
                                _lastCrashVersion = version;
                                _lastCrashLoader = loader;
                                _lastCrashInstanceName = customInstanceRoot != null ? Path.GetFileName(customInstanceRoot) : $"{version} ({loader})";

                                QuickRepairButton.Visibility = Visibility.Visible;
                                ProgressText.Text = "СБОЙ МОДОВ";
                                StatusText.Text = $"Обнаружен сбой при запуске модов (код {exitCode})! Нажмите «Починить сборку» для решения.";
                            }
                            else
                            {
                                QuickRepairButton.Visibility = Visibility.Collapsed;
                                ProgressText.Text = "ЗАВЕРШЕНО";
                                StatusText.Text = $"Игра завершилась с кодом {exitCode}.";
                            }
                        }
                        else
                        {
                            QuickRepairButton.Visibility = Visibility.Collapsed;
                            ProgressText.Text = "ГОТОВ";
                            StatusText.Text = "Minecraft успешно завершил работу.";
                        }
                        LoadLibraryInstances();
                    });
                },
                onDownloadProgress: (status, percent) =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        StatusText.Text = status;
                        InstallProgress.IsIndeterminate = false;
                        InstallProgress.Value = percent;
                        ProgressText.Text = $"{percent:F0}%";
                    });
                },
                serverIp: serverIp,
                serverPort: serverPort,
                authlibInjectorApiUrl: authlibApiUrl
            );

            _runningGameProcess = process;
            _runningInstancePath = customInstanceRoot ?? _minecraft.GetInstanceRoot(version, loader);
            _runningGameVersion = version;
            _runningGameLoader = loader;
            _joinedServerHost = serverIp;
            _joinedServerPort = serverPort;
            UpdateRunningStateUI();

            InstallProgress.IsIndeterminate = false;
            InstallProgress.Value = 100;
            ProgressText.Text = "ЗАПУЩЕНО";
            StatusText.Text = string.IsNullOrWhiteSpace(serverIp)
                ? $"Minecraft {version} ({loader}) успешно запущен (PID {process.Id})!"
                : $"Minecraft {version} ({loader}) запущен — подключение к {serverIp}:{serverPort}!";
            LoadLibraryInstances();
        }
        catch (Exception ex)
        {
            InstallProgress.IsIndeterminate = false;
            ProgressText.Text = "ОШИБКА";
            StatusText.Text = $"Ошибка запуска: {ex.Message}";
            _runningGameProcess = null;
            _runningGameVersion = null;
            _runningGameLoader = null;
            _joinedServerHost = null;
            UpdateRunningStateUI();

            var instanceRoot = customInstanceRoot ?? _minecraft.GetInstanceRoot(version, loader);
            var (isModCrash, explanation, logContent) = AnalyzeCrash(instanceRoot, version, loader);

            if (isModCrash ||
                ex.Message.Contains("mod", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("fabric", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("forge", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("quilt", StringComparison.OrdinalIgnoreCase) ||
                loader is "fabric" or "forge" or "neoforge" or "quilt")
            {
                _lastCrashReport = !string.IsNullOrWhiteSpace(logContent) ? logContent : ex.ToString();
                _lastCrashExplanation = !string.IsNullOrWhiteSpace(explanation) ? explanation : ex.Message;
                _lastCrashInstancePath = instanceRoot;
                _lastCrashVersion = version;
                _lastCrashLoader = loader;
                _lastCrashInstanceName = customInstanceRoot != null ? Path.GetFileName(customInstanceRoot) : $"{version} ({loader})";
                QuickRepairButton.Visibility = Visibility.Visible;
            }
            else
            {
                QuickRepairButton.Visibility = Visibility.Collapsed;
            }

            ConfirmDialog.ShowError(this, "Не удалось запустить Minecraft", $"{ex.Message}\n\n{(QuickRepairButton.Visibility == Visibility.Visible ? "Вы можете воспользоваться кнопкой «Починить сборку» для восстановления файлов." : "")}");
        }
        finally
        {
            UpdateRunningStateUI();
        }
    }

    private void ViewLogs_Click(object sender, RoutedEventArgs e)
    {
        var logWin = new LogWindow(_minecraft.Logs) { Owner = this };
        logWin.Show();
    }

    private void GameLanguageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _suppressSettingsWrites) return;
        _pendingLanguage = (GameLanguageBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "ru";
        if (LanguageApplyStatus != null)
        {
            LanguageApplyStatus.Text = string.Equals(_pendingLanguage, _gameLanguage, StringComparison.OrdinalIgnoreCase)
                ? LocalizationService.T(_gameLanguage, "Нажмите «Применить» для обновления языка лаунчера", "Click «Apply» to update launcher language")
                : LocalizationService.T(_gameLanguage, "Нажмите «Применить», чтобы обновить лаунчер с новым языком", "Click «Apply» to refresh the launcher with the new language");
        }
    }

    private async void ApplyLanguage_Click(object sender, RoutedEventArgs e)
    {
        _pendingLanguage = (GameLanguageBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? _pendingLanguage;
        _gameLanguage = _pendingLanguage;
        await SaveSettingsAsync(_backgroundPath);
        ApplyLauncherLanguage();
        if (LanguageApplyStatus != null)
        {
            LanguageApplyStatus.Text = LocalizationService.T(_gameLanguage,
                "Язык применён: 🇷🇺 Русский",
                "Language applied: 🇬🇧 English");
        }
        StatusText.Text = LocalizationService.T(_gameLanguage,
            "Лаунчер обновлён — установлен русский язык.",
            "Launcher updated — English language applied.");
    }

    private void ApplyLauncherLanguage()
    {
        LocalizationService.Apply(this, _gameLanguage);
        UpdatePageTitle();
        RefreshHomeModeLocalization();
        UpdateRamLabels((int)(RamSlider?.Value ?? 4));
        if (HardwareLabel != null)
        {
            HardwareLabel.Text = LocalizationService.T(_gameLanguage,
                JvmTuning.HardwareSummary,
                $"{Environment.ProcessorCount} CPU threads (all cores active)");
        }
        RefreshFriendsUi();
        if (ModsList != null) ModsList.Items.Refresh();
        if (LibraryInstancesList != null) LibraryInstancesList.Items.Refresh();
        if (LanguageApplyStatus != null && string.Equals(_pendingLanguage, _gameLanguage, StringComparison.OrdinalIgnoreCase))
        {
            LanguageApplyStatus.Text = LocalizationService.T(_gameLanguage,
                "Нажмите «Применить» для обновления языка лаунчера",
                "Click «Apply» to update launcher language");
        }
        Dispatcher.BeginInvoke(new Action(() =>
        {
            LocalizationService.ApplyVisualOnly(this, _gameLanguage);
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void UpdatePageTitle()
    {
        if (PageTitle == null || MainTabs?.SelectedItem is not TabItem item) return;
        var header = item.Header?.ToString() ?? "KS Launcher";
        PageTitle.Text = header switch
        {
            "Главная" => LocalizationService.T(_gameLanguage, "Обзор", "Overview"),
            "Библиотека" => LocalizationService.T(_gameLanguage, "Библиотека", "Library"),
            "Моды и ресурсы" => LocalizationService.T(_gameLanguage, "Моды и ресурсы", "Mods & Resources"),
            "Аккаунты" => LocalizationService.T(_gameLanguage, "Аккаунты", "Accounts"),
            "Настройки" => LocalizationService.T(_gameLanguage, "Настройки", "Settings"),
            "KS Friends" => "KS Friends",
            "Серверы" => LocalizationService.T(_gameLanguage, "Серверы", "Servers"),
            _ => header
        };
    }

    private void RefreshHomeModeLocalization()
    {
        UpdateProfileSummary();
    }

    // ==========================================
    // БИБЛИОТЕКА И УПРАВЛЕНИЕ СБОРКАМИ (С добавлением модов и зависимостей)
    // ==========================================

    private void LoadLibraryInstances()
    {
        try
        {
            var instances = _minecraft.Instances.GetInstances();
            LibraryInstancesList.ItemsSource = instances;
            RefreshHomeInstanceSelector(_activeCustomInstancePath ?? _lastInstancePath, instances);
        }
        catch { }
    }

    private void RefreshLibrary_Click(object sender, RoutedEventArgs e)
    {
        LoadLibraryInstances();
        StatusText.Text = "Список сборок в библиотеке обновлён.";
    }

    private async void CreateInstance_Click(object sender, RoutedEventArgs e)
    {
        var name = NewInstanceNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ConfirmDialog.ShowWarning(this, "Создание сборки", "Укажите название новой версии.");
            return;
        }

        if (NewInstanceVersionBox.SelectedItem is not MinecraftVersion version)
        {
            ConfirmDialog.ShowWarning(this, "Создание сборки", "Выберите версию Minecraft.");
            return;
        }

        var loader = (NewInstanceLoaderBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "fabric";

        CreateInstanceButton.IsEnabled = false;
        InstallProgress.IsIndeterminate = true;
        ProgressText.Text = "СОЗДАНИЕ";
        StatusText.Text = $"Создаю сборку «{name}» ({version.Id} · {loader})...";

        try
        {
            var instance = _minecraft.Instances.CreateInstance(name, version.Id, loader);

            // Список слагов популярных модов, выбранных пользователем
            var modsToInstall = new List<(string Slug, string Title)>();
            if (ChkModFabricApi.IsChecked == true && loader is "fabric" or "quilt")
                modsToInstall.Add(("fabric-api", "Fabric API"));
            if (ChkModSodium.IsChecked == true && loader is "fabric" or "quilt")
                modsToInstall.Add(("sodium", "Sodium"));
            if (ChkModIris.IsChecked == true && loader is "fabric" or "quilt")
                modsToInstall.Add(("iris", "Iris Shaders"));
            if (ChkModFerriteCore.IsChecked == true)
                modsToInstall.Add(("ferrite-core", "FerriteCore"));
            if (ChkModJei.IsChecked == true)
                modsToInstall.Add(("jei", "Just Enough Items"));

            int installedMods = 0;
            int installedDeps = 0;

            foreach (var (slug, title) in modsToInstall)
            {
                StatusText.Text = $"Скачиваю {title} и все обязательные зависимости...";
                try
                {
                    var search = await _modrinth.SearchAsync(slug, "mod", loader, version.Id);
                    var project = search.FirstOrDefault(x => x.Slug.Equals(slug, StringComparison.OrdinalIgnoreCase)) ?? search.FirstOrDefault();
                    if (project != null)
                    {
                        var result = await _modrinth.InstallAsync(project, "mod", loader, version.Id, instance.FolderPath);
                        installedMods++;
                        installedDeps += result.Dependencies.Count;
                    }
                }
                catch { }
            }

            InstallProgress.IsIndeterminate = false;
            InstallProgress.Value = 100;
            ProgressText.Text = "ГОТОВО";
            _activeCustomInstancePath = instance.FolderPath;
            _lastInstancePath = instance.FolderPath;
            LoadLibraryInstances();
            _ = SaveSettingsAsync(_backgroundPath);

            var summary = $"Сборка «{instance.Name}» успешно создана!\nПапка: {instance.FolderPath}";
            if (installedMods > 0)
            {
                summary += $"\n\nУстановлено основных модов: {installedMods}\nАвтоматически загружено зависимостей: {installedDeps}";
            }
            StatusText.Text = summary.Replace("\n", " ");
            ConfirmDialog.ShowSuccess(this, "Сборка создана", summary);
        }
        catch (Exception ex)
        {
            InstallProgress.IsIndeterminate = false;
            ProgressText.Text = "ОШИБКА";
            ConfirmDialog.ShowError(this, "Ошибка создания сборки", $"Не удалось создать сборку: {ex.Message}");
        }
        finally
        {
            CreateInstanceButton.IsEnabled = true;
        }
    }

    private async void LaunchLibraryInstance_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GameInstanceInfo instance) return;

        ApplyHomeInstanceSelection(instance, saveSelection: true);
        NavigateTo(0);
        await LaunchGameCoreAsync(instance.Version, instance.Loader, instance.FolderPath, null, 25565);
    }

    private void CheckInstanceIntegrity_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GameInstanceInfo instance) return;
        var dlg = new IntegrityCheckDialog(_minecraft, instance, _gameLanguage) { Owner = this };
        dlg.ShowDialog();
        if (dlg.AnyDownloaded)
        {
            LoadLibraryInstances();
            StatusText.Text = LocalizationService.T(_gameLanguage,
                $"Файлы сборки «{instance.Name}» проверены и восстановлены.",
                $"Build «{instance.Name}» files verified and restored.");
        }
    }

    private async void RepairInstance_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GameInstanceInfo instance) return;
        var (_, explanation, logContent) = AnalyzeCrash(instance.FolderPath, instance.Version, instance.Loader);
        var dialog = new RepairDialog(instance.Name, explanation, logContent, GetRepairChoices(instance.FolderPath, logContent)) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            await RunRepairWorkflowAsync(instance.FolderPath, instance.Version, instance.Loader, instance.Name, dialog.SelectedAction);
        }
    }

    private async void QuickRepair_Click(object sender, RoutedEventArgs e)
    {
        var version = _lastCrashVersion ?? (VersionBox.SelectedItem as MinecraftVersion)?.Id ?? "1.20.4";
        var loader = _lastCrashLoader ?? (GameLoaderBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "vanilla";
        var path = _lastCrashInstancePath ?? _activeCustomInstancePath ?? _minecraft.GetInstanceRoot(version, loader);
        var name = _lastCrashInstanceName ?? "Текущая сборка";
        var explanation = _lastCrashExplanation ?? "Обнаружен сбой при загрузке модификаций.";
        var log = _lastCrashReport ?? string.Join("\n", _minecraft.Logs.GetLogs().TakeLast(60));

        var dialog = new RepairDialog(name, explanation, log, GetRepairChoices(path, log)) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            await RunRepairWorkflowAsync(path, version, loader, name, dialog.SelectedAction);
        }
    }

    private static IReadOnlyList<string> GetRepairChoices(string instanceRoot, string log)
    {
        var choices = new List<string>();
        var mods = Path.Combine(instanceRoot, "mods");
        if (Directory.Exists(mods))
            choices.AddRange(Directory.GetFiles(mods, "*.jar").Select(f => "Отключить мод: " + Path.GetFileName(f)));
        foreach (var id in new[] { "fabric-api", "architectury", "cloth-config", "kotlin-for-forge", "kotlinforforge", "geckolib" })
            if (log.Contains(id, StringComparison.OrdinalIgnoreCase)) choices.Add("Установить библиотеку: " + id);
        return choices;
    }

    private async Task RunRepairWorkflowAsync(string instanceRoot, string version, string loader, string instanceName, string action)
    {
        PlayButton.IsEnabled = false;
        InstallProgress.IsIndeterminate = true;
        ProgressText.Text = "ПОЧИНКА";
        StatusText.Text = $"Восстанавливаю сборку {instanceName}…";

        try
        {
            var explicitActions = new List<string>();
            if (action.StartsWith("Отключить мод: ", StringComparison.Ordinal))
            {
                var filename = action["Отключить мод: ".Length..];
                var source = Path.Combine(instanceRoot, "mods", Path.GetFileName(filename));
                if (File.Exists(source))
                {
                    var disabled = Path.Combine(instanceRoot, "_disabled_mods");
                    Directory.CreateDirectory(disabled);
                    var target = Path.Combine(disabled, Path.GetFileName(source));
                    if (File.Exists(target)) target = Path.Combine(disabled, Path.GetFileNameWithoutExtension(source) + "-" + DateTime.Now.ToString("yyyyMMddHHmmss") + Path.GetExtension(source));
                    File.Move(source, target);
                    explicitActions.Add("По вашему выбору мод перемещён в _disabled_mods: " + Path.GetFileName(source));
                }
            }
            else if (action.StartsWith("Установить библиотеку: ", StringComparison.Ordinal))
            {
                var slug = action["Установить библиотеку: ".Length..];
                var result = await _modrinth.SearchAsync(slug, "mod", loader, version);
                var project = result.FirstOrDefault(x => x.Slug.Equals(slug, StringComparison.OrdinalIgnoreCase)) ?? result.FirstOrDefault();
                if (project is null) throw new InvalidOperationException($"В каталоге не найдена совместимая библиотека {slug} для {version} / {loader}.");
                var installed = await _modrinth.InstallAsync(project, "mod", loader, version, instanceRoot);
                explicitActions.Add("Установлена библиотека: " + project.Title + (installed.Dependencies.Count > 0 ? " вместе с обязательными зависимостями" : ""));
            }
            var report = await _minecraft.RepairInstanceAsync(instanceRoot, version, loader, progress =>
            {
                Dispatcher.Invoke(() => StatusText.Text = progress);
            }, allowAutomaticModChanges: false);

            InstallProgress.IsIndeterminate = false;
            InstallProgress.Value = 100;
            ProgressText.Text = "ПОЧИНЕНО";
            StatusText.Text = $"Сборка «{instanceName}» успешно починена и готова к запуску!";
            QuickRepairButton.Visibility = Visibility.Collapsed;
            _lastCrashReport = null;
            _lastCrashExplanation = null;
            LoadLibraryInstances();
            ConfirmDialog.ShowSuccess(this, "Восстановление завершено", (explicitActions.Count == 0 ? "Выбрано восстановление файлов игры и библиотек.\n\n" : string.Join("\n", explicitActions) + "\n\n") + report);
        }
        catch (Exception ex)
        {
            InstallProgress.IsIndeterminate = false;
            ProgressText.Text = "ОШИБКА";
            StatusText.Text = $"Ошибка починки: {ex.Message}";
            ConfirmDialog.ShowError(this, "Ошибка восстановления", $"Не удалось завершить восстановление: {ex.Message}");
        }
        finally
        {
            PlayButton.IsEnabled = true;
        }
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        UpdateProgressBar.Visibility = Visibility.Visible;
        UpdateProgressBar.IsIndeterminate = true;
        UpdateProgressBar.Value = 0;
        UpdateStatusText.Text = "Проверка обновлений...";

        try
        {
            var currentExe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(currentExe) || !File.Exists(currentExe))
            {
                UpdateStatusText.Text = "Не удалось определить путь к исполняемому файлу лаунчера.";
                return;
            }

            // --- Проверяем последнюю версию через GitHub Releases API ---
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            http.DefaultRequestHeaders.Add("User-Agent", "KSLauncher/" + CurrentVersion);

            UpdateStatusText.Text = "Проверка версии на GitHub...";
            var releaseJson = await http.GetStringAsync(GitHubReleasesApi);
            using var releaseDoc = JsonDocument.Parse(releaseJson);
            var tagName = releaseDoc.RootElement.GetProperty("tag_name").GetString() ?? "";
            var latestVersion = tagName.TrimStart('v');

            if (Version.TryParse(latestVersion, out var latest) &&
                Version.TryParse(CurrentVersion, out var current) &&
                latest <= current)
            {
                UpdateProgressBar.IsIndeterminate = false;
                UpdateProgressBar.Value = 100;
                UpdateStatusText.Text = $"У вас уже установлена последняя версия (v{CurrentVersion}).";
                ConfirmDialog.ShowSuccess(this, "Обновлений нет",
                    $"KSLauncher v{CurrentVersion} — это последняя версия.\nОбновление не требуется.");
                return;
            }

            UpdateStatusText.Text = $"Доступна версия v{latestVersion}! Начинаю загрузку...";

            // --- Получаем URL скачивания и SHA-256 digest из assets релиза (приоритет точному KSLauncher.exe) ---
            string? downloadUrl = null;
            string? expectedSha256 = null;
            if (releaseDoc.RootElement.TryGetProperty("assets", out var assets))
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() : "";
                    if (string.Equals(name, "KSLauncher.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        downloadUrl = asset.GetProperty("browser_download_url").GetString();
                        if (asset.TryGetProperty("digest", out var dEl) && dEl.GetString() is { } dig && dig.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                            expectedSha256 = dig[7..];
                        break;
                    }
                    if (downloadUrl == null &&
                        name?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true &&
                        name.Contains("Launcher", StringComparison.OrdinalIgnoreCase) &&
                        !name.Contains("Installer", StringComparison.OrdinalIgnoreCase) &&
                        !name.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                    {
                        downloadUrl = asset.GetProperty("browser_download_url").GetString();
                        if (asset.TryGetProperty("digest", out var dEl) && dEl.GetString() is { } dig && dig.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                            expectedSha256 = dig[7..];
                    }
                }
            }

            // Запасные зеркала
            string[] updateMirrors = downloadUrl != null
                ? [downloadUrl, "https://kslauncher.pages.dev/KSLauncher.exe", "https://k1nexis.github.io/KSLauncher/KSLauncher.exe"]
                : ["https://kslauncher.pages.dev/KSLauncher.exe", "https://k1nexis.github.io/KSLauncher/KSLauncher.exe"];

            var tempExe = Path.Combine(Path.GetTempPath(), $"KSLauncher_new_{Guid.NewGuid():N}.exe");

            System.Net.Http.HttpResponseMessage? response = null;
            Exception? lastMirrorError = null;
            foreach (var mirrorUrl in updateMirrors)
            {
                try
                {
                    using var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    var candidate = await http.GetAsync(mirrorUrl, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, connectCts.Token);
                    if (candidate.IsSuccessStatusCode)
                    {
                        response = candidate;
                        UpdateStatusText.Text = $"Скачиваю v{latestVersion} с {new Uri(mirrorUrl).Host}...";
                        break;
                    }
                    candidate.Dispose();
                }
                catch (Exception mirrorEx) { lastMirrorError = mirrorEx; }
            }

            if (response == null)
                throw new InvalidOperationException($"Все зеркала недоступны ({lastMirrorError?.Message ?? "таймаут"}).");

            using var activeResponse = response;
            var totalBytes = activeResponse.Content.Headers.ContentLength ?? -1L;
            using var source = await activeResponse.Content.ReadAsStreamAsync();
            using var target = new FileStream(tempExe, FileMode.Create, FileAccess.Write, FileShare.None);

            var buffer = new byte[81920];
            long totalRead = 0;
            int bytesRead;
            UpdateProgressBar.IsIndeterminate = false;

            while ((bytesRead = await source.ReadAsync(buffer)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, bytesRead));
                totalRead += bytesRead;
                if (totalBytes > 0)
                {
                    var pct = (double)totalRead / totalBytes * 100.0;
                    Dispatcher.Invoke(() =>
                    {
                        UpdateProgressBar.Value = pct;
                        UpdateStatusText.Text = $"Загружено {pct:F0}% ({totalRead / 1048576.0:F1} МБ из {totalBytes / 1048576.0:F1} МБ)...";
                    });
                }
                else
                {
                    Dispatcher.Invoke(() =>
                    {
                        UpdateProgressBar.IsIndeterminate = true;
                        UpdateStatusText.Text = $"Загружено {totalRead / 1048576.0:F1} МБ...";
                    });
                }
            }

            target.Close();

            if (new FileInfo(tempExe).Length < 500_000)
                throw new InvalidOperationException("Загруженный файл повреждён или неполный.");

            if (!string.IsNullOrWhiteSpace(expectedSha256))
            {
                UpdateStatusText.Text = "Проверка контрольной суммы SHA-256...";
                if (!await ModSecurityService.VerifyHashAsync(tempExe, expectedSha256, System.Security.Cryptography.HashAlgorithmName.SHA256))
                {
                    try { File.Delete(tempExe); } catch { }
                    throw new InvalidDataException("Контрольная сумма SHA-256 обновления не совпала! Установка отменена.");
                }
            }

            UpdateStatusText.Text = "Проверка обновления встроенной защитой...";
            var exeScan = await ModSecurityService.ScanWithDefenderAsync(tempExe);
            if (!exeScan.IsSafe)
            {
                try { File.Delete(tempExe); } catch { }
                throw new InvalidDataException($"Обновление заблокировано проверкой безопасности: {exeScan.ThreatReason}");
            }

            UpdateProgressBar.IsIndeterminate = false;
            UpdateProgressBar.Value = 100;
            UpdateStatusText.Text = $"KSLauncher v{latestVersion} скачан! Готов к установке.";

            var answer = ConfirmDialog.Show(this, $"Обновление до v{latestVersion} готово",
                $"Новая версия загружена!\nЛаунчер сейчас перезапустится для завершения обновления.",
                "Обновить и перезапустить", "Отмена");

            if (!answer)
            {
                try { File.Delete(tempExe); } catch { }
                UpdateStatusText.Text = "Обновление отложено.";
                return;
            }

            var currentPid = Environment.ProcessId;
            var updaterBat = Path.Combine(Path.GetTempPath(), $"ks_updater_{currentPid}.bat");
            var batScript = $@"@echo off
chcp 65001 >nul
timeout /t 1 /nobreak >nul
:waitloop
tasklist /fi ""PID eq {currentPid}"" 2>nul | findstr /i ""{currentPid}"" >nul
if not errorlevel 1 (
    timeout /t 1 /nobreak >nul
    goto waitloop
)
copy /y ""{tempExe}"" ""{currentExe}"" >nul
del ""{tempExe}"" >nul 2>&1
start """" ""{currentExe}""
del ""%~f0"" >nul 2>&1
";
            File.WriteAllText(updaterBat, batScript, new System.Text.UTF8Encoding(false));
            Process.Start(new ProcessStartInfo { FileName = updaterBat, CreateNoWindow = true, UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            UpdateProgressBar.Visibility = Visibility.Collapsed;
            UpdateStatusText.Text = $"Ошибка: {ex.Message}";
            ConfirmDialog.ShowError(this, "Ошибка обновления", $"Не удалось загрузить или применить обновление:\n{ex.Message}");
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private async Task CheckForUpdateSilentlyAsync()
    {
        // Если пользователь нажал "Напомнить позже" и срок не истёк — пропускаем
        if (_updateSnoozeUntil.HasValue && DateTime.Now < _updateSnoozeUntil.Value)
            return;

        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.Add("User-Agent", "KSLauncher/" + CurrentVersion);

            var json = await http.GetStringAsync(GitHubReleasesApi);
            using var doc = JsonDocument.Parse(json);
            var tagName = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            var latestVersion = tagName.TrimStart('v');

            if (!Version.TryParse(latestVersion, out var latest)) return;
            if (!Version.TryParse(CurrentVersion, out var current)) return;
            if (latest <= current) return;

            var releaseNotes = doc.RootElement.TryGetProperty("body", out var bodyEl)
                ? bodyEl.GetString() ?? ""
                : "";
            if (releaseNotes.Length > 300)
                releaseNotes = releaseNotes[..300] + "...";

            Dispatcher.Invoke(() => ShowUpdateNotificationDialog(latestVersion, releaseNotes));
        }
        catch { /* не мешаем работе если нет интернета */ }
    }

    private void ShowUpdateNotificationDialog(string latestVersion, string releaseNotes)
    {
        var msg = $"Доступна новая версия KSLauncher: v{latestVersion}\n" +
                  $"(установлена: v{CurrentVersion})\n\n" +
                  (string.IsNullOrWhiteSpace(releaseNotes) ? "" : $"Что нового:\n{releaseNotes}\n\n") +
                  "Вы можете обновиться сейчас или напомнить позже.";

        // Диалог с 3 кнопками: Обновить / В настройки / Напомнить позже (3 дня)
        var dlg = new UpdateNotificationDialog(this, latestVersion, msg);
        dlg.ShowDialog();

        switch (dlg.Result)
        {
            case UpdateDialogResult.UpdateNow:
                NavigateTo(4); // вкладка Настройки
                CheckUpdate_Click(this, new System.Windows.RoutedEventArgs());
                break;
            case UpdateDialogResult.GoToSettings:
                NavigateTo(4);
                break;
            case UpdateDialogResult.RemindLater:
                _updateSnoozeUntil = DateTime.Now.AddDays(3);
                _ = SaveSettingsAsync(_backgroundPath);
                break;
        }
    }

    private void OpenInstanceFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GameInstanceInfo instance) return;
        if (Directory.Exists(instance.FolderPath))
        {
            Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = instance.FolderPath, UseShellExecute = true });
        }
    }

    private void DeleteInstance_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GameInstanceInfo instance) return;
        var confirmed = ConfirmDialog.Show(this, "Удаление сборки", $"Удалить сборку «{instance.Name}»?\nВсе моды и файлы этой сборки будут безвозвратно удалены.", "Удалить", "Отмена", isDestructive: true);
        if (confirmed)
        {
            try
            {
                _minecraft.Instances.DeleteInstance(instance.FolderPath);
                LoadLibraryInstances();
                StatusText.Text = $"Сборка «{instance.Name}» удалена.";
            }
            catch (Exception ex)
            {
                ConfirmDialog.ShowInfo(this, "Ошибка удаления", $"Не удалось удалить сборку: {ex.Message}");
            }
        }
    }

    // ==========================================
    // КАТАЛОГ МОДОВ (Modrinth & CurseForge, Enter-search, Styling)
    // ==========================================

    private void ModSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SearchMods_Click(sender, e);
        }
    }

    private void ModSourceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady) return;
        UpdateFilterTiles(ModSourceButtons, (ModSourceBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "modrinth");
        ScheduleModSearch();
    }

    private void ModSourceButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag?.ToString() is not { } source) return;
        ModSourceBox.SelectedItem = ModSourceBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Tag?.ToString(), source, StringComparison.OrdinalIgnoreCase));
    }

    private void ModLoaderButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag?.ToString() is not { } loader) return;
        ModLoaderBox.SelectedItem = ModLoaderBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Tag?.ToString(), loader, StringComparison.OrdinalIgnoreCase));
    }

    private void UpdateFilterTiles(Panel panel, string selectedTag)
    {
        foreach (var button in panel.Children.OfType<Button>())
        {
            var selected = string.Equals(button.Tag?.ToString(), selectedTag, StringComparison.OrdinalIgnoreCase);
            button.Background = (Brush)FindResource(selected ? "Accent" : "AccentSurfaceSoft");
            button.BorderBrush = (Brush)FindResource(selected ? "Accent" : "SurfaceBorder");
            button.Foreground = selected
                ? new SolidColorBrush(Color.FromRgb(16, 21, 18))
                : new SolidColorBrush(Color.FromRgb(216, 229, 222));
        }
    }

    private void ModFilters_SelectionChanged(object sender, SelectionChangedEventArgs e) => ScheduleModSearch();

    private void ModSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ScheduleModSearch();

    private void ProjectTypeButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string projectType) return;
        _selectedProjectType = projectType;
        foreach (var button in ProjectTypeButtons.Children.OfType<Button>())
        {
            var selected = string.Equals(button.Tag?.ToString(), projectType, StringComparison.OrdinalIgnoreCase);
            button.Background = (Brush)FindResource(selected ? "Accent" : "Panel");
            button.BorderBrush = (Brush)FindResource(selected ? "Accent" : "SurfaceBorder");
            button.Foreground = selected ? new SolidColorBrush(Color.FromRgb(16, 21, 18)) : new SolidColorBrush(Color.FromRgb(216, 229, 222));
        }
        ScheduleModSearch();
    }

    private void ScheduleModSearch()
    {
        if (!_uiReady || ModVersionBox?.SelectedItem is null) return;
        _modSearchDebounce?.Cancel();
        _modSearchDebounce?.Dispose();
        _modSearchDebounce = new CancellationTokenSource();
        _ = DebouncedModSearchAsync(_modSearchDebounce.Token);
    }

    private async Task DebouncedModSearchAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(450, cancellationToken);
            if (!cancellationToken.IsCancellationRequested)
                SearchMods_Click(this, new RoutedEventArgs());
        }
        catch (OperationCanceledException) { }
    }

    private async void SearchMods_Click(object sender, RoutedEventArgs e)
    {
        var requestId = Interlocked.Increment(ref _modSearchRequestId);
        var platform = (ModSourceBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "modrinth";
        var projectType = _selectedProjectType;
        var selectedLoader = ModLoaderBox.SelectedItem as ComboBoxItem;
        var loader = selectedLoader?.Tag?.ToString() ?? "fabric";
        var loaderTitle = selectedLoader?.Content?.ToString() ?? "Fabric";
        var gameVersion = (ModVersionBox.SelectedItem as MinecraftVersion)?.Id ?? "";
        var versionTitle = string.IsNullOrWhiteSpace(gameVersion) ? "Любая" : gameVersion;
        var query = ModSearchBox.Text.Trim();

        try
        {
            ModCatalogResultText.Text = string.IsNullOrWhiteSpace(query)
                ? $"Загружаю популярные {GetProjectTypeLabel(projectType)} из {(platform == "curseforge" ? "CurseForge" : "Modrinth")}…"
                : $"Ищу {GetProjectTypeLabel(projectType)}…";
            var unifiedList = new List<UnifiedModItem>();

            if (platform == "curseforge")
            {
                var cfResults = await _curseforge.SearchAsync(query, projectType, loader, gameVersion);
                if (requestId != Interlocked.Read(ref _modSearchRequestId)) return;
                foreach (var cf in cfResults)
                {
                    unifiedList.Add(new UnifiedModItem(
                        Id: cf.Id.ToString(),
                        Slug: cf.Slug,
                        Title: cf.Title,
                        Description: string.IsNullOrWhiteSpace(cf.Description) ? "Описание отсутствует." : cf.Description,
                        Downloads: cf.Downloads,
                        ProjectType: cf.ProjectType,
                        Platform: "CurseForge",
                        PlatformColor: "#FF6B00",
                        RawProject: cf,
                        Loader: loaderTitle,
                        Version: versionTitle,
                        IconUrl: cf.IconUrl,
                        AvatarGlyph: GetAvatarGlyph(cf.Title),
                        AvatarStart: GetAvatarColor(cf.Title, 0),
                        AvatarEnd: GetAvatarColor(cf.Title, 1),
                        CoverUrl: cf.IconUrl
                    ));
                }
            }
            else
            {
                var mrResults = await _modrinth.SearchAsync(query, projectType, loader, gameVersion);
                if (requestId != Interlocked.Read(ref _modSearchRequestId)) return;
                foreach (var mr in mrResults)
                {
                    unifiedList.Add(new UnifiedModItem(
                        Id: mr.ProjectId,
                        Slug: mr.Slug,
                        Title: mr.Title,
                        Description: string.IsNullOrWhiteSpace(mr.Description) ? "Описание отсутствует." : mr.Description,
                        Downloads: mr.Downloads,
                        ProjectType: mr.ProjectType,
                        Platform: "Modrinth",
                        PlatformColor: "#1BD96A",
                        RawProject: mr,
                        Loader: loaderTitle,
                        Version: versionTitle,
                        IconUrl: mr.IconUrl,
                        AvatarGlyph: GetAvatarGlyph(mr.Title),
                        AvatarStart: GetAvatarColor(mr.Title, 0),
                        AvatarEnd: GetAvatarColor(mr.Title, 1),
                        CoverUrl: string.IsNullOrWhiteSpace(mr.FeaturedGallery) ? mr.IconUrl : mr.FeaturedGallery,
                        HasWideCover: !string.IsNullOrWhiteSpace(mr.FeaturedGallery)
                    ));
                }
            }

            ModsList.ItemsSource = unifiedList;
            ModCatalogResultText.Text = $"{GetProjectTypeLabel(projectType)}: найдено проектов — {unifiedList.Count}. Совместимость фильтруется по выбранным версии и загрузчику.";
        }
        catch (Exception ex)
        {
            if (requestId == Interlocked.Read(ref _modSearchRequestId))
                ModCatalogResultText.Text = $"Каталог временно недоступен: {ex.Message}";
        }
    }

    private static string GetProjectTypeLabel(string projectType) => projectType switch
    {
        "modpack" => "Сборки", "resourcepack" => "Ресурспаки", "shader" => "Шейдеры", _ => "Моды"
    };

    private static string GetAvatarGlyph(string title) => string.IsNullOrWhiteSpace(title) ? "✦" : title.Trim()[0].ToString().ToUpperInvariant();

    private static string GetAvatarColor(string title, int offset)
    {
        string[][] pairs = [["#F97316", "#DB2777"], ["#06B6D4", "#4F46E5"], ["#84CC16", "#0D9488"], ["#F43F5E", "#7C3AED"], ["#EAB308", "#EA580C"], ["#14B8A6", "#2563EB"]];
        var index = (uint)StringComparer.OrdinalIgnoreCase.GetHashCode(title ?? "") % (uint)pairs.Length;
        return pairs[(index + (uint)offset) % (uint)pairs.Length][offset];
    }

    private void BuildModeManual_Click(object sender, RoutedEventArgs e) => SetBuildCreationMode(useAi: false);

    private void BuildModeAi_Click(object sender, RoutedEventArgs e) => SetBuildCreationMode(useAi: true);

    private void SetBuildCreationMode(bool useAi)
    {
        _aiBuildMode = useAi;
        BuildEditorColumns.ColumnDefinitions[0].Width = new GridLength(useAi ? 0.82 : 1, GridUnitType.Star);
        BuildEditorColumns.ColumnDefinitions[1].Width = useAi ? new GridLength(1.18, GridUnitType.Star) : new GridLength(0, GridUnitType.Pixel);
        AiBuildDrawer.Visibility = useAi ? Visibility.Visible : Visibility.Collapsed;
        ManualPopularModsPanel.Visibility = useAi ? Visibility.Collapsed : Visibility.Visible;
        CreateInstanceButton.Visibility = useAi ? Visibility.Collapsed : Visibility.Visible;
        UpdateBuildModeButton(BuildModeManualButton, selected: !useAi);
        UpdateBuildModeButton(BuildModeAiButton, selected: useAi);
    }

    private void UpdateBuildModeButton(Button button, bool selected)
    {
        button.Background = (Brush)FindResource(selected ? "Accent" : "AccentSurfaceSoft");
        button.BorderBrush = (Brush)FindResource(selected ? "Accent" : "SurfaceBorder");
        button.Foreground = selected ? new SolidColorBrush(Color.FromRgb(16, 21, 18)) : new SolidColorBrush(Color.FromRgb(244, 247, 245));
    }

    private static IReadOnlyList<string> BuildAiSearchTerms(string prompt)
    {
        var terms = new List<string>();
        var intents = new (string[] Words, string[] Queries)[]
        {
            (["pvp", "пвп", "дуэл", "арен", "спайк", "spike"], ["pvp", "combat", "spikes", "weapons"]),
            (["маг", "magic", "волшеб", "заклин", "spell"], ["magic", "spells"]),
            (["приключ", "adventure", "исслед", "данж", "dungeon", "квест"], ["adventure", "dungeon"]),
            (["биом", "world", "мир", "природ", "landscape", "генерац"], ["world generation", "biome"]),
            (["fps", "оптим", "быстр", "производ", "лаг", "optimization", "performance"], ["optimization", "performance"]),
            (["тех", "technology", "машин", "индустр", "механ", "энерг"], ["technology", "machines"]),
            (["строй", "строит", "декор", "decoration", "уют"], ["building", "decoration"]),
            (["еда", "кулинар", "food", "ферм", "сельск"], ["food", "farming"]),
            (["интерфейс", "hud", "мини-карт", "minimap", "карта", "ui"], ["map", "hud"]),
            (["оруж", "weapon", "брон", "armor", "бой", "combat"], ["combat", "weapons"]),
            (["график", "шейдер", "shader", "красив", "визуал"], ["visuals", "shaders"]),
            (["мультиплеер", "server", "сервер", "друз", "совмест"], ["multiplayer", "utility"])
        };
        foreach (var intent in intents)
            if (intent.Words.Any(word => prompt.Contains(word, StringComparison.OrdinalIgnoreCase)))
                terms.AddRange(intent.Queries);

        var stopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "хочу", "хотел", "хотелось", "сделай", "сборку", "сборка", "поставь", "туда", "чтобы", "типа", "играть", "для", "with", "want", "make", "build", "modded", "mods", "minecraft", "the", "and", "that", "into"
        };
        var userWords = Regex.Matches(prompt.ToLowerInvariant(), @"[\p{L}\p{N}_+-]{3,}")
            .Select(match => match.Value)
            .Where(word => !stopWords.Contains(word));
        terms.AddRange(userWords);
        var distinct = terms.Where(term => !string.IsNullOrWhiteSpace(term)).Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToArray();
        return distinct.Length > 0 ? distinct : [prompt.Trim()];
    }

    private async Task<IReadOnlyList<UnifiedModItem>> SearchAiCatalogAsync(string term, string catalog, string loader, string gameVersion)
    {
        try
        {
            if (catalog == "Modrinth")
            {
                var projects = await _modrinth.SearchAsync(term, "mod", loader, gameVersion);
                return projects.Take(5).Select(project => new UnifiedModItem(
                    project.ProjectId, project.Slug, project.Title, project.Description, project.Downloads, "mod", "Modrinth", "#16885B", project,
                    loader, gameVersion, project.IconUrl, GetAvatarGlyph(project.Title), GetAvatarColor(project.Title, 0), GetAvatarColor(project.Title, 1))).ToArray();
            }

            var curseForgeProjects = await _curseforge.SearchAsync(term, "mod", loader, gameVersion);
            return curseForgeProjects.Take(5).Select(project => new UnifiedModItem(
                project.Id.ToString(), project.Slug, project.Title, project.Description, project.Downloads, "mod", "CurseForge", "#B6541A", project,
                loader, gameVersion, project.IconUrl, GetAvatarGlyph(project.Title), GetAvatarColor(project.Title, 0), GetAvatarColor(project.Title, 1))).ToArray();
        }
        catch (Exception ex)
        {
            _minecraft.Logs.Append($"AI catalog lookup ({catalog}, {term}): {ex.Message}");
            return [];
        }
    }

    private async void FindAiBuildMods_Click(object sender, RoutedEventArgs e)
    {
        if (NewInstanceVersionBox.SelectedItem is not MinecraftVersion version)
        {
            AiBuildAssistantStatus.Text = "Сначала выбери версию Minecraft слева.";
            return;
        }
        var prompt = AiBuildPromptBox.Text.Trim();
        if (prompt.Length < 3)
        {
            AiBuildAssistantStatus.Text = "Добавь немного деталей: режим игры, стиль или функции.";
            return;
        }
        var loader = (NewInstanceLoaderBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "fabric";
        if (loader.Equals("vanilla", StringComparison.OrdinalIgnoreCase))
        {
            AiBuildAssistantStatus.Text = "Для модов выбери Fabric, Forge, NeoForge или Quilt.";
            return;
        }

        AiBuildButton.IsEnabled = false;
        AiCreateBuildButton.IsEnabled = false;
        AiBuildAssistantStatus.Text = "Ищу подходящие проекты в Modrinth и CurseForge…";
        try
        {
            var terms = BuildAiSearchTerms(prompt);
            var searches = terms.SelectMany(term => new[]
            {
                SearchAiCatalogAsync(term, "Modrinth", loader, version.Id),
                SearchAiCatalogAsync(term, "CurseForge", loader, version.Id)
            }).ToArray();
            var results = await Task.WhenAll(searches);
            var projects = results.SelectMany(list => list)
                .DistinctBy(project => project.Platform + ":" + project.Id)
                .Select(project => new AiBuildSuggestion(project, CalculateSuggestionRelevance(project, prompt)))
                .OrderByDescending(suggestion => suggestion.Relevance)
                .ThenByDescending(suggestion => suggestion.Project.Downloads)
                .Take(12)
                .ToArray();

            AiRecommendationsList.ItemsSource = projects;
            AiCreateBuildButton.IsEnabled = projects.Length > 0;
            AiBuildAssistantStatus.Text = projects.Length == 0
                ? "Совпадений не нашёл. Измени описание, версию или ядро и попробуй снова."
                : $"Нашёл {projects.Length} модов. Отметь нужные, сними лишние — сборка создастся только после твоего нажатия.";
        }
        catch (Exception ex)
        {
            AiBuildAssistantStatus.Text = "Не удалось получить каталоги: " + ex.Message;
        }
        finally { AiBuildButton.IsEnabled = true; }
    }

    private static int CalculateSuggestionRelevance(UnifiedModItem project, string prompt)
    {
        var words = Regex.Matches(prompt.ToLowerInvariant(), @"[\p{L}\p{N}_+-]{3,}").Select(match => match.Value).Distinct().ToArray();
        var title = project.Title.ToLowerInvariant();
        var description = project.Description.ToLowerInvariant();
        return words.Sum(word => (title.Contains(word, StringComparison.Ordinal) ? 8 : 0) + (description.Contains(word, StringComparison.Ordinal) ? 2 : 0));
    }

    private async void AiCreateBuild_Click(object sender, RoutedEventArgs e)
    {
        if (NewInstanceVersionBox.SelectedItem is not MinecraftVersion version)
        {
            AiBuildAssistantStatus.Text = "Выбери версию Minecraft слева.";
            return;
        }
        var selected = AiRecommendationsList.Items.OfType<AiBuildSuggestion>().Where(suggestion => suggestion.IsSelected).ToArray();
        if (selected.Length == 0)
        {
            AiBuildAssistantStatus.Text = "Отметь хотя бы один мод для установки.";
            return;
        }
        var name = string.IsNullOrWhiteSpace(NewInstanceNameBox.Text) ? "Моя сборка" : NewInstanceNameBox.Text.Trim();
        var loader = (NewInstanceLoaderBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "fabric";
        AiCreateBuildButton.IsEnabled = false;
        AiBuildAssistantStatus.Text = $"Создаю «{name}» и устанавливаю выбранные моды…";
        try
        {
            var instance = _minecraft.Instances.CreateInstance(name, version.Id, loader);
            var failures = new List<string>();
            int installed = 0;
            foreach (var suggestion in selected)
            {
                var project = suggestion.Project;
                AiBuildAssistantStatus.Text = $"Устанавливаю {project.Title} ({installed + 1}/{selected.Length})…";
                try
                {
                    if (project.RawProject is ModrinthProject modrinthProject)
                        await _modrinth.InstallAsync(modrinthProject, "mod", loader, version.Id, instance.FolderPath);
                    else if (project.RawProject is CurseForgeProject curseForgeProject)
                        await _curseforge.InstallAsync(curseForgeProject, "mod", loader, version.Id, instance.FolderPath);
                    installed++;
                }
                catch (Exception ex)
                {
                    failures.Add(project.Title + ": " + ex.Message);
                    _minecraft.Logs.Append("AI build install failed " + project.Title + ": " + ex.Message, isError: true);
                }
            }
            _activeCustomInstancePath = instance.FolderPath;
            _lastInstancePath = instance.FolderPath;
            LoadLibraryInstances();
            _ = SaveSettingsAsync(_backgroundPath);
            AiBuildAssistantStatus.Text = $"Сборка готова. Установлено модов: {installed} из {selected.Length}.";
            var report = $"{name}\nMinecraft {version.Id} · {loader}\nУстановлено модов: {installed} из {selected.Length}.";
            if (failures.Count > 0) report += "\n\nНе удалось установить:\n• " + string.Join("\n• ", failures.Take(5));
            ConfirmDialog.ShowSuccess(this, "Сборка готова", report);
        }
        catch (Exception ex)
        {
            AiBuildAssistantStatus.Text = "Не удалось создать сборку: " + ex.Message;
            ConfirmDialog.ShowError(this, "Мастер сборки", ex.Message);
        }
        finally { AiCreateBuildButton.IsEnabled = true; }
    }

    private bool _suppressTargetInstanceSync;

    private void RefreshModTargetInstances(string? preferFolderPath = null)
    {
        if (ModTargetInstanceBox == null) return;
        var instances = _minecraft.Instances.GetInstances();
        var currentPath = preferFolderPath ?? (ModTargetInstanceBox.SelectedItem as GameInstanceInfo)?.FolderPath ?? _activeCustomInstancePath;

        _suppressTargetInstanceSync = true;
        ModTargetInstanceBox.ItemsSource = instances;
        if (!string.IsNullOrWhiteSpace(currentPath))
        {
            var match = instances.FirstOrDefault(i => i.FolderPath.Equals(currentPath, StringComparison.OrdinalIgnoreCase));
            ModTargetInstanceBox.SelectedItem = match;
        }
        _suppressTargetInstanceSync = false;
        UpdateModTargetInfoText();
    }

    private void UpdateModTargetInfoText()
    {
        if (ModTargetInfoText == null) return;
        if (ModTargetInstanceBox.SelectedItem is GameInstanceInfo inst)
            ModTargetInfoText.Text = $"{inst.Version} • {inst.Loader} • {inst.ModsCount} мод.";
        else
            ModTargetInfoText.Text = "Сборка не выбрана (поиск по фильтрам)";
    }

    private void ModTargetInstanceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressTargetInstanceSync) return;
        if (ModTargetInstanceBox.SelectedItem is GameInstanceInfo inst)
        {
            ApplyHomeInstanceSelection(inst, saveSelection: true);
            _suppressProfileClear = true;
            try
            {
                foreach (var item in ModVersionBox.Items)
                {
                    if (item is MinecraftVersion mv && mv.Id.Equals(inst.Version, StringComparison.OrdinalIgnoreCase))
                    {
                        ModVersionBox.SelectedItem = mv;
                        break;
                    }
                }
                foreach (var item in ModLoaderBox.Items)
                {
                    if (item is ComboBoxItem cbi && string.Equals(cbi.Tag?.ToString(), inst.Loader, StringComparison.OrdinalIgnoreCase))
                    {
                        ModLoaderBox.SelectedItem = cbi;
                        break;
                    }
                }
            }
            finally
            {
                _suppressProfileClear = false;
            }
            UpdateModTargetInfoText();
            SearchMods_Click(sender, e);
        }
        else
        {
            UpdateModTargetInfoText();
        }
    }

    private void ClearModTargetInstance_Click(object sender, RoutedEventArgs e)
    {
        ModTargetInstanceBox.SelectedItem = null;
        ApplyHomeInstanceSelection(null, saveSelection: true);
        UpdateModTargetInfoText();
    }

    private void OpenInstanceMods_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GameInstanceInfo instance) return;
        ApplyHomeInstanceSelection(instance, saveSelection: true);
        NavigateTo(2);
        RefreshModTargetInstances(instance.FolderPath);
        ModTargetInstanceBox_SelectionChanged(sender, new SelectionChangedEventArgs(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent, Array.Empty<object>(), Array.Empty<object>()));
    }

    private async void UpdateAllMods_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GameInstanceInfo instance) return;

        var modsFolder = System.IO.Path.Combine(instance.FolderPath, "mods");
        if (!System.IO.Directory.Exists(modsFolder))
        {
            ConfirmDialog.ShowSuccess(this, "Нет модов", $"В сборке «{instance.Name}» папка mods пуста или отсутствует.");
            return;
        }

        var jars = System.IO.Directory.GetFiles(modsFolder, "*.jar");
        if (jars.Length == 0)
        {
            ConfirmDialog.ShowSuccess(this, "Нет модов", $"В сборке «{instance.Name}» нет .jar файлов модов.");
            return;
        }

        StatusText.Text = $"Проверка обновлений модов сборки «{instance.Name}»...";
        InstallProgress.IsIndeterminate = true;

        int updated = 0, failed = 0, skipped = 0;
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("KSLauncher/0.5.4");

            foreach (var jar in jars)
            {
                var fileName = System.IO.Path.GetFileName(jar);
                StatusText.Text = $"Проверка: {fileName}...";

                try
                {
                    // Вычисляем SHA512 хеш JAR для поиска через Modrinth hash lookup API
                    string sha512;
                    using (var sha = System.Security.Cryptography.SHA512.Create())
                    using (var fs = System.IO.File.OpenRead(jar))
                    {
                        var hashBytes = await Task.Run(() => sha.ComputeHash(fs));
                        sha512 = BitConverter.ToString(hashBytes).Replace("-", "").ToLowerInvariant();
                    }

                    // Поиск файла мода по хешу через Modrinth API
                    var hashLookupUrl = $"https://api.modrinth.com/v2/version_file/{sha512}?algorithm=sha512";
                    var hashResp = await http.GetAsync(hashLookupUrl);
                    if (!hashResp.IsSuccessStatusCode) { skipped++; continue; }

                    var hashJson = await hashResp.Content.ReadAsStringAsync();
                    using var hashDoc = System.Text.Json.JsonDocument.Parse(hashJson);
                    var projectId = hashDoc.RootElement.GetProperty("project_id").GetString();
                    var currentVersionId = hashDoc.RootElement.GetProperty("id").GetString();

                    // Получаем последнюю версию мода для данной версии Minecraft и загрузчика
                    var loader = instance.Loader.ToLowerInvariant();
                    var latestUrl = $"https://api.modrinth.com/v2/project/{projectId}/version?game_versions=[\"{instance.Version}\"]&loaders=[\"{loader}\"]";
                    var latestResp = await http.GetAsync(latestUrl);
                    if (!latestResp.IsSuccessStatusCode) { skipped++; continue; }

                    var latestJson = await latestResp.Content.ReadAsStringAsync();
                    using var latestDoc = System.Text.Json.JsonDocument.Parse(latestJson);
                    if (latestDoc.RootElement.GetArrayLength() == 0) { skipped++; continue; }

                    var latestVersion = latestDoc.RootElement[0];
                    var latestVersionId = latestVersion.GetProperty("id").GetString();
                    if (latestVersionId == currentVersionId) { skipped++; continue; } // уже актуален

                    // Есть обновление — скачиваем
                    var files = latestVersion.GetProperty("files");
                    if (files.GetArrayLength() == 0) { skipped++; continue; }

                    var primaryFile = files.EnumerateArray()
                        .FirstOrDefault(f => f.TryGetProperty("primary", out var p) && p.GetBoolean());
                    if (primaryFile.ValueKind == System.Text.Json.JsonValueKind.Undefined)
                        primaryFile = files[0];

                    var downloadUrl = primaryFile.GetProperty("url").GetString()!;
                    var newFileName = primaryFile.GetProperty("filename").GetString()!;
                    var newPath = System.IO.Path.Combine(modsFolder, newFileName);

                    if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out var modUri) || modUri.Scheme != Uri.UriSchemeHttps || modUri.Host != "cdn.modrinth.com")
                        throw new InvalidOperationException("Отклонён небезопасный URL обновления мода.");

                    StatusText.Text = $"Обновление: {fileName} → {newFileName}...";
                    var modBytes = await http.GetByteArrayAsync(modUri);
                    var tempPath = newPath + ".download";
                    await System.IO.File.WriteAllBytesAsync(tempPath, modBytes);

                    if (primaryFile.TryGetProperty("hashes", out var hashes) && hashes.TryGetProperty("sha512", out var shaEl) && shaEl.GetString() is { } expectedSha512)
                    {
                        if (!await ModSecurityService.VerifyHashAsync(tempPath, expectedSha512, System.Security.Cryptography.HashAlgorithmName.SHA512))
                        {
                            try { System.IO.File.Delete(tempPath); } catch { }
                            throw new InvalidDataException($"Хэш SHA-512 мода {newFileName} не совпал.");
                        }
                    }

                    var modScan = await ModSecurityService.ScanFileAsync(tempPath, isJar: newFileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase), runDefender: true);
                    if (!modScan.IsSafe)
                    {
                        try { System.IO.File.Delete(tempPath); } catch { }
                        throw new InvalidDataException($"Обновление мода {newFileName} заблокировано: {modScan.ThreatReason}");
                    }

                    System.IO.File.Move(tempPath, newPath, overwrite: true);

                    // Удаляем старый JAR если имя изменилось
                    if (!string.Equals(jar, newPath, StringComparison.OrdinalIgnoreCase))
                        System.IO.File.Delete(jar);

                    updated++;
                }
                catch { failed++; }
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Ошибка проверки модов: {ex.Message}";
        }
        finally
        {
            InstallProgress.IsIndeterminate = false;
            InstallProgress.Value = 0;
        }

        var msg = $"Обновление модов сборки «{instance.Name}» завершено!\n\n✅ Обновлено: {updated}\n⏭ Актуальны: {skipped}\n❌ Не найдено: {failed}";
        StatusText.Text = updated > 0
            ? $"Обновлено {updated} мод(а/ов) в сборке «{instance.Name}»."
            : $"Все моды в «{instance.Name}» актуальны.";
        ConfirmDialog.ShowSuccess(this, "Обновление модов", msg);
        LoadLibraryInstances();
    }

    private void ModLoaderTag_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Content is string loaderText)
        {
            foreach (var item in ModLoaderBox.Items)
            {
                if (item is ComboBoxItem cbi &&
                    (string.Equals(cbi.Content?.ToString(), loaderText, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(cbi.Tag?.ToString(), loaderText, StringComparison.OrdinalIgnoreCase)))
                {
                    ModLoaderBox.SelectedItem = cbi;
                    SearchMods_Click(sender, e);
                    break;
                }
            }
        }
    }

    private void ModVersionTag_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Content is string versionText && versionText != "Любая")
        {
            foreach (var item in ModVersionBox.Items)
            {
                if (item is MinecraftVersion ver && string.Equals(ver.Id, versionText, StringComparison.OrdinalIgnoreCase))
                {
                    ModVersionBox.SelectedItem = ver;
                    SearchMods_Click(sender, e);
                    break;
                }
            }
        }
    }

    private async void ShowModDetails_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not UnifiedModItem item) return;
        var type = item.ProjectType;
        var targetInst = ModTargetInstanceBox.SelectedItem as GameInstanceInfo;
        var loader = targetInst != null && type != "modpack" ? targetInst.Loader : (ModLoaderBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "fabric";
        var version = targetInst != null && type != "modpack" ? targetInst.Version : (ModVersionBox.SelectedItem as MinecraftVersion)?.Id;
        if (string.IsNullOrWhiteSpace(version)) { StatusText.Text = "Сначала выберите версию Minecraft."; return; }
        if (type == "mod" && loader is "vanilla" or "Any")
        {
            ConfirmDialog.ShowWarning(this, "Нужен модлоадер", "Для установки модов выберите Fabric, Forge, NeoForge или Quilt.");
            return;
        }

        var detailsButton = sender as Button;
        if (detailsButton != null) detailsButton.IsEnabled = false;
        try
        {
            StatusText.Text = $"Ищу совместимые версии «{item.Title}»…";
            IReadOnlyList<ModVersionEntry> entries;
            if (item.Platform == "CurseForge" && item.RawProject is CurseForgeProject cfProject)
            {
                entries = (await _curseforge.GetCompatibleFilesAsync(cfProject, type, loader, version))
                    .Select(file => new ModVersionEntry(file.Id.ToString(), file.VersionNumber, file.FileName,
                        $"Minecraft {file.GameVersions}  ·  {loader}", file.Published, file.Downloads)).ToArray();
            }
            else if (item.RawProject is ModrinthProject mrProject)
            {
                entries = (await _modrinth.GetCompatibleVersionsAsync(mrProject.ProjectId, type, loader, version))
                    .Select(file => new ModVersionEntry(file.Id, string.IsNullOrWhiteSpace(file.Name) ? file.VersionNumber : $"{file.Name}  ·  {file.VersionNumber}",
                        file.FileName, $"Minecraft {file.GameVersions}  ·  {file.Loaders}", file.Published, file.Downloads)).ToArray();
            }
            else throw new InvalidOperationException("Источник этого проекта не поддерживает просмотр версий.");

            var dialog = new ModProjectDetailsDialog(item, entries) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.SelectedVersion is { } selected)
                await InstallModAsync(item, selected.Id);
            else StatusText.Text = $"Просмотр версий «{item.Title}» закрыт.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Не удалось открыть версии: {ex.Message}";
            ConfirmDialog.ShowError(this, "Версии мода недоступны", ex.Message);
        }
        finally { if (detailsButton != null) detailsButton.IsEnabled = true; }
    }

    private async void InstallMod_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is UnifiedModItem item)
            await InstallModAsync(item, null);
    }

    private async Task InstallModAsync(UnifiedModItem item, string? selectedVersionId)
    {
        var type = item.ProjectType;
        var targetInst = ModTargetInstanceBox.SelectedItem as GameInstanceInfo;
        var loader = targetInst != null && type != "modpack"
            ? targetInst.Loader
            : (ModLoaderBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "fabric";
        var version = targetInst != null && type != "modpack"
            ? targetInst.Version
            : (ModVersionBox.SelectedItem as MinecraftVersion)?.Id;
        if (version is null) { StatusText.Text = "Выберите версию Minecraft."; return; }

        var targetInstanceRoot = targetInst?.FolderPath ?? _activeCustomInstancePath ?? _minecraft.InstancesRoot;

        InstallProgress.IsIndeterminate = true;
        ProgressText.Text = "ЗАГРУЗКА";
        try
        {
            StatusText.Text = $"Загружаю «{item.Title}» из {item.Platform} вместе с зависимостями…";

            string fileName;
            string targetDir;
            IReadOnlyList<string> dependencies = [];

            if (item.Platform == "CurseForge" && item.RawProject is CurseForgeProject cfProject)
            {
                var result = await _curseforge.InstallAsync(cfProject, type, loader, version, targetInstanceRoot,
                    selectedFileId: int.TryParse(selectedVersionId, out var curseFileId) ? curseFileId : null);
                fileName = result.FileName;
                targetDir = result.TargetDirectory;
                dependencies = result.Dependencies;
            }
            else if (item.RawProject is ModrinthProject mrProject)
            {
                var result = await _modrinth.InstallAsync(mrProject, type, loader, version, targetInstanceRoot,
                    versionId: selectedVersionId);
                fileName = result.FileName;
                targetDir = result.TargetDirectory;
                dependencies = result.Dependencies;
            }
            else
            {
                throw new InvalidOperationException("Неизвестный тип проекта.");
            }

            if (type == "mod") GameLoaderBox.SelectedIndex = ModLoaderBox.SelectedIndex;
            StatusText.Text = dependencies.Count > 0
                ? $"Установлено: {fileName}. Автоматически загружено зависимостей: {dependencies.Count}!"
                : $"Установлено в {targetDir}: {fileName}.";

            LoadLibraryInstances();

            var message = $"Файл: {fileName}\nПапка: {targetDir}";
            if (dependencies.Count > 0)
            {
                message += $"\n\nАвтоматически загруженные зависимости:\n• {string.Join("\n• ", dependencies)}";
            }
            ConfirmDialog.ShowSuccess(this, "Загрузка завершена", message);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Загрузка не выполнена: {ex.Message}";
            ConfirmDialog.ShowError(this, "Ошибка загрузки", ex.Message);
        }
        finally
        {
            InstallProgress.IsIndeterminate = false;
            InstallProgress.Value = 0;
            ProgressText.Text = "ГОТОВ";
        }
    }

    // ==========================================
    // УПРАВЛЕНИЕ JAVA RUNTIME (JavaService)
    // ==========================================

    private void LoadJavaRuntimes()
    {
        try
        {
            var javas = _minecraft.Java.DetectInstalledJavas();
            JavaRuntimeBox.ItemsSource = javas;
            JavaRuntimeBox.SelectedIndex = 0;

            if (!string.IsNullOrWhiteSpace(_selectedJavaPath))
            {
                JavaStatusText.Text = $"Пользовательский путь: {_selectedJavaPath}";
            }
        }
        catch { }
    }

    private void JavaRuntimeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || JavaRuntimeBox.SelectedItem is not JavaRuntimeInfo info) return;
        _selectedJavaPath = info.IsAuto ? null : info.Path;
        JavaStatusText.Text = info.IsAuto ? "Автоматический выбор (система подберёт подходящую Java)." : $"Используется: {info.Path}";
        _ = SaveSettingsAsync(_backgroundPath);
    }

    private void BrowseJava_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите javaw.exe",
            Filter = "Исполняемый файл Java|javaw.exe;java.exe|Все файлы (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            _selectedJavaPath = dialog.FileName;
            var ver = JavaService.ProbeJavaVersion(_selectedJavaPath);
            JavaStatusText.Text = $"Выбрана вручную: {_selectedJavaPath} (Java {ver})";
            _ = SaveSettingsAsync(_backgroundPath);
        }
    }

    // ==========================================
    // СОХРАНЁННЫЕ АККАУНТЫ (AccountManager)
    // ==========================================

    private void SidebarProfile_Click(object sender, RoutedEventArgs e) => NavigateTo(3);

    private void SavedAccountItem_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SavedAccount account && !account.IsActive)
        {
            ApplyActiveAccount(account);
            StatusText.Text = $"Активный профиль изменён на: {account.DisplayName}.";
        }
    }

    private void SavedAccountCard_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && (sender as FrameworkElement)?.DataContext is SavedAccount account && !account.IsActive)
        {
            ApplyActiveAccount(account);
            StatusText.Text = $"Активный профиль изменён на: {account.DisplayName}.";
        }
    }

    private void SidebarAccountBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _suppressAccountSync) return;
        if (SidebarAccountBox.SelectedItem is SavedAccount account)
        {
            ApplyActiveAccount(account);
            StatusText.Text = $"Активный профиль изменён на: {account.DisplayName}.";
        }
    }

    private void SelectSavedAccount_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SavedAccount account) return;
        ApplyActiveAccount(account);
        StatusText.Text = $"Активный профиль изменён на: {account.DisplayName}.";
    }

    private void RemoveSavedAccount_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SavedAccount account) return;
        _accountManager.RemoveAccount(account.Id);
        LoadSavedAccounts();
        StatusText.Text = $"Аккаунт {account.DisplayName} удалён.";
    }

    private void ApplyActiveAccount(SavedAccount account)
    {
        _suppressAccountSync = true;
        _cloud.RestoreSession(null, null);
        try
        {
            _accountManager.SetActiveAccount(account.Id);
            SidebarProfile.Text = $"{account.DisplayName} • {account.Type.ToUpperInvariant()}";
            if (SidebarProfileSubtext is not null)
            {
                SidebarProfileSubtext.Text = account.Type.ToLowerInvariant() switch
                {
                    "ely" => "Скины Ely.by + Authlib",
                    "ks" => "Скины KS Cloud",
                    "microsoft" => "Лицензия Mojang",
                    _ => "Локальная сессия"
                };
            }

            if (account.Type is "offline" or "ks")
            {
                OfflineNameBox.Text = account.Username;
                _activeMicrosoftSession = null;
                _activeElySession = null;
                if (account.Type.Equals("ks", StringComparison.OrdinalIgnoreCase))
                    _cloud.RestoreSession(account.AccessToken, account.Username);
            }
            else if (account.Type == "ely" && !string.IsNullOrWhiteSpace(account.AccessToken))
            {
                _activeElySession = new MSession(account.Username, account.Uuid ?? "", account.AccessToken) { UserType = "ely" };
                _activeMicrosoftSession = null;
                OfflineNameBox.Text = account.Username;
            }
            else if (account.Type == "microsoft" && !string.IsNullOrWhiteSpace(account.AccessToken))
            {
                _activeMicrosoftSession = new MSession(account.Username, account.Uuid ?? "", account.AccessToken);
                _activeElySession = null;
                OfflineNameBox.Text = account.Username;
            }

            if (account.Type.Equals("ks", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(account.AccessToken))
            {
                CloudStatusText.Text = $"KS System подключена: {account.Username}.ks.";
                CloudLogoutButton.IsEnabled = true;
            }

            var accounts = _accountManager.GetAccounts();
            SavedAccountsList.ItemsSource = null;
            SavedAccountsList.ItemsSource = accounts;

            if (SidebarAccountBox is not null)
            {
                SidebarAccountBox.ItemsSource = null;
                SidebarAccountBox.ItemsSource = accounts;
                SidebarAccountBox.SelectedItem = accounts.FirstOrDefault(x => x.Id.Equals(account.Id, StringComparison.OrdinalIgnoreCase));
            }
        }
        finally
        {
            _suppressAccountSync = false;
        }
        RefreshCosmeticsPreview();
    }

    private void LoadSavedAccounts()
    {
        try
        {
            var accounts = _accountManager.GetAccounts();
            var active = _accountManager.GetActiveAccount();

            if (active is not null)
            {
                ApplyActiveAccount(active);
            }
            else
            {
                _suppressAccountSync = true;
                try
                {
                    SavedAccountsList.ItemsSource = null;
                    SavedAccountsList.ItemsSource = accounts;
                    if (SidebarAccountBox is not null)
                    {
                        SidebarAccountBox.ItemsSource = null;
                        SidebarAccountBox.ItemsSource = accounts;
                    }
                }
                finally
                {
                    _suppressAccountSync = false;
                }
            }
        }
        catch { }
    }

    // ==========================================
    // ФОН И АДАПТИВНЫЕ ЦВЕТА
    // ==========================================

    private async void ChooseBackground_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Фон KS Launcher",
            Filter = "Изображения и видео|*.png;*.jpg;*.jpeg;*.bmp;*.mp4|Изображения|*.png;*.jpg;*.jpeg;*.bmp|Видео MP4|*.mp4",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            ApplyBackground(dialog.FileName);
            await SaveSettingsAsync(dialog.FileName);
        }
        catch (Exception ex) { BackgroundStatusText.Text = $"Не удалось установить фон: {ex.Message}"; }
    }

    private void ApplyBackground(string path)
    {
        _backgroundPath = path;
        var ext = Path.GetExtension(path);

        if (ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            VideoBackground.Source = new Uri(path);
            VideoBackground.Visibility = Visibility.Visible;
            VideoBackground.Play();

            var companion = Path.ChangeExtension(path, ".jpg");
            if (!File.Exists(companion)) companion = Path.ChangeExtension(path, ".png");

            if (File.Exists(companion))
            {
                var bitmap = LoadBitmapSafely(companion);
                if (bitmap != null)
                {
                    ImageBackground.Source = bitmap;
                    ImageBackground.Visibility = Visibility.Visible;
                    AdaptThemeColorsFromImage(bitmap);
                }
            }
            else
            {
                ImageBackground.Source = null;
                ImageBackground.Visibility = Visibility.Collapsed;
                _ = AdaptThemeColorsFromVideoAsync(path);
            }
            BackgroundStatusText.Text = $"{Path.GetFileName(path)} (Видео + адаптированные цвета)";
        }
        else
        {
            VideoBackground.Stop();
            VideoBackground.Source = null;
            VideoBackground.Visibility = Visibility.Collapsed;

            var bitmap = LoadBitmapSafely(path);
            if (bitmap != null)
            {
                ImageBackground.Source = bitmap;
                ImageBackground.Visibility = Visibility.Visible;
                AdaptThemeColorsFromImage(bitmap);
            }
            BackgroundStatusText.Text = $"{Path.GetFileName(path)} (Цвета темы адаптированы)";
        }
    }

    private static BitmapImage? LoadBitmapSafely(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path);
            image.EndInit();
            return image;
        }
        catch { return null; }
    }

    private void AdaptThemeColorsFromImage(BitmapSource bitmap)
    {
        try
        {
            var formatted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            int width = formatted.PixelWidth;
            int height = formatted.PixelHeight;
            if (width <= 0 || height <= 0) return;

            // Сэмплируем до ~10 000 точек равномерно по изображению
            int stepX = Math.Max(1, width / 100);
            int stepY = Math.Max(1, height / 100);
            var stride = width * 4;
            var pixels = new byte[stride * height];
            formatted.CopyPixels(pixels, stride, 0);

            // 16 секторов цветового круга по 22.5 градуса
            const int numBins = 16;
            var binScores = new double[numBins];
            var binSumH = new double[numBins];
            var binSumS = new double[numBins];
            var binSumV = new double[numBins];

            for (int y = 0; y < height; y += stepY)
            {
                for (int x = 0; x < width; x += stepX)
                {
                    int index = (y * stride) + (x * 4);
                    byte b = pixels[index];
                    byte g = pixels[index + 1];
                    byte r = pixels[index + 2];
                    var (h, s, v) = ColorToHsv(Color.FromRgb(r, g, b));

                    // Отсекаем слишком тёмные, выцветшие и блеклые серые пиксели
                    if (v < 0.18 || (v > 0.95 && s < 0.12) || s < 0.20)
                        continue;

                    // Вес насыщенности и яркости
                    double weight = Math.Pow(s, 1.4) * Math.Sin(Math.PI * Math.Clamp(v, 0.15, 0.95));
                    int bin = (int)Math.Floor(h / 22.5) % numBins;
                    if (bin < 0) bin += numBins;

                    binScores[bin] += weight;
                    binSumH[bin] += h * weight;
                    binSumS[bin] += s * weight;
                    binSumV[bin] += v * weight;
                }
            }

            // Находим главный преобладающий цвет 1 (если кадр почти серый/тёмный — считаем средний оттенок всех нечёрных пикселей)
            int bestBin1 = -1;
            double maxScore1 = -1;
            for (int i = 0; i < numBins; i++)
            {
                if (binScores[i] > maxScore1)
                {
                    maxScore1 = binScores[i];
                    bestBin1 = i;
                }
            }

            double avgH1, avgS1, avgV1;
            if (bestBin1 < 0 || maxScore1 <= 0)
            {
                double sumR = 0, sumG = 0, sumB = 0;
                int cnt = 0;
                for (int y = 0; y < height; y += stepY)
                for (int x = 0; x < width; x += stepX)
                {
                    int index = (y * stride) + (x * 4);
                    byte b = pixels[index], g = pixels[index + 1], r = pixels[index + 2];
                    if (r + g + b < 24) continue;
                    sumR += r; sumG += g; sumB += b; cnt++;
                }
                if (cnt == 0) return;
                var avgCol = Color.FromRgb((byte)(sumR / cnt), (byte)(sumG / cnt), (byte)(sumB / cnt));
                var (fh, fs, fv) = ColorToHsv(avgCol);
                avgH1 = fh;
                avgS1 = Math.Max(fs, 0.45);
                avgV1 = Math.Clamp(Math.Max(fv, 0.72), 0.72, 0.96);
                bestBin1 = 0;
                maxScore1 = 0;
            }
            else
            {
                avgH1 = binSumH[bestBin1] / binScores[bestBin1];
                avgS1 = Math.Clamp((binSumS[bestBin1] / binScores[bestBin1]) * 1.15, 0.70, 0.98);
                avgV1 = Math.Clamp((binSumV[bestBin1] / binScores[bestBin1]) * 1.15, 0.75, 0.98);
            }
            Color primaryColor = HsvToColor(avgH1, avgS1, avgV1);

            // Находим второй выразительный цвет 2 (на расстоянии не менее 35 градусов)
            int bestBin2 = -1;
            double maxScore2 = -1;
            for (int i = 0; i < numBins; i++)
            {
                double binCenterH = (i + 0.5) * 22.5;
                double dist = AngularDistance(binCenterH, avgH1);
                if (dist >= 35.0 && binScores[i] > maxScore2)
                {
                    maxScore2 = binScores[i];
                    bestBin2 = i;
                }
            }

            Color secondaryColor;
            if (bestBin2 >= 0 && maxScore2 > maxScore1 * 0.12)
            {
                double avgH2 = binSumH[bestBin2] / binScores[bestBin2];
                double avgS2 = Math.Clamp((binSumS[bestBin2] / binScores[bestBin2]) * 1.15, 0.70, 0.98);
                double avgV2 = Math.Clamp((binSumV[bestBin2] / binScores[bestBin2]) * 1.15, 0.75, 0.98);
                secondaryColor = HsvToColor(avgH2, avgS2, avgV2);
            }
            else
            {
                secondaryColor = HsvToColor((avgH1 + 45.0) % 360, avgS1, avgV1);
            }

            _accentColor = ToHex(primaryColor);
            _secondaryAccentColor = ToHex(secondaryColor);
            _pendingAccentColor = _accentColor;
            _pendingSecondaryAccentColor = _secondaryAccentColor;
            _gradientAccent = true;
            _pendingGradientAccent = true;
            if (GradientAccentBox != null) GradientAccentBox.IsChecked = true;
            UpdateColorWheelLayout();
            ApplyAccentTheme();
            UpdatePendingColorPreview();
            _ = SaveSettingsAsync(_backgroundPath);
        }
        catch { }
    }

    private static double AngularDistance(double h1, double h2)
    {
        var d = Math.Abs(h1 - h2) % 360;
        return d > 180 ? 360 - d : d;
    }

    private async void ClearBackground_Click(object sender, RoutedEventArgs e)
    {
        VideoBackground.Stop();
        VideoBackground.Source = null;
        VideoBackground.Visibility = Visibility.Collapsed;
        ImageBackground.Source = null;
        ImageBackground.Visibility = Visibility.Collapsed;
        BackgroundStatusText.Text = "Используется стандартный фон";
        await SaveSettingsAsync(null);
    }

    private void VideoBackground_MediaEnded(object sender, RoutedEventArgs e)
    {
        VideoBackground.Position = TimeSpan.Zero;
        VideoBackground.Play();
    }

    // ==========================================
    // АВТОРИЗАЦИЯ
    // ==========================================

    private async void SaveOffline_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var username = OfflineNameBox.Text.Trim();
            var profile = await _profiles.SaveAsync(username);
            var saved = new SavedAccount(
                Id: $"offline_{username}",
                Username: username,
                Type: "offline",
                Uuid: profile.Uuid,
                IsActive: true
            );
            _accountManager.SaveAccount(saved);
            ApplyActiveAccount(saved);
            StatusText.Text = $"Сохранён локальный профиль {username}.offline (UUID {profile.Uuid}).";
        }
        catch (Exception ex) { ConfirmDialog.ShowWarning(this, "Некорректный ник", ex.Message); }
    }

    private async void UploadOfflineSkin_Click(object sender, RoutedEventArgs e)
    {
        var active = _accountManager.GetActiveAccount();
        if (active is not null && active.Type is not ("offline" or "ks"))
        {
            CosmeticsPreviewStatus.Text = "Сначала выберите офлайн-профиль. Скин Microsoft или Ely.by настраивается в соответствующей системе.";
            return;
        }

        var username = OfflineNameBox.Text.Trim();
        if (!Regex.IsMatch(username, "^[A-Za-z0-9_]{3,16}$"))
        {
            CosmeticsPreviewStatus.Text = "Сначала укажите ник из 3–16 латинских букв, цифр или знаков _.";
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Выберите PNG-скин Minecraft",
            Filter = "PNG-скин (*.png)|*.png",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var file = new FileInfo(dialog.FileName);
            if (file.Length is < 24 or > 4 * 1024 * 1024)
                throw new InvalidOperationException("PNG должен быть размером от 24 байт до 4 МБ.");

            var bytes = await File.ReadAllBytesAsync(dialog.FileName);
            if (bytes[0] != 137 || bytes[1] != 80 || bytes[2] != 78 || bytes[3] != 71 ||
                bytes[4] != 13 || bytes[5] != 10 || bytes[6] != 26 || bytes[7] != 10)
                throw new InvalidOperationException("Файл не является PNG.");

            using var stream = new MemoryStream(bytes, writable: false);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var validSize = (frame.PixelWidth == 64 && frame.PixelHeight == 64) ||
                            (frame.PixelWidth == 64 && frame.PixelHeight == 32) ||
                            (frame.PixelWidth == 128 && frame.PixelHeight == 128);
            if (!validSize)
                throw new InvalidOperationException($"Размер {frame.PixelWidth}×{frame.PixelHeight} не подходит. Нужен скин 64×64, 64×32 или 128×128.");

            var profile = await _profiles.SaveAsync(username);
            LocalSkinServer.SaveLocalCosmetic(username, "skin", bytes);
            if (active is null || active.Type.Equals("offline", StringComparison.OrdinalIgnoreCase))
            {
                var saved = new SavedAccount(
                    Id: $"offline_{username}",
                    Username: username,
                    Type: "offline",
                    Uuid: profile.Uuid,
                    IsActive: true);
                _accountManager.SaveAccount(saved);
                ApplyActiveAccount(saved);
            }

            _skinServer.EnsureStarted(CloudUrlBox.Text);
            RefreshCosmeticsPreview();
            CosmeticsPreviewStatus.Text = $"Скин загружен для офлайн-профиля {username}. Клиент подключает его локально; на сервере показ скинов другим игрокам зависит от их или серверной системы скинов.";
            StatusText.Text = $"PNG-скин применён к профилю {username}.";
        }
        catch (Exception ex)
        {
            CosmeticsPreviewStatus.Text = ex.Message;
        }
    }

    private void OpenElySkinSite_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://ely.by/skins/add?lang=ru") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ElyStatusText.Text = $"Не удалось открыть Ely.by: {ex.Message}";
        }
    }

    private async void MicrosoftLogin_Click(object sender, RoutedEventArgs e)
    {
        MicrosoftLoginButton.IsEnabled = false;
        MicrosoftLoginButton.Content = "Ожидание входа…";
        try
        {
            _activeMicrosoftSession = await _microsoft.SignInAsync();
            var saved = new SavedAccount(
                Id: $"ms_{_activeMicrosoftSession.UUID}",
                Username: _activeMicrosoftSession.Username ?? "Player",
                Type: "microsoft",
                Uuid: _activeMicrosoftSession.UUID,
                AccessToken: _activeMicrosoftSession.AccessToken,
                IsActive: true
            );
            _accountManager.SaveAccount(saved);
            ApplyActiveAccount(saved);
            MicrosoftLoginButton.Content = "Подключено: " + _activeMicrosoftSession.Username;
            StatusText.Text = $"Официальный вход выполнен: {_activeMicrosoftSession.Username}.";
        }
        catch (Exception ex)
        {
            MicrosoftLoginButton.Content = "Войти через Microsoft";
            StatusText.Text = "Вход Microsoft не завершён.";
            ConfirmDialog.ShowError(this, "Вход Microsoft", ex.Message);
        }
        finally { MicrosoftLoginButton.IsEnabled = true; }
    }

    private async void ElyLogin_Click(object sender, RoutedEventArgs e)
    {
        ElyLoginButton.IsEnabled = false;
        ElyStatusText.Text = "Открываю безопасный вход Ely.by…";
        try
        {
            var workerUrl = ElyWorkerUrlBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(workerUrl))
                workerUrl = _elyWorkerUrl;

            var account = await _ely.SignInAsync(workerUrl);
            var saved = new SavedAccount(
                Id: $"ely_{(!string.IsNullOrWhiteSpace(account.Uuid) ? account.Uuid : account.Username.ToLowerInvariant())}",
                Username: account.Username,
                Type: "ely",
                Uuid: account.Uuid,
                AccessToken: account.AccessToken,
                ExpiresAt: account.ExpiresAt,
                IsActive: true
            );
            _accountManager.SaveAccount(saved);
            ApplyActiveAccount(saved);

            ElyStatusText.Text = $"Подключено: {account.Username}.ely! Можно добавить ещё аккаунты.";
            ElyLoginButton.Content = "➕  Добавить ещё аккаунт Ely.by";
            StatusText.Text = $"Вход Ely.by выполнен: {account.Username}.ely.";
        }
        catch (Exception ex)
        {
            ElyStatusText.Text = $"Ошибка входа Ely.by: {ex.Message}";
            ConfirmDialog.ShowWarning(this, "Вход Ely.by", ex.Message);
        }
        finally { ElyLoginButton.IsEnabled = true; }
    }

    private async void SaveElyWorkerUrl_Click(object sender, RoutedEventArgs e)
    {
        var url = ElyWorkerUrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            ElyStatusText.Text = "Укажите URL воркера Ely.by.";
            return;
        }
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            ElyStatusText.Text = "URL должен начинаться с https://";
            return;
        }
        if (!url.EndsWith("/")) url += "/";
        _elyWorkerUrl = url;
        ElyWorkerUrlBox.Text = url;
        CloudUrlBox.Text = url.TrimEnd('/');
        await SaveSettingsAsync(_backgroundPath);
        ElyStatusText.Text = $"Worker URL сохранён: {url}";
    }

    private async void CloudLogin_Click(object sender, RoutedEventArgs e) => await RunCloudAuthAsync(register: false);
    private async void CloudRegister_Click(object sender, RoutedEventArgs e) => await RunCloudAuthAsync(register: true);
    private async Task RunCloudAuthAsync(bool register)
    {
        CloudStatusText.Text = register ? "Создаю аккаунт KS System…" : "Выполняю вход…";
        try
        {
            var email = CloudEmailBox.Text.Trim();
            var password = CloudPasswordBox.Password;
            var username = register ? await _cloud.RegisterAsync(CloudUrlBox.Text, email, CloudUsernameBox.Text.Trim(), password) : await _cloud.LoginAsync(CloudUrlBox.Text, email, password);
            var syncMessage = "";
            try
            {
                var count = await _cloud.SyncLocalCosmeticsAsync(CloudUrlBox.Text);
                syncMessage = count > 0 ? $" Загружено файлов косметики: {count}." : " В аккаунте пока нет косметики.";
            }
            catch (Exception ex)
            {
                syncMessage = $" Аккаунт подключён, но косметику загрузить не удалось: {ex.Message}";
            }
            CloudStatusText.Text = $"KS System подключена: {username}.ks.{syncMessage}";
            CloudLogoutButton.IsEnabled = true;

            var saved = new SavedAccount(
                Id: $"ks_{username}",
                Username: username,
                Type: "ks",
                AccessToken: _cloud.AccessToken,
                IsActive: true
            );
            _accountManager.SaveAccount(saved);
            ApplyActiveAccount(saved);
            RefreshCosmeticsPreview();
            StatusText.Text = $"Вход в KS System выполнен: {username}.ks";
        }
        catch (Exception ex) { CloudStatusText.Text = ex.Message; }
    }

    private async void CloudLogout_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _cloud.LogoutAsync(CloudUrlBox.Text);
            var active = _accountManager.GetActiveAccount();
            if (active?.Type.Equals("ks", StringComparison.OrdinalIgnoreCase) == true)
                _accountManager.SaveAccount(active with { AccessToken = null });
            CloudStatusText.Text = "Сессия KS System завершена.";
            CloudLogoutButton.IsEnabled = false;
        }
        catch (Exception ex) { CloudStatusText.Text = ex.Message; }
    }

    private async void UploadSkin_Click(object sender, RoutedEventArgs e) => await UploadCloudAssetAsync("skin");
    private async void UploadCape_Click(object sender, RoutedEventArgs e) => await UploadCloudAssetAsync("cape");
    private async void RefreshCosmetics_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var count = await _cloud.SyncLocalCosmeticsAsync(CloudUrlBox.Text);
            RefreshCosmeticsPreview();
            CosmeticsPreviewStatus.Text = count > 0
                ? $"Скины обновлены из KS System. Получено файлов: {count}."
                : "В аккаунте KS System пока нет загруженных скинов или плащей.";
        }
        catch (Exception ex)
        {
            CosmeticsPreviewStatus.Text = $"Не удалось обновить косметику: {ex.Message}";
        }
    }

    private void RefreshCosmeticsPreview()
    {
        if (SkinPreviewImage == null || CapePreviewImage == null) return;
        var active = _accountManager.GetActiveAccount();
        var username = !string.IsNullOrWhiteSpace(active?.Username) ? active.Username : OfflineNameBox?.Text?.Trim();
        SkinPreviewImage.Source = LoadCosmeticPreview(username, "skin");
        CapePreviewImage.Source = LoadCosmeticPreview(username, "cape");
        if (active?.Type.Equals("microsoft", StringComparison.OrdinalIgnoreCase) == true)
            CosmeticsPreviewStatus.Text = "Microsoft отображает скин, установленный в официальном профиле Minecraft. Косметика KS System доступна для профилей KS/Offline.";
        else if (string.IsNullOrWhiteSpace(username))
            CosmeticsPreviewStatus.Text = "Выберите профиль, чтобы посмотреть его локальную косметику.";
        else if (SkinPreviewImage.Source == null && CapePreviewImage.Source == null)
            CosmeticsPreviewStatus.Text = $"Для профиля {username} локальные скин и плащ пока не найдены.";
        else
            CosmeticsPreviewStatus.Text = $"Локальная косметика профиля {username}. Для её применения в игре запускайте этот профиль KS/Offline.";
    }

    private static BitmapImage? LoadCosmeticPreview(string? username, string kind)
    {
        var path = string.IsNullOrWhiteSpace(username) ? null : LocalSkinServer.GetLocalCosmeticPath(username, kind);
        if (path == null) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch { return null; }
    }

    private async Task UploadCloudAssetAsync(string kind)
    {
        var dialog = new OpenFileDialog { Title = kind == "skin" ? "Выберите PNG скин" : "Выберите PNG плащ", Filter = "PNG (*.png)|*.png", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            await _cloud.UploadPngAsync(CloudUrlBox.Text, kind, dialog.FileName);
            CloudStatusText.Text = $"{(kind == "skin" ? "Скин" : "Плащ")} загружен в KS System.";
            RefreshCosmeticsPreview();
        }
        catch (Exception ex) { CloudStatusText.Text = ex.Message; }
    }

    // ==========================================
    // НАВИГАЦИЯ И ОФОРМЛЕНИЕ
    // ==========================================

    private bool _suppressProfileClear;
    private bool _suppressHomeInstanceSync;

    private void RefreshHomeInstanceSelector(string? preferFolderPath = null, IReadOnlyList<GameInstanceInfo>? instances = null)
    {
        if (HomeInstanceBox is null) return;
        instances ??= _minecraft.Instances.GetInstances();

        var targets = new List<HomeLaunchTarget>
        {
            new("Обычная версия", null)
        };
        foreach (var inst in instances)
        {
            targets.Add(new($"📦 {inst.Name}", inst));
        }

        _suppressHomeInstanceSync = true;
        try
        {
            HomeInstanceBox.ItemsSource = targets;
            var match = !string.IsNullOrWhiteSpace(preferFolderPath)
                ? targets.FirstOrDefault(t => t.Instance != null && t.Instance.FolderPath.Equals(preferFolderPath, StringComparison.OrdinalIgnoreCase))
                : null;

            if (match != null)
            {
                HomeInstanceBox.SelectedItem = match;
                ApplyHomeInstanceSelection(match.Instance, saveSelection: false);
            }
            else
            {
                HomeInstanceBox.SelectedIndex = 0;
                if (!string.IsNullOrWhiteSpace(_activeCustomInstancePath))
                {
                    _activeCustomInstancePath = null;
                    _lastInstancePath = null;
                }
                UpdateProfileSummary();
            }
        }
        finally
        {
            _suppressHomeInstanceSync = false;
        }
    }

    private void ApplyHomeInstanceSelection(GameInstanceInfo? instance, bool saveSelection)
    {
        _suppressProfileClear = true;
        _suppressHomeInstanceSync = true;
        try
        {
            if (instance != null && Directory.Exists(instance.FolderPath))
            {
                _activeCustomInstancePath = instance.FolderPath;
                _lastInstancePath = instance.FolderPath;

                if (HomeInstanceBox?.ItemsSource is IEnumerable<HomeLaunchTarget> targets)
                {
                    var match = targets.FirstOrDefault(t => t.Instance != null && t.Instance.FolderPath.Equals(instance.FolderPath, StringComparison.OrdinalIgnoreCase));
                    if (match != null) HomeInstanceBox.SelectedItem = match;
                }

                foreach (MinecraftVersion v in VersionBox.Items)
                {
                    if (v.Id.Equals(instance.Version, StringComparison.OrdinalIgnoreCase))
                    {
                        VersionBox.SelectedItem = v;
                        break;
                    }
                }

                for (int i = 0; i < GameLoaderBox.Items.Count; i++)
                {
                    if (string.Equals((GameLoaderBox.Items[i] as ComboBoxItem)?.Tag?.ToString(), instance.Loader, StringComparison.OrdinalIgnoreCase))
                    {
                        GameLoaderBox.SelectedIndex = i;
                        break;
                    }
                }
            }
            else
            {
                _activeCustomInstancePath = null;
                _lastInstancePath = null;
                if (HomeInstanceBox != null && HomeInstanceBox.Items.Count > 0)
                    HomeInstanceBox.SelectedIndex = 0;
            }
        }
        finally
        {
            _suppressHomeInstanceSync = false;
            _suppressProfileClear = false;
        }

        UpdateProfileSummary(instance);
        if (saveSelection)
            _ = SaveSettingsAsync(_backgroundPath);
    }

    private void HomeInstanceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _suppressHomeInstanceSync) return;
        var selected = HomeInstanceBox.SelectedItem as HomeLaunchTarget;
        ApplyHomeInstanceSelection(selected?.Instance, saveSelection: true);
    }

    private void GameLoaderBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady) return;
        if (!_suppressProfileClear)
        {
            _activeCustomInstancePath = null;
            _lastInstancePath = null;
            if (HomeInstanceBox != null && HomeInstanceBox.Items.Count > 0)
            {
                _suppressHomeInstanceSync = true;
                HomeInstanceBox.SelectedIndex = 0;
                _suppressHomeInstanceSync = false;
            }
            _ = SaveSettingsAsync(_backgroundPath);
        }
        if (ModLoaderBox is not null && GameLoaderBox.SelectedIndex >= 0 && GameLoaderBox.SelectedIndex < ModLoaderBox.Items.Count)
            ModLoaderBox.SelectedIndex = GameLoaderBox.SelectedIndex;
        UpdateProfileSummary();
    }

    private void ModLoaderBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_uiReady)
            UpdateFilterTiles(ModLoaderButtons, (ModLoaderBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "fabric");
        if (!_uiReady || _suppressProfileClear) return;
        // Меняем ядро на главной только если выбрана «Обычная версия», чтобы не сбрасывать активную сборку
        if (_activeCustomInstancePath == null &&
            GameLoaderBox is not null &&
            ModLoaderBox.SelectedIndex >= 0 &&
            ModLoaderBox.SelectedIndex < GameLoaderBox.Items.Count)
        {
            GameLoaderBox.SelectedIndex = ModLoaderBox.SelectedIndex;
        }
        ScheduleModSearch();
    }

    private void GameProfile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady) return;
        if (!_suppressProfileClear)
        {
            _activeCustomInstancePath = null;
            _lastInstancePath = null;
            if (HomeInstanceBox != null && HomeInstanceBox.Items.Count > 0)
            {
                _suppressHomeInstanceSync = true;
                HomeInstanceBox.SelectedIndex = 0;
                _suppressHomeInstanceSync = false;
            }
            _ = SaveSettingsAsync(_backgroundPath);
        }
        UpdateProfileSummary();
    }

    private void UpdateProfileSummary(GameInstanceInfo? explicitInstance = null)
    {
        if (ProfileSummaryText is null) return;
        var version = (VersionBox.SelectedItem as MinecraftVersion)?.Id ?? "Minecraft";
        var loader = (GameLoaderBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Vanilla";

        var activeInst = explicitInstance;
        if (activeInst == null && !string.IsNullOrWhiteSpace(_activeCustomInstancePath))
        {
            activeInst = (HomeInstanceBox?.SelectedItem as HomeLaunchTarget)?.Instance;
            if (activeInst == null || !activeInst.FolderPath.Equals(_activeCustomInstancePath, StringComparison.OrdinalIgnoreCase))
            {
                activeInst = _minecraft.Instances.GetInstances()
                    .FirstOrDefault(i => i.FolderPath.Equals(_activeCustomInstancePath, StringComparison.OrdinalIgnoreCase));
            }
        }

        if (activeInst != null)
        {
            ProfileSummaryText.Text = $"📦 {activeInst.Name}";
            if (ProfileSummarySubtext != null)
                ProfileSummarySubtext.Text = LocalizationService.T(_gameLanguage,
                    $"Сборка из Библиотеки · {activeInst.Loader} · {activeInst.Version} · {activeInst.ModsCount} мод.",
                    $"Library build · {activeInst.Loader} · {activeInst.Version} · {activeInst.ModsCount} mods");
            if (PlayButton != null)
            {
                PlayButton.Content = LocalizationService.T(_gameLanguage, "▶   ИГРАТЬ", "▶   PLAY");
                PlayButton.ToolTip = LocalizationService.T(_gameLanguage,
                    $"Запустить сборку «{activeInst.Name}» ({activeInst.Loader} · {activeInst.Version})",
                    $"Launch build «{activeInst.Name}» ({activeInst.Loader} · {activeInst.Version})");
            }
        }
        else
        {
            ProfileSummaryText.Text = LocalizationService.T(_gameLanguage,
                $"Обычная версия · {loader} {version}",
                $"Standard version · {loader} {version}");
            if (ProfileSummarySubtext != null)
                ProfileSummarySubtext.Text = LocalizationService.T(_gameLanguage,
                    "Чистый запуск · каталог релизов Mojang",
                    "Clean launch · Mojang releases catalog");
            if (PlayButton != null)
            {
                PlayButton.Content = LocalizationService.T(_gameLanguage, "▶   УСТАНОВИТЬ И ИГРАТЬ", "▶   INSTALL AND PLAY");
                PlayButton.ToolTip = LocalizationService.T(_gameLanguage,
                    $"Установить и запустить обычную версию {version} ({loader})",
                    $"Install and launch standard version {version} ({loader})");
            }
        }
    }

    private async void VersionFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _suppressVersionReload) return;
        await LoadVersionsAsync();
        await SaveSettingsAsync(_backgroundPath);
    }

    private void Library_Click(object sender, RoutedEventArgs e) => NavigateTo(1);
    private void Mods_Click(object sender, RoutedEventArgs e) => NavigateTo(2);
    private void Accounts_Click(object sender, RoutedEventArgs e) => NavigateTo(3);
    private void Settings_Click(object sender, RoutedEventArgs e) => NavigateTo(4);
    private void Friends_Click(object sender, RoutedEventArgs e) => NavigateTo(5);
    private void Servers_Click(object sender, RoutedEventArgs e) => NavigateTo(6);
    private void GoHome_Click(object sender, RoutedEventArgs e) => NavigateTo(0);
    private void PortalNavigate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && int.TryParse(button.Tag?.ToString(), out var index) && index is >= 1 and <= 6)
            NavigateTo(index);
    }
    private void NavigateTo(int index) => MainTabs.SelectedIndex = index;

    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, MainTabs) || MainTabs.SelectedItem is not TabItem item) return;
        UpdatePageTitle();
        if (PortalMapBackButton is not null)
            PortalMapBackButton.Visibility = MainTabs.SelectedIndex == 0 ? Visibility.Collapsed : Visibility.Visible;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            LocalizationService.ApplyVisualOnly(this, _gameLanguage);
        }), System.Windows.Threading.DispatcherPriority.Loaded);
        if (MainTabs.SelectedIndex == 1) LoadLibraryInstances();
        if (MainTabs.SelectedIndex == 2)
        {
            RefreshModTargetInstances();
            if (ModsList.ItemsSource is null) SearchMods_Click(sender, e);
        }
        if (MainTabs.SelectedIndex == 3) LoadSavedAccounts();
        if (MainTabs.SelectedIndex == 5)
        {
            RefreshFriendsUi();
            _friends.TriggerCloudSync();
        }
        if (MainTabs.SelectedIndex == 6) RefreshLocalServersUi();
    }

    private void Window_DragMove(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { ToggleMaximize(); return; }
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void RamSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        UpdateRamLabels((int)e.NewValue);
    }

    private void UpdateRamLabels(int gb)
    {
        if (RamLabel is not null)
            RamLabel.Text = LocalizationService.T(_gameLanguage, $"{gb} ГБ", $"{gb} GB");
        if (RamWarningText is null) return;
        bool high = gb > JvmTuning.RecommendedHeapMb / 1024;
        RamWarningText.Text = high
            ? LocalizationService.T(_gameLanguage, "Высокое значение: Windows может замедлиться", "High allocation: Windows may slow down")
            : LocalizationService.T(_gameLanguage, "Рекомендуется оставить память системе", "Recommended headroom left for Windows");
        RamWarningText.Foreground = high
            ? System.Windows.Media.Brushes.Orange
            : (System.Windows.Media.Brush)FindResource("Muted");
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void GradientAccent_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        _pendingGradientAccent = GradientAccentBox.IsChecked == true;
        UpdateColorWheelLayout();
        UpdatePendingColorPreview();
    }

    private async void BackgroundDim_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady || _suppressSettingsWrites || BackgroundScrim is null) return;
        _backgroundDim = e.NewValue;
        BackgroundScrim.Opacity = _backgroundDim;
        if (BackgroundDimValueLabel != null) BackgroundDimValueLabel.Text = $"{(int)(_backgroundDim * 100)}%";
        await SaveSettingsAsync(_backgroundPath);
    }

    private async void PanelOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady || _suppressSettingsWrites) return;
        _panelOpacity = e.NewValue;
        if (PanelOpacityValueLabel != null) PanelOpacityValueLabel.Text = $"{(int)(_panelOpacity * 100)}%";
        ApplyAccentTheme();
        await SaveSettingsAsync(_backgroundPath);
    }

    private async void BrowseGameDirectory_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Выберите папку для Minecraft (версии, моды, миры)",
            InitialDirectory = Directory.Exists(_minecraft.InstancesRoot) ? _minecraft.InstancesRoot : "C:\\"
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _gameDirectory = dialog.FolderName;
            _minecraft.SetInstancesRoot(_gameDirectory);
            if (GameDirectoryBox != null) GameDirectoryBox.Text = _gameDirectory;
            if (GameDirectoryStatusText != null) GameDirectoryStatusText.Text = $"Игровая папка изменена на: {_gameDirectory}";
            LoadLibraryInstances();
            await SaveSettingsAsync(_backgroundPath);
            ConfirmDialog.ShowSuccess(this, "Папка игры сохранена", $"Все файлы игры, сборки и моды теперь сохраняются в:\n{_gameDirectory}");
        }
    }

    private void OpenGameDirectory_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = _minecraft.InstancesRoot;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowError(this, "Не удалось открыть папку", ex.Message);
        }
    }

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid riid,
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ShellSize
    {
        public int cx;
        public int cy;
    }

    [System.Runtime.InteropServices.ComImport]
    [System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    [System.Runtime.InteropServices.Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    private interface IShellItemImageFactory
    {
        [System.Runtime.InteropServices.PreserveSig]
        int GetImage(ShellSize size, int flags, out IntPtr phbm);
    }

    public static BitmapSource? ExtractShellThumbnail(string filePath, int width = 320, int height = 180)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return null;
        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            var iid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
            SHCreateItemFromParsingName(Path.GetFullPath(filePath), IntPtr.Zero, iid, out var factory);
            // SIIGBF_RESIZETOFIT (0) | SIIGBF_BIGGERSIZEOK (1) | SIIGBF_THUMBNAILONLY (8)
            int hr = factory.GetImage(new ShellSize { cx = width, cy = height }, 0x01 | 0x08, out hBitmap);
            if (hr != 0 || hBitmap == IntPtr.Zero)
            {
                hr = factory.GetImage(new ShellSize { cx = width, cy = height }, 0x01, out hBitmap);
            }
            if (hr != 0 || hBitmap == IntPtr.Zero) return null;

            var bmp = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
        }
    }

    private static bool IsNonBlankBitmap(BitmapSource? bitmap)
    {
        if (bitmap == null || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0) return false;
        try
        {
            var formatted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            int w = formatted.PixelWidth, h = formatted.PixelHeight;
            int stride = w * 4;
            var pixels = new byte[stride * h];
            formatted.CopyPixels(pixels, stride, 0);
            int stepX = Math.Max(1, w / 25), stepY = Math.Max(1, h / 25);
            for (int y = 0; y < h; y += stepY)
            for (int x = 0; x < w; x += stepX)
            {
                int i = y * stride + x * 4;
                if (pixels[i + 3] > 20 && (pixels[i] > 18 || pixels[i + 1] > 18 || pixels[i + 2] > 18))
                    return true;
            }
        }
        catch { }
        return false;
    }

    private BitmapSource? TryCaptureLiveVideoFrame()
    {
        try
        {
            if (VideoBackground == null || VideoBackground.Visibility != Visibility.Visible ||
                VideoBackground.NaturalVideoWidth <= 0 || VideoBackground.NaturalVideoHeight <= 0)
                return null;

            int w = Math.Min(320, VideoBackground.NaturalVideoWidth);
            int h = Math.Min(180, VideoBackground.NaturalVideoHeight);
            if (w <= 0 || h <= 0) return null;

            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new VisualBrush(VideoBackground), null, new Rect(0, 0, w, h));
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return IsNonBlankBitmap(rtb) ? rtb : null;
        }
        catch { return null; }
    }

    private async Task<BitmapSource?> TryExtractVideoBitmapAsync(string videoPath)
    {
        var live = TryCaptureLiveVideoFrame();
        if (live != null) return live;

        var thumb = await Task.Run(() =>
        {
            BitmapSource? result = null;
            var sta = new Thread(() => { result = ExtractShellThumbnail(videoPath); });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join(4000);
            return result;
        });
        if (IsNonBlankBitmap(thumb)) return thumb;

        var companion = Path.ChangeExtension(videoPath, ".jpg");
        if (!File.Exists(companion)) companion = Path.ChangeExtension(videoPath, ".png");
        if (File.Exists(companion)) return LoadBitmapSafely(companion);

        return thumb;
    }

    private async Task AdaptThemeColorsFromVideoAsync(string videoPath)
    {
        var bmp = await TryExtractVideoBitmapAsync(videoPath);
        if (bmp == null && string.Equals(_backgroundPath, videoPath, StringComparison.OrdinalIgnoreCase))
        {
            await Task.Delay(500);
            bmp = await TryExtractVideoBitmapAsync(videoPath);
        }
        if (bmp != null && string.Equals(_backgroundPath, videoPath, StringComparison.OrdinalIgnoreCase))
            AdaptThemeColorsFromImage(bmp);
    }

    private async void ReextractColors_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_backgroundPath) && File.Exists(_backgroundPath))
        {
            BitmapSource? bmp = null;
            var ext = Path.GetExtension(_backgroundPath);
            if (ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase) || VideoBackground.Visibility == Visibility.Visible)
            {
                bmp = await TryExtractVideoBitmapAsync(_backgroundPath);
            }
            else
            {
                bmp = LoadBitmapSafely(_backgroundPath);
            }

            if (bmp != null)
            {
                AdaptThemeColorsFromImage(bmp);
                ConfirmDialog.ShowSuccess(this,
                    LocalizationService.T(_gameLanguage, "Цвета адаптированы", "Colors Adapted"),
                    LocalizationService.T(_gameLanguage,
                        $"Палитра лаунчера обновлена под цвета фона:\nЦвет 1: {_accentColor}\nЦвет 2: {_secondaryAccentColor}",
                        $"Launcher palette adapted from background:\nColor 1: {_accentColor}\nColor 2: {_secondaryAccentColor}"));
                return;
            }
        }
        ConfirmDialog.ShowInfo(this,
            LocalizationService.T(_gameLanguage, "Автоопределение цветов", "Auto Color Detection"),
            LocalizationService.T(_gameLanguage,
                "Сначала выберите изображение или MP4-видео для фона, чтобы лаунчер определил его главные цвета.",
                "First select an image or MP4 video background so the launcher can detect its dominant colors."));
    }

    private async void ColorWheel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_uiReady || _suppressSettingsWrites) return;
        if (sender is not Image image || image.ActualWidth <= 0 || image.ActualHeight <= 0) return;
        _selectingSecondaryWheel = image.Tag?.ToString() == "Secondary";
        var point = e.GetPosition(image);
        var cx = image.ActualWidth / 2;
        var cy = image.ActualHeight / 2;
        var dx = point.X - cx;
        var dy = point.Y - cy;
        var radius = Math.Min(cx, cy);
        var saturation = Math.Clamp(Math.Sqrt(dx * dx + dy * dy) / radius, 0, 1);
        var hue = (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
        var color = HsvToColor(hue, saturation, AccentBrightnessSlider.Value);
        if (_selectingSecondaryWheel) _pendingSecondaryAccentColor = ToHex(color);
        else _pendingAccentColor = ToHex(color);
        ActiveAccentColorLabel.Text = _selectingSecondaryWheel ? "Цвет 2 · яркость" : "Цвет 1 · яркость";
        UpdatePendingColorPreview();
    }

    private void AccentBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady || _suppressSettingsWrites) return;
        var color = (Color)ColorConverter.ConvertFromString(_selectingSecondaryWheel ? _pendingSecondaryAccentColor : _pendingAccentColor);
        var (h, s, _) = ColorToHsv(color);
        var adjusted = ToHex(HsvToColor(h, s, e.NewValue));
        if (_selectingSecondaryWheel) _pendingSecondaryAccentColor = adjusted;
        else _pendingAccentColor = adjusted;
        UpdatePendingColorPreview();
    }

    private static WriteableBitmap CreateColorWheelBitmap(int size)
    {
        var bitmap = new WriteableBitmap(size, size, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[size * size * 4];
        var center = (size - 1) / 2.0;
        var radius = center;
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var dx = x - center;
            var dy = y - center;
            var distance = Math.Sqrt(dx * dx + dy * dy) / radius;
            var offset = (y * size + x) * 4;
            if (distance > 1) continue;
            var hue = (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
            var color = HsvToColor(hue, distance, 1);
            pixels[offset] = color.B;
            pixels[offset + 1] = color.G;
            pixels[offset + 2] = color.R;
            pixels[offset + 3] = 255;
        }
        bitmap.WritePixels(new Int32Rect(0, 0, size, size), pixels, size * 4, 0);
        return bitmap;
    }

    private static Color HsvToColor(double hue, double saturation, double value)
    {
        var chroma = value * saturation;
        var x = chroma * (1 - Math.Abs((hue / 60 % 2) - 1));
        var m = value - chroma;
        var (r, g, b) = hue switch
        {
            < 60 => (chroma, x, 0d), < 120 => (x, chroma, 0d), < 180 => (0d, chroma, x),
            < 240 => (0d, x, chroma), < 300 => (x, 0d, chroma), _ => (chroma, 0d, x)
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    private static (double Hue, double Saturation, double Value) ColorToHsv(Color color)
    {
        var r = color.R / 255d; var g = color.G / 255d; var b = color.B / 255d;
        var max = Math.Max(r, Math.Max(g, b)); var min = Math.Min(r, Math.Min(g, b)); var delta = max - min;
        var hue = delta == 0 ? 0 : max == r ? 60 * (((g - b) / delta) % 6) : max == g ? 60 * (((b - r) / delta) + 2) : 60 * (((r - g) / delta) + 4);
        if (hue < 0) hue += 360;
        return (hue, max == 0 ? 0 : delta / max, max);
    }

    private static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static string GetComplementaryAccent(string color)
    {
        var (hue, saturation, value) = ColorToHsv((Color)ColorConverter.ConvertFromString(color));
        return ToHex(HsvToColor((hue + 132) % 360, Math.Max(0.5, saturation * 0.8), value));
    }

    private async void ApplyTheme_Click(object sender, RoutedEventArgs e)
    {
        _accentColor = _pendingAccentColor;
        _secondaryAccentColor = _pendingSecondaryAccentColor;
        _gradientAccent = _pendingGradientAccent;
        ApplyAccentTheme();
        await SaveSettingsAsync(_backgroundPath);
        AccentApplyStatus.Text = "Цвет темы применён";
    }

    private async void RandomAccentPalette_Click(object sender, RoutedEventArgs e)
    {
        var palettes = new (string Name, string Primary, string Secondary)[]
        {
            ("Киберпанк", "#FF2D95", "#00D4FF"),
            ("Закат", "#FF4D6D", "#FFC857"),
            ("Неон", "#A3FF12", "#00E5FF"),
            ("Космос", "#9D4EDD", "#F72585"),
            ("Арктика", "#35C9FF", "#B8F3FF"),
            ("Плазма", "#FF7A18", "#AF002D")
        };
        var palette = palettes[Random.Shared.Next(palettes.Length)];
        _selectingSecondaryWheel = false;
        if (AccentBrightnessSlider is not null) AccentBrightnessSlider.Value = 1;
        _pendingAccentColor = palette.Primary;
        _pendingSecondaryAccentColor = palette.Secondary;
        _pendingGradientAccent = true;
        _accentColor = palette.Primary;
        _secondaryAccentColor = palette.Secondary;
        _gradientAccent = true;
        if (GradientAccentBox is not null) GradientAccentBox.IsChecked = true;
        UpdateColorWheelLayout();
        UpdatePendingColorPreview();
        ApplyAccentTheme();
        await SaveSettingsAsync(_backgroundPath);
        AccentApplyStatus.Text = $"Палитра «{palette.Name}» применена";
    }

    private void UpdateColorWheelLayout()
    {
        if (PrimaryColorWheelImage is null) return;
        var wheelSize = _pendingGradientAccent ? 136d : 180d;
        PrimaryColorWheelImage.Width = wheelSize;
        PrimaryColorWheelImage.Height = wheelSize;
        SecondaryColorWheelPanel.Visibility = _pendingGradientAccent ? Visibility.Visible : Visibility.Collapsed;
        SecondaryColorWheelImage.Width = wheelSize;
        SecondaryColorWheelImage.Height = wheelSize;
        AccentModeLabel.Text = _pendingGradientAccent ? "Градиент · выберите два оттенка" : "Матовый цвет · один оттенок";
    }

    private void UpdatePendingColorPreview()
    {
        if (AccentPreview is null) return;
        var primary = (Color)ColorConverter.ConvertFromString(_pendingAccentColor);
        if (_pendingGradientAccent)
        {
            var secondary = (Color)ColorConverter.ConvertFromString(_pendingSecondaryAccentColor);
            AccentPreview.Background = new LinearGradientBrush(primary, secondary, 0);
        }
        else AccentPreview.Background = new SolidColorBrush(primary);
        ActiveAccentColorLabel.Text = _selectingSecondaryWheel ? "Цвет 2 · яркость" : "Цвет 1 · яркость";
    }

    private static bool IsHexColor(string? color) => color is not null && Regex.IsMatch(color, "^#[0-9A-Fa-f]{6}$");

    private void ApplyAccentTheme()
    {
        var primary = (Color)ColorConverter.ConvertFromString(_accentColor);
        var secondary = (Color)ColorConverter.ConvertFromString(_secondaryAccentColor);
        var surfaceAccent = _gradientAccent ? TintSurface(primary, secondary, 0.5) : primary;
        if (_gradientAccent)
            Resources["Accent"] = new LinearGradientBrush(primary, secondary, 0);
        else Resources["Accent"] = new SolidColorBrush(primary);

        byte panelAlpha = (byte)Math.Clamp((int)(_panelOpacity * 255), 25, 255);
        byte sidebarAlpha = (byte)Math.Clamp((int)(_panelOpacity * 1.08 * 255), 35, 255);

        var surfaceBase = new SolidColorBrush(TintSurface(Color.FromRgb(12, 16, 18), surfaceAccent, 0.22));
        var panel = new SolidColorBrush(TintSurface(Color.FromRgb(18, 25, 28), surfaceAccent, 0.20, panelAlpha));
        var panel2 = new SolidColorBrush(TintSurface(Color.FromRgb(24, 34, 38), surfaceAccent, 0.24, panelAlpha));
        var sidebar = new SolidColorBrush(TintSurface(Color.FromRgb(15, 21, 24), surfaceAccent, 0.22, sidebarAlpha));
        var hero = new SolidColorBrush(TintSurface(Color.FromRgb(20, 32, 36), surfaceAccent, 0.28, panelAlpha));
        var border = new SolidColorBrush(TintSurface(Color.FromRgb(40, 58, 64), surfaceAccent, 0.35));

        Resources["SurfaceBase"] = surfaceBase;
        Resources["Panel"] = panel;
        Resources["Panel2"] = panel2;
        Resources["SidebarSurface"] = sidebar;
        Resources["HeroSurface"] = hero;
        Resources["SurfaceBorder"] = border;
        Resources["AccentSurfaceSoft"] = new SolidColorBrush(TintSurface(Color.FromRgb(22, 32, 36), surfaceAccent, 0.34, 235));
        Resources["AccentSurfaceHover"] = new SolidColorBrush(TintSurface(Color.FromRgb(28, 42, 46), surfaceAccent, 0.45, 248));
        Background = surfaceBase;
        BackgroundScrim.Background = new SolidColorBrush(TintSurface(Color.FromRgb(10, 14, 16), surfaceAccent, 0.30));
        Resources["LogoAccent"] = new SolidColorBrush(primary);
        Resources["LogoSecondary"] = new SolidColorBrush(secondary);
        UpdateLauncherIcon(primary, secondary);
        UpdateFxHost();
    }

    private void UpdateFxHost()
    {
        if (FxHost == null) return;
        var col1 = (Color)ColorConverter.ConvertFromString(_accentColor);
        var col2 = (Color)ColorConverter.ConvertFromString(_secondaryAccentColor);
        FxHost.Configure(_fxType, _fxDensity, _fxSpeed, col1, col2, _gradientAccent);
    }

    private async void FxTypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _suppressSettingsWrites) return;
        _fxType = (FxTypeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "none";
        UpdateFxHost();
        await SaveSettingsAsync(_backgroundPath);
    }

    private async void FxDensitySlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady || _suppressSettingsWrites) return;
        _fxDensity = (int)e.NewValue;
        if (FxDensityLabel != null) FxDensityLabel.Text = $"{_fxDensity} шт.";
        UpdateFxHost();
        await SaveSettingsAsync(_backgroundPath);
    }

    private async void FxSpeedSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady || _suppressSettingsWrites) return;
        _fxSpeed = Math.Round(e.NewValue, 1);
        if (FxSpeedLabel != null) FxSpeedLabel.Text = $"{_fxSpeed:F1}x";
        UpdateFxHost();
        await SaveSettingsAsync(_backgroundPath);
    }

    private static Color TintSurface(Color baseColor, Color accent, double amount, byte alpha = 255) => Color.FromArgb(
        alpha,
        (byte)Math.Round(baseColor.R * (1 - amount) + accent.R * amount),
        (byte)Math.Round(baseColor.G * (1 - amount) + accent.G * amount),
        (byte)Math.Round(baseColor.B * (1 - amount) + accent.B * amount));

    private void UpdateLauncherIcon(Color primary, Color secondary)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            Brush fill = _gradientAccent ? new LinearGradientBrush(primary, secondary, 0) : new SolidColorBrush(primary);
            context.DrawRoundedRectangle(fill, null, new Rect(2, 2, 60, 60), 14, 14);
            var dark = new SolidColorBrush(Color.FromRgb(14, 18, 16));
            var large = new FormattedText("KS", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 29, dark, 1.0);
            context.DrawText(large, new Point((64 - large.Width) / 2, 5));
            var small = new FormattedText("LAUNCHER", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), 7, dark, 1.0);
            context.DrawText(small, new Point((64 - small.Width) / 2, 43));
        }
        var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        Icon = bitmap;
    }

    private void InitializeSocialAndServers()
    {
        _friends.FriendsChanged += () =>
        {
            try
            {
                if (!Dispatcher.HasShutdownStarted)
                    Dispatcher.BeginInvoke(RefreshFriendsUi);
            }
            catch { }
        };
        _friends.InviteReceived += invite =>
        {
            try
            {
                if (!Dispatcher.HasShutdownStarted)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        RefreshFriendsUi();
                        StatusText.Text = $"Входящее приглашение от {invite.FromUsername}!";
                    });
                }
            }
            catch { }
        };

        _localServers.ConsoleLineReceived += line => Dispatcher.Invoke(() =>
        {
            if (ServerConsoleBox != null)
            {
                ServerConsoleBox.AppendText(line + Environment.NewLine);
                ServerConsoleBox.ScrollToEnd();
            }
        });
        _localServers.ServerStateChanged += () =>
        {
            Dispatcher.Invoke(UpdateSelectedServerStateUi);
            _friends.TriggerCloudSync();
        };

        Closed += (_, _) =>
        {
            try { Task.Run(() => _friends.GoOfflineAsync(_elyWorkerUrl)).Wait(1200); } catch { }
            _friends.Dispose();
            _localServers.Dispose();
            _skinServer.Dispose();
            _windowIcon?.Dispose();
        };

        _friends.StartSync(() => _elyWorkerUrl, GetMyCurrentPresence);
        LocalLanIpText.Text = $"LAN IP: {FriendsService.GetLocalLanIp()}";
        _ = Task.Run(async () =>
        {
            _publicIp = await UpnpPortForwarder.GetPublicIpAsync();
            Dispatcher.Invoke(() =>
            {
                if (PublicIpText != null)
                    PublicIpText.Text = !string.IsNullOrWhiteSpace(_publicIp)
                        ? $"Внешний IP: {_publicIp}"
                        : "Внешний IP: не определён";
            });
        });
        RefreshFriendsUi();
        RefreshLocalServersUi();
        RefreshCosmeticsPreview();
    }

    private (string Username, string AccountSystem, FriendPresence Presence) GetMyCurrentPresence()
    {
        if (!Dispatcher.CheckAccess())
        {
            if (Dispatcher.HasShutdownStarted)
                return ("Player", "Offline", new FriendPresence { IsOnline = false });
            try
            {
                return Dispatcher.Invoke(GetMyCurrentPresence);
            }
            catch
            {
                return ("Player", "Offline", new FriendPresence { IsOnline = false });
            }
        }

        var active = _accountManager.GetActiveAccount();
        var offlineNick = OfflineNameBox?.Text?.Trim();
        var username = !string.IsNullOrWhiteSpace(active?.Username)
            ? active.Username.Trim()
            : (!string.IsNullOrWhiteSpace(offlineNick) ? offlineNick : "Player");
        var system = active?.Type?.ToLowerInvariant() switch
        {
            "microsoft" => "Microsoft",
            "ely" => "Ely.by",
            "ks" => "KS System",
            _ => "Offline"
        };

        var runningServer = _localServers.RunningServer;
        var presence = new FriendPresence
        {
            IsOnline = true,
            IsPlaying = (_runningGameProcess != null && !_runningGameProcess.HasExited) || runningServer != null,
            ServerName = runningServer?.Name ?? _joinedServerHost,
            ServerIp = runningServer != null
                ? (_localServers.IsExternallyAccessible && !string.IsNullOrWhiteSpace(_localServers.ExternalHost)
                    ? _localServers.ExternalHost
                    : FriendsService.GetLocalLanIp())
                : _joinedServerHost,
            ServerPort = runningServer?.Port ?? (_joinedServerHost != null ? _joinedServerPort : 25565),
            GameVersion = runningServer?.Version ?? _runningGameVersion ?? (VersionBox?.SelectedItem as MinecraftVersion)?.Id ?? "1.20.4",
            Loader = runningServer?.Core ?? _runningGameLoader ?? (GameLoaderBox?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "vanilla",
            IsLocalHostedServer = runningServer != null
        };
        return (username, system, presence);
    }

    private int _friendsSubTabIndex;

    private void SetFriendsSubTab(int tabIndex)
    {
        _friendsSubTabIndex = tabIndex;
        if (FriendsListPanel != null) FriendsListPanel.Visibility = tabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (IncomingRequestsPanel != null) IncomingRequestsPanel.Visibility = tabIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        if (OutgoingRequestsPanel != null) OutgoingRequestsPanel.Visibility = tabIndex == 2 ? Visibility.Visible : Visibility.Collapsed;

        var buttons = new[] { FriendsTabBtn, IncomingTabBtn, OutgoingTabBtn };
        for (int i = 0; i < buttons.Length; i++)
        {
            var btn = buttons[i];
            if (btn == null) continue;
            if (i == tabIndex)
            {
                btn.SetResourceReference(BackgroundProperty, "Accent");
                btn.SetResourceReference(BorderBrushProperty, "Accent");
                btn.Foreground = Brushes.White;
            }
            else
            {
                btn.ClearValue(BackgroundProperty);
                btn.ClearValue(BorderBrushProperty);
                btn.ClearValue(ForegroundProperty);
            }
        }
    }

    private void FriendsSubTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && int.TryParse(fe.Tag?.ToString(), out var idx))
            SetFriendsSubTab(idx);
    }

    private void RefreshFriendsUi()
    {
        if (MyFriendCodeText == null || FriendsList == null) return;
        MyFriendCodeText.Text = _friends.MyFriendCode;
        var active = _accountManager.GetActiveAccount();
        var offlineNick = OfflineNameBox?.Text?.Trim();
        var displayNick = !string.IsNullOrWhiteSpace(active?.Username)
            ? active.Username.Trim()
            : (!string.IsNullOrWhiteSpace(offlineNick) ? offlineNick : "Player");
        var sysLabel = active?.Type?.ToLowerInvariant() switch
        {
            "microsoft" => "Microsoft",
            "ely" => "Ely.by",
            "ks" => "KS System",
            _ => "Offline"
        };
        MyFriendSystemText.Text = LocalizationService.T(_gameLanguage,
            $"Система: {sysLabel} ({displayNick})",
            $"System: {sysLabel} ({displayNick})");

        var sortedFriends = _friends.Friends
            .OrderByDescending(f => f.Presence.IsOnline)
            .ThenByDescending(f => f.Presence.IsPlaying)
            .ThenByDescending(f => f.AddedAt)
            .ToList();
        var onlineCount = sortedFriends.Count(f => f.Presence.IsOnline);
        var incoming = _friends.IncomingRequests;
        var outgoing = _friends.OutgoingRequests;

        FriendsList.ItemsSource = null;
        FriendsList.ItemsSource = sortedFriends;
        if (FriendsEmptyText != null) FriendsEmptyText.Visibility = sortedFriends.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (IncomingRequestsList != null)
        {
            IncomingRequestsList.ItemsSource = null;
            IncomingRequestsList.ItemsSource = incoming;
        }
        if (IncomingEmptyText != null) IncomingEmptyText.Visibility = incoming.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (OutgoingRequestsList != null)
        {
            OutgoingRequestsList.ItemsSource = null;
            OutgoingRequestsList.ItemsSource = outgoing;
        }
        if (OutgoingEmptyText != null) OutgoingEmptyText.Visibility = outgoing.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (FriendsTabBtn != null) FriendsTabBtn.Content = LocalizationService.T(_gameLanguage, $"Друзья ({sortedFriends.Count})", $"Friends ({sortedFriends.Count})");
        if (IncomingTabBtn != null) IncomingTabBtn.Content = LocalizationService.T(_gameLanguage, $"Отправленные мне ({incoming.Count})", $"Incoming ({incoming.Count})");
        if (OutgoingTabBtn != null) OutgoingTabBtn.Content = LocalizationService.T(_gameLanguage, $"Отправленные другому ({outgoing.Count})", $"Outgoing ({outgoing.Count})");

        FriendsCountText.Text = LocalizationService.T(_gameLanguage,
            $"{sortedFriends.Count} друз. • {onlineCount} в сети",
            $"{sortedFriends.Count} friends • {onlineCount} online");
        SetFriendsSubTab(_friendsSubTabIndex);

        var invites = _friends.PendingInvites;
        InvitesList.ItemsSource = null;
        InvitesList.ItemsSource = invites;
        InvitesBanner.Visibility = invites.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CopyMyFriendCode_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(_friends.MyFriendCode);
        StatusText.Text = $"KS Friend ID скопирован: {_friends.MyFriendCode}";
    }

    private async void RefreshFriends_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            StatusText.Text = "Обновление статусов друзей...";
            await _friends.SyncCloudNowAsync();
            RefreshFriendsUi();
            StatusText.Text = "Список друзей обновлён.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Не удалось обновить список друзей.";
            ConfirmDialog.ShowError(this, "KS Friends недоступен", ex.Message);
        }
    }

    private async void AddFriend_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var input = AddFriendInputBox.Text.Trim();
            var decodedInvite = FriendsService.TryDecodeInviteCode(input);
            if (decodedInvite != null)
            {
                _friends.AddIncomingInvite(decodedInvite);
                AddFriendInputBox.Clear();
                ConfirmDialog.ShowSuccess(this, "Приглашение получено", $"Приглашение от {decodedInvite.FromUsername} добавлено в список выше. Нажмите «Принять и зайти»!");
                return;
            }

            StatusText.Text = "Отправка запроса в друзья...";
            var res = await _friends.SendFriendRequestAsync(input, _elyWorkerUrl);
            AddFriendInputBox.Clear();
            SetFriendsSubTab(res.AutoAccepted ? 0 : 2);
            RefreshFriendsUi();
            StatusText.Text = res.AutoAccepted
                ? $"Заявка взаимна! {res.TargetUsername} ({res.TargetFriendId}) теперь у вас в друзьях."
                : $"Запрос в друзья отправлен игроку {res.TargetUsername} ({res.TargetFriendId})!";
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowError(this, "Не удалось отправить запрос", ex.Message);
        }
    }

    private async void AcceptFriendRequest_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FriendRequestItem req) return;
        try
        {
            await _friends.RespondFriendRequestAsync(req.FriendId, accept: true, _elyWorkerUrl);
            SetFriendsSubTab(0);
            RefreshFriendsUi();
            StatusText.Text = $"{req.Username} ({req.FriendId}) добавлен в друзья для вас обоих!";
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowError(this, "Ошибка принятия заявки", ex.Message);
        }
    }

    private async void DeclineFriendRequest_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FriendRequestItem req) return;
        try
        {
            await _friends.RespondFriendRequestAsync(req.FriendId, accept: false, _elyWorkerUrl);
            RefreshFriendsUi();
            StatusText.Text = $"Заявка от {req.Username} отклонена.";
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowError(this, "Ошибка", ex.Message);
        }
    }

    private async void CancelOutgoingRequest_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FriendRequestItem req) return;
        try
        {
            await _friends.CancelOutgoingRequestAsync(req.FriendId, _elyWorkerUrl);
            RefreshFriendsUi();
            StatusText.Text = $"Исходящий запрос для {req.Username} отменён.";
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowError(this, "Ошибка", ex.Message);
        }
    }

    private async void RemoveFriend_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FriendProfile friend) return;
        try
        {
            await _friends.RemoveFriendAsync(friend.FriendId, _elyWorkerUrl);
            RefreshFriendsUi();
            StatusText.Text = $"Друг {friend.Username} удалён.";
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowError(this, "Не удалось удалить друга", ex.Message);
        }
    }

    private async void InviteFriend_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FriendProfile friend) return;
        try
        {
            var my = GetMyCurrentPresence();
            var hostIp = my.Presence.ServerIp;
            if (string.IsNullOrWhiteSpace(hostIp))
            {
                ConfirmDialog.ShowInfo(this, "Нет активного сервера", "Запустите локальный сервер во вкладке «Серверы», чтобы позвать друга на него.");
                return;
            }
            my.Presence.ServerIp = hostIp;
            var invite = await _friends.SendInviteAsync(friend, my.Username, my.AccountSystem, my.Presence, _elyWorkerUrl);
            var inviteCode = FriendsService.EncodeInviteCode(invite);
            Clipboard.SetText(inviteCode);
            StatusText.Text = $"Приглашение для {friend.Username} отправлено (в сеть и LAN), а код KSINV скопирован в буфер!";
        }
        catch (Exception ex) { ConfirmDialog.ShowError(this, "Не удалось отправить приглашение", ex.Message); }
    }

    private async void JoinFriend_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FriendProfile friend) return;
        var p = friend.Presence;
        if (!p.CanJoinServer)
        {
            ConfirmDialog.ShowInfo(this, "Друг не на сервере", $"{friend.Username} сейчас не играет на сервере.");
            return;
        }

        var version = string.IsNullOrWhiteSpace(p.GameVersion) ? "1.20.4" : p.GameVersion!;
        var loader = string.IsNullOrWhiteSpace(p.Loader) ? "vanilla" : p.Loader!;

        if (p.HasModpack)
        {
            var ok = ConfirmDialog.Show(this, "Сборка друга", $"{friend.Username} играет на сборке «{p.Modpack!.Title}» ({version} • {loader}).\nСкачать сборку и сразу зайти на сервер {p.ServerIp}:{p.ServerPort}?", "Скачать и зайти", "Отмена");
            if (!ok) return;
            await DownloadModpackAndJoinAsync(p.Modpack, p.ServerIp!, p.ServerPort);
            return;
        }

        if (p.HasMods)
        {
            var dlg = new JoinFriendDialog(
                friend,
                _minecraft.Instances.GetInstances(),
                Resources["Accent"] as Brush,
                Resources["SurfaceBase"] as Brush,
                Resources["SurfaceBorder"] as Brush)
            { Owner = this };
            if (dlg.ShowDialog() != true) return;

            switch (dlg.SelectedMode)
            {
                case JoinFriendMode.WithFriendMods:
                    await InstallFriendModsAndJoinAsync(friend, p.ServerIp!, p.ServerPort);
                    break;
                case JoinFriendMode.WithOwnMods when dlg.SelectedOwnInstance is { } own:
                    NavigateTo(0);
                    await LaunchGameCoreAsync(own.Version, own.Loader, own.FolderPath, p.ServerIp, p.ServerPort);
                    break;
                case JoinFriendMode.WithoutMods:
                    NavigateTo(0);
                    await LaunchGameCoreAsync(version, "vanilla", null, p.ServerIp, p.ServerPort);
                    break;
            }
            return;
        }

        NavigateTo(0);
        await LaunchGameCoreAsync(version, loader, null, p.ServerIp, p.ServerPort);
    }

    private async void AcceptInvite_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FriendInvite invite) return;
        _friends.DismissInvite(invite.Id);

        if (invite.Modpack != null)
        {
            await DownloadModpackAndJoinAsync(invite.Modpack, invite.ServerIp, invite.ServerPort);
            return;
        }

        NavigateTo(0);
        await LaunchGameCoreAsync(invite.GameVersion, invite.Loader, null, invite.ServerIp, invite.ServerPort);
    }

    private void DismissInvite_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FriendInvite invite) return;
        _friends.DismissInvite(invite.Id);
    }

    private async Task InstallFriendModsAndJoinAsync(FriendProfile friend, string serverIp, int serverPort)
    {
        var p = friend.Presence;
        var version = p.GameVersion ?? "1.20.4";
        var loader = p.Loader ?? "fabric";
        var instanceName = $"Friend-{friend.Username}";

        NavigateTo(0);
        PlayButton.IsEnabled = false;
        InstallProgress.IsIndeterminate = true;
        ProgressText.Text = "МОДЫ ДРУГА";
        StatusText.Text = $"Подготовка сборки с модами {friend.Username} ({p.Mods.Count} мод.)...";

        try
        {
            var existing = _minecraft.Instances.GetInstances()
                .FirstOrDefault(i => i.Name.Equals(instanceName, StringComparison.OrdinalIgnoreCase) && i.Version == version && i.Loader == loader);
            var instance = existing ?? _minecraft.Instances.CreateInstance(instanceName, version, loader);

            for (int i = 0; i < p.Mods.Count; i++)
            {
                var mod = p.Mods[i];
                StatusText.Text = $"Скачивание мода друга ({i + 1}/{p.Mods.Count}): {mod.Title}...";
                var proj = new ModrinthProject(mod.ProjectId ?? mod.Slug, mod.Slug, mod.Title, "", 0, "mod");
                await _modrinth.InstallAsync(proj, "mod", loader, version, instance.FolderPath);
            }

            InstallProgress.IsIndeterminate = false;
            await LaunchGameCoreAsync(version, loader, instance.FolderPath, serverIp, serverPort);
        }
        catch (Exception ex)
        {
            InstallProgress.IsIndeterminate = false;
            ProgressText.Text = "ОШИБКА";
            PlayButton.IsEnabled = true;
            ConfirmDialog.ShowError(this, "Ошибка установки модов друга", ex.Message);
        }
    }

    private async Task DownloadModpackAndJoinAsync(FriendModpackInfo pack, string serverIp, int serverPort)
    {
        NavigateTo(0);
        PlayButton.IsEnabled = false;
        InstallProgress.IsIndeterminate = true;
        ProgressText.Text = "СБОРКА";
        StatusText.Text = $"Скачивание сборки «{pack.Title}» ({pack.Version} • {pack.Loader})...";

        try
        {
            var existing = _minecraft.Instances.GetInstances()
                .FirstOrDefault(i => i.Name.Equals(pack.Title, StringComparison.OrdinalIgnoreCase) && i.Version == pack.Version);
            var instance = existing ?? _minecraft.Instances.CreateInstance(pack.Title, pack.Version, pack.Loader);

            if (existing == null)
            {
                var proj = new ModrinthProject(pack.ProjectId, pack.Slug, pack.Title, "", 0, "modpack");
                await _modrinth.InstallAsync(proj, "modpack", pack.Loader, pack.Version, instance.FolderPath);
            }

            InstallProgress.IsIndeterminate = false;
            await LaunchGameCoreAsync(pack.Version, pack.Loader, instance.FolderPath, serverIp, serverPort);
        }
        catch (Exception ex)
        {
            InstallProgress.IsIndeterminate = false;
            ProgressText.Text = "ОШИБКА";
            PlayButton.IsEnabled = true;
            ConfirmDialog.ShowError(this, "Ошибка загрузки сборки", ex.Message);
        }
    }

    private void RefreshLocalServersUi()
    {
        if (LocalServersList == null) return;
        var servers = _localServers.GetServers();
        LocalServersList.ItemsSource = servers;
        if (_selectedLocalServer != null)
        {
            _selectedLocalServer = servers.FirstOrDefault(s => s.Id == _selectedLocalServer.Id);
        }
        if (_selectedLocalServer == null && servers.Count > 0)
        {
            LocalServersList.SelectedIndex = 0;
        }
        UpdateSelectedServerStateUi();
    }

    private void LocalServersList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedLocalServer = LocalServersList.SelectedItem as LocalServerConfig;
        UpdateSelectedServerStateUi();
    }

    private void UpdateSelectedServerStateUi()
    {
        if (SelectedServerTitle == null) return;
        if (_selectedLocalServer == null)
        {
            SelectedServerTitle.Text = "Выберите или создайте сервер";
            SelectedServerStatus.Text = "Статус: не выбран";
            StartServerBtn.IsEnabled = false;
            StopServerBtn.IsEnabled = false;
            return;
        }

        var isThisRunning = _localServers.IsRunning && _localServers.RunningServer?.Id == _selectedLocalServer.Id;
        SelectedServerTitle.Text = $"{_selectedLocalServer.Name} ({_selectedLocalServer.Core.ToUpperInvariant()} {_selectedLocalServer.Version})";
        SelectedServerStatus.Text = isThisRunning
            ? $"Статус: ЗАПУЩЕН на порту {_selectedLocalServer.Port} • {_selectedLocalServer.ModeBadge} • {_selectedLocalServer.RamMb / 1024} ГБ ОЗУ" +
              (_localServers.IsExternallyAccessible ? $" • Интернет: {_localServers.ExternalAddress ?? "порт открыт, внешний IP не определён"}" : " • Только локальная сеть")
            : $"Статус: остановлен • {_selectedLocalServer.Summary}";

        StartServerBtn.IsEnabled = !_localServers.IsRunning;
        StopServerBtn.IsEnabled = isThisRunning;

        foreach (ComboBoxItem item in EditServerRamBox.Items)
        {
            if (item.Tag?.ToString() == _selectedLocalServer.RamMb.ToString())
            {
                EditServerRamBox.SelectedItem = item;
                break;
            }
        }
    }

    private void CreateLocalServer_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var version = (ServerVersionBox.SelectedItem as MinecraftVersion)?.Id ?? "1.20.4";
            var core = (ServerCoreBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "vanilla";
            var ramMb = int.TryParse((ServerRamBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var r) ? r : 2048;
            if (!int.TryParse(ServerPortBox.Text.Trim(), out var port) || port is < 1 or > 65535)
                throw new ArgumentException("Порт должен быть числом от 1 до 65535.");
            var maxPlayers = int.TryParse(ServerMaxPlayersBox.Text.Trim(), out var mp) ? mp : 20;
            var gamemode = (ServerGamemodeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "survival";
            var difficulty = (ServerDifficultyBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "normal";

            var created = _localServers.CreateServer(
                name: ServerNameBox.Text,
                version: version,
                core: core,
                ramMb: ramMb,
                port: port,
                onlineMode: ServerOnlineModeBox.IsChecked == true,
                allowExternalAccess: ServerExternalAccessBox.IsChecked == true,
                motd: ServerMotdBox.Text,
                maxPlayers: maxPlayers,
                difficulty: difficulty,
                gamemode: gamemode,
                pvp: ServerPvpBox.IsChecked == true,
                whiteList: ServerWhitelistBox.IsChecked == true
            );

            _selectedLocalServer = created;
            RefreshLocalServersUi();
            StatusText.Text = $"Локальный сервер «{created.Name}» создан ({created.Summary})!";
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowError(this, "Ошибка создания сервера", ex.Message);
        }
    }

    private async void StartLocalServer_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedLocalServer == null) return;
        try
        {
            ServerConsoleBox.Clear();
            StartServerBtn.IsEnabled = false;
            await _localServers.StartServerAsync(_selectedLocalServer, _selectedJavaPath, status => Dispatcher.Invoke(() => StatusText.Text = status));
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowError(this, "Не удалось запустить сервер", ex.Message);
            UpdateSelectedServerStateUi();
        }
    }

    private async void StopLocalServer_Click(object sender, RoutedEventArgs e)
    {
        StopServerBtn.IsEnabled = false;
        await _localServers.StopServerAsync();
        UpdateSelectedServerStateUi();
    }

    private void SaveSelectedServerSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedLocalServer == null) return;
        if (int.TryParse((EditServerRamBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var ram))
            _selectedLocalServer.RamMb = ram;
        _localServers.SaveServerConfig(_selectedLocalServer);
        RefreshLocalServersUi();
        StatusText.Text = $"Настройки сервера «{_selectedLocalServer.Name}» сохранены в server.properties.";
    }

    private void CopyLocalServerIp_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedLocalServer == null) return;
        var host = _localServers.IsExternallyAccessible && !string.IsNullOrWhiteSpace(_localServers.ExternalHost)
            ? _localServers.ExternalHost
            : FriendsService.GetLocalLanIp();
        var ip = $"{host}:{_selectedLocalServer.Port}";
        Clipboard.SetText(ip);
        StatusText.Text = $"Адрес сервера скопирован: {ip}";
    }

    private async void JoinOwnServer_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedLocalServer == null) return;
        var loader = _selectedLocalServer.Core == "fabric" ? "fabric" : "vanilla";
        NavigateTo(0);
        await LaunchGameCoreAsync(_selectedLocalServer.Version, loader, null, "127.0.0.1", _selectedLocalServer.Port);
    }

    private async void InviteFriendsToServer_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedLocalServer == null) return;
        if (!_localServers.IsRunning || _localServers.RunningServer?.Id != _selectedLocalServer.Id)
        {
            ConfirmDialog.ShowInfo(this, "Сервер не запущен", "Сначала запустите выбранный сервер, затем отправляйте приглашение.");
            return;
        }
        var my = GetMyCurrentPresence();
        var hostIp = _localServers.IsExternallyAccessible && !string.IsNullOrWhiteSpace(_localServers.ExternalHost)
            ? _localServers.ExternalHost
            : FriendsService.GetLocalLanIp();
        var presence = new FriendPresence
        {
            IsOnline = true,
            IsPlaying = true,
            ServerName = _selectedLocalServer.Name,
            ServerIp = hostIp,
            ServerPort = _selectedLocalServer.Port,
            GameVersion = _selectedLocalServer.Version,
            Loader = _selectedLocalServer.Core == "fabric" ? "fabric" : "vanilla",
            IsLocalHostedServer = true
        };
        var invite = await _friends.SendInviteAsync(null, my.Username, my.AccountSystem, presence, _elyWorkerUrl);

        var inviteCode = FriendsService.EncodeInviteCode(invite);
        Clipboard.SetText(inviteCode);
        ConfirmDialog.ShowSuccess(this, "Приглашение готово",
            $"Приглашение отправлено друзьям (в сеть KS Friends и LAN), а код приглашения скопирован в буфер обмена!\n\nВы также можете отправить этот код другу вручную для подключения к {hostIp}:{_selectedLocalServer.Port}.");
    }

    private void DeleteLocalServer_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedLocalServer == null) return;
        if (!ConfirmDialog.Show(this, "Удалить сервер?", $"Удалить локальный сервер «{_selectedLocalServer.Name}» и все его файлы?", "Удалить", "Отмена", isDestructive: true))
            return;
        try
        {
            _localServers.DeleteServer(_selectedLocalServer);
            _selectedLocalServer = null;
            RefreshLocalServersUi();
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowError(this, "Ошибка удаления", ex.Message);
        }
    }

    private void SendServerCommand_Click(object sender, RoutedEventArgs e)
    {
        var cmd = ServerCommandBox.Text.Trim();
        if (string.IsNullOrEmpty(cmd)) return;
        _localServers.SendCommand(cmd);
        ServerCommandBox.Clear();
    }

    private void ServerCommandBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) SendServerCommand_Click(sender, e);
    }

    private sealed record LauncherSettings(
        string? BackgroundPath, 
        bool IncludeSnapshots, 
        string? AccentColor = null, 
        bool GradientAccent = false, 
        double BackgroundDim = 0.70, 
        string? SecondaryAccentColor = null,
        string? GameLanguage = "ru",
        string? JavaPath = null,
        string? ElyWorkerUrl = null,
        string? GameDirectory = null,
        double PanelOpacity = 0.85,
        string FxType = "none",
        int FxDensity = 60,
        double FxSpeed = 1.0,
        DateTime? UpdateSnoozeUntil = null,
        string? LastInstancePath = null
    );
}
