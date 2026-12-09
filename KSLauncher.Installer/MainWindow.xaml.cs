using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Input;

namespace KSLauncher.Installer;

public partial class MainWindow : Window
{
    private string _installedExePath = "";
    private bool _autoInstallOnLoad;

    public MainWindow()
    {
        InitializeComponent();
        SafeLoadAppIcon();
        InitDefaultPaths();
        ApplyCliArgsIfPresent();
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_autoInstallOnLoad)
        {
            _autoInstallOnLoad = false;
            await Task.Delay(150);
            Install_Click(InstallButton, new RoutedEventArgs());
        }
    }

    private void ApplyCliArgsIfPresent()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--install-dir" when i + 1 < args.Length:
                    InstallFolderBox.Text = args[++i];
                    break;
                case "--game-dir" when i + 1 < args.Length:
                    GameFolderBox.Text = args[++i];
                    break;
                case "--desktop" when i + 1 < args.Length:
                    DesktopShortcutCheck.IsChecked = args[++i] == "1";
                    break;
                case "--startmenu" when i + 1 < args.Length:
                    StartMenuShortcutCheck.IsChecked = args[++i] == "1";
                    break;
                case "--launch" when i + 1 < args.Length:
                    LaunchAfterInstallCheck.IsChecked = args[++i] == "1";
                    break;
                case "--auto":
                    _autoInstallOnLoad = true;
                    break;
            }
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
                _windowIcon = new System.Drawing.Icon(streamInfo.Stream);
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
                }
            }
        }
        catch { }
    }

    private void InitDefaultPaths()
    {
        if (Directory.Exists("D:\\"))
        {
            InstallFolderBox.Text = @"D:\Games\KSLauncher";
            GameFolderBox.Text = @"D:\Games\KSLauncher\game";
        }
        else
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var defaultInstall = Path.Combine(localAppData, "Programs", "KSLauncher");
            InstallFolderBox.Text = defaultInstall;
            GameFolderBox.Text = Path.Combine(defaultInstall, "game");
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private static string GetExistingInitialDirectory(string rawPath)
    {
        try
        {
            var cleaned = NormalizeFolderPath(rawPath);
            while (!string.IsNullOrEmpty(cleaned))
            {
                if (Directory.Exists(cleaned)) return cleaned;
                cleaned = Path.GetDirectoryName(cleaned) ?? "";
            }
        }
        catch { }
        return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private void BrowseInstallFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Выберите папку для установки KS Launcher",
            InitialDirectory = GetExistingInitialDirectory(InstallFolderBox.Text)
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            var chosen = NormalizeFolderPath(dialog.FolderName);
            InstallFolderBox.Text = chosen;
            if (GameFolderBox.Text.Trim().EndsWith("\\game", StringComparison.OrdinalIgnoreCase) ||
                GameFolderBox.Text.Trim().EndsWith("/game", StringComparison.OrdinalIgnoreCase))
            {
                GameFolderBox.Text = Path.Combine(chosen, "game");
            }
        }
    }

    private void BrowseGameFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Выберите папку для файлов Minecraft (любой диск)",
            InitialDirectory = GetExistingInitialDirectory(GameFolderBox.Text)
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            GameFolderBox.Text = NormalizeFolderPath(dialog.FolderName);
        }
    }

    public static string NormalizeFolderPath(string raw)
    {
        var trimmed = (raw ?? "").Trim().Trim('"').Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return "";
        // Если указали путь к самому .exe — берём его папку
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = Path.GetDirectoryName(trimmed) ?? trimmed;
        var full = Path.GetFullPath(trimmed);
        // Сохраняем корень диска вида D:\, иначе убираем лишний слэш на конце
        var root = Path.GetPathRoot(full);
        if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full;
    }

    public static string? ValidateTargetDirectory(string path, string label)
    {
        if (string.IsNullOrWhiteSpace(path))
            return $"Укажите папку: {label}.";

        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(root))
                return $"Некорректный путь для «{label}»: {path}";

            if (!root.StartsWith("\\\\", StringComparison.Ordinal))
            {
                var drive = new DriveInfo(root);
                if (!drive.IsReady)
                    return $"Диск {root} недоступен или не подключён ({label}).";
            }

            if (File.Exists(full))
                return $"Путь «{full}» указывает на файл, а не на папку ({label}).";

            var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrEmpty(winDir) && full.StartsWith(winDir, StringComparison.OrdinalIgnoreCase))
                return $"Нельзя устанавливать в системную папку Windows ({full}).";
        }
        catch (Exception ex)
        {
            return $"Некорректный путь «{path}» ({label}): {ex.Message}";
        }

        return null;
    }

    private static bool IsDirectoryWritable(string dirPath)
    {
        try
        {
            Directory.CreateDirectory(dirPath);
            var probe = Path.Combine(dirPath, $".ks_write_test_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static bool IsRunningAsAdministrator()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        string installDir;
        string gameDir;
        try
        {
            installDir = NormalizeFolderPath(InstallFolderBox.Text);
            gameDir = NormalizeFolderPath(GameFolderBox.Text);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Некорректный путь к папке:\n{ex.Message}", "Установка", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        InstallFolderBox.Text = installDir;
        GameFolderBox.Text = gameDir;

        var err1 = ValidateTargetDirectory(installDir, "Папка установки лаунчера");
        if (err1 != null)
        {
            MessageBox.Show(this, err1, "Установка", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var err2 = ValidateTargetDirectory(gameDir, "Папка файлов Minecraft");
        if (err2 != null)
        {
            MessageBox.Show(this, err2, "Установка", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Если выбранная папка требует прав администратора (например, C:\Program Files\...) — перезапускаем установщик с UAC
        if ((!IsDirectoryWritable(installDir) || !IsDirectoryWritable(gameDir)) && !IsRunningAsAdministrator())
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
            {
                try
                {
                    var cliArgs =
                        $"--install-dir \"{installDir}\" " +
                        $"--game-dir \"{gameDir}\" " +
                        $"--desktop {(DesktopShortcutCheck.IsChecked == true ? "1" : "0")} " +
                        $"--startmenu {(StartMenuShortcutCheck.IsChecked == true ? "1" : "0")} " +
                        $"--launch {(LaunchAfterInstallCheck.IsChecked == true ? "1" : "0")} " +
                        "--auto";

                    Process.Start(new ProcessStartInfo(exePath, cliArgs)
                    {
                        UseShellExecute = true,
                        Verb = "runas"
                    });
                    Close();
                    return;
                }
                catch
                {
                    MessageBox.Show(this,
                        $"Для записи в выбранную папку требуются права администратора:\n{installDir}\n\n" +
                        "Разрешите запуск от имени администратора или выберите другую папку (например, D:\\Games\\KSLauncher или AppData).",
                        "Требуются права администратора", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }
        }

        InstallButton.IsEnabled = false;
        InstallProgress.Visibility = Visibility.Visible;
        InstallProgress.IsIndeterminate = true;
        StatusLabel.Visibility = Visibility.Visible;
        StatusLabel.Text = "Подготовка папок назначения...";

        bool createDesktop = DesktopShortcutCheck.IsChecked == true;
        bool createStartMenu = StartMenuShortcutCheck.IsChecked == true;

        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(installDir);
                Directory.CreateDirectory(gameDir);

                // Если установка идёт от имени администратора (например, в Program Files), разрешаем обычному пользователю писать в gameDir
                if (IsRunningAsAdministrator())
                {
                    GrantUsersModifyAccess(gameDir);
                    GrantUsersModifyAccess(installDir);
                }

                // Завершаем запущенные копии лаунчера (кроме самого процесса установщика), чтобы не было ошибки занятого файла
                try
                {
                    var currentPid = Environment.ProcessId;
                    foreach (var procName in new[] { "KSLauncher", "KSLauncher.App" })
                    {
                        foreach (var p in Process.GetProcessesByName(procName))
                        {
                            if (p.Id == currentPid) continue;
                            try { p.Kill(); p.WaitForExit(2000); } catch { }
                        }
                    }
                }
                catch { }

                // 1. Распаковка исполняемых файлов из ресурсов (через .tmp + retry)
                Dispatcher.Invoke(() => StatusLabel.Text = "Копирование исполняемых файлов KS Launcher...");
                var assembly = Assembly.GetExecutingAssembly();

                var targetExe = Path.Combine(installDir, "KSLauncher.exe");
                ExtractResource(assembly, "KSLauncher.exe", targetExe, required: true);

                var targetDll = Path.Combine(installDir, "WebView2Loader.dll");
                ExtractResource(assembly, "WebView2Loader.dll", targetDll, required: false);

                _installedExePath = targetExe;

                // 2. Создание/обновление файла настроек launcher-settings.json (с сохранением старых настроек)
                Dispatcher.Invoke(() => StatusLabel.Text = "Настройка конфигурации и путей Minecraft...");
                SaveInitialSettings(installDir, gameDir);

                // 3. Создание ярлыка на рабочем столе
                if (createDesktop)
                {
                    Dispatcher.Invoke(() => StatusLabel.Text = "Создание ярлыка на рабочем столе...");
                    var desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    if (!string.IsNullOrWhiteSpace(desktopPath))
                    {
                        var linkPath = Path.Combine(desktopPath, "KS Launcher.lnk");
                        CreateShortcut(linkPath, targetExe, installDir, "KS Launcher — Minecraft Desktop");
                    }
                }

                // 4. Создание ярлыка в меню Пуск
                if (createStartMenu)
                {
                    Dispatcher.Invoke(() => StatusLabel.Text = "Создание ярлыка в меню Пуск...");
                    var startMenu = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                    if (!string.IsNullOrWhiteSpace(startMenu))
                    {
                        var linkPath = Path.Combine(startMenu, "KS Launcher.lnk");
                        CreateShortcut(linkPath, targetExe, installDir, "KS Launcher — Minecraft Desktop");
                    }
                }
            });

            SetupContentGrid.Visibility = Visibility.Collapsed;
            SuccessGrid.Visibility = Visibility.Visible;
            SuccessInstallPathText.Text = installDir;
            SuccessGamePathText.Text = gameDir;

            if (LaunchAfterInstallCheck.IsChecked == true)
            {
                LaunchInstalledApp();
            }
        }
        catch (Exception ex)
        {
            InstallButton.IsEnabled = true;
            InstallProgress.Visibility = Visibility.Collapsed;
            StatusLabel.Text = "Ошибка установки: " + ex.Message;
            MessageBox.Show(this, $"Произошла ошибка при установке:\n{ex.Message}", "Ошибка установки", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static void GrantUsersModifyAccess(string folderPath)
    {
        try
        {
            // SID *S-1-5-32-545 = Users (работает на любой локализации Windows: русской, английской и т.д.)
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "icacls",
                Arguments = $"\"{folderPath}\" /grant *S-1-5-32-545:(OI)(CI)M /T /Q",
                CreateNoWindow = true,
                UseShellExecute = false
            });
            proc?.WaitForExit(5000);
        }
        catch { }
    }

    private static void ExtractResource(Assembly assembly, string resourceName, string targetPath, bool required)
    {
        var name = assembly.GetManifestResourceNames()
            .FirstOrDefault(r => r.Equals(resourceName, StringComparison.OrdinalIgnoreCase) ||
                                 r.EndsWith("." + resourceName, StringComparison.OrdinalIgnoreCase) ||
                                 r.EndsWith(resourceName, StringComparison.OrdinalIgnoreCase));

        if (name == null)
        {
            if (required)
                throw new InvalidOperationException($"Внутренний ресурс {resourceName} не найден в установщике.");
            return;
        }

        var parentDir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        var tempPath = targetPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"Не удалось открыть поток ресурса {resourceName}."))
            using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.CopyTo(fileStream);
            }

            Exception? lastErr = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    File.Move(tempPath, targetPath, overwrite: true);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    lastErr = ex;
                    Thread.Sleep(300);
                }
            }
            if (lastErr != null) throw lastErr;
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    public static void SaveInitialSettings(string installDir, string gameDir)
    {
        var appDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KSLauncher");
        var appDataSettings = Path.Combine(appDataDir, "launcher-settings.json");

        JsonObject settingsNode;
        if (File.Exists(appDataSettings))
        {
            try
            {
                settingsNode = JsonNode.Parse(File.ReadAllText(appDataSettings))?.AsObject() ?? new JsonObject();
            }
            catch
            {
                settingsNode = CreateDefaultSettingsNode();
            }
        }
        else
        {
            settingsNode = CreateDefaultSettingsNode();
        }

        settingsNode["GameDirectory"] = gameDir;
        if (settingsNode["ElyWorkerUrl"] == null)
            settingsNode["ElyWorkerUrl"] = "https://kslauncher-api.nerck522.workers.dev/";

        var json = settingsNode.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

        try
        {
            File.WriteAllText(Path.Combine(installDir, "launcher-settings.json"), json);
        }
        catch { }

        try
        {
            Directory.CreateDirectory(appDataDir);
            File.WriteAllText(appDataSettings, json);
        }
        catch { }
    }

    private static JsonObject CreateDefaultSettingsNode() => new()
    {
        ["BackgroundPath"] = null,
        ["IncludeSnapshots"] = false,
        ["AccentColor"] = "#9333EA",
        ["GradientAccent"] = true,
        ["BackgroundDim"] = 0.70,
        ["SecondaryAccentColor"] = "#06B6D4",
        ["GameLanguage"] = "ru",
        ["JavaPath"] = null,
        ["ElyWorkerUrl"] = "https://kslauncher-api.nerck522.workers.dev/",
        ["PanelOpacity"] = 0.85
    };

    private static void CreateShortcut(string shortcutPath, string targetPath, string workingDirectory, string description)
    {
        try
        {
            var dir = Path.GetDirectoryName(shortcutPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType != null)
            {
                dynamic shell = Activator.CreateInstance(shellType)!;
                var shortcut = shell.CreateShortcut(shortcutPath);
                shortcut.TargetPath = targetPath;
                shortcut.WorkingDirectory = workingDirectory;
                shortcut.Description = description;
                shortcut.IconLocation = targetPath + ",0";
                shortcut.Save();
            }
        }
        catch { }
    }

    private void LaunchApp_Click(object sender, RoutedEventArgs e)
    {
        LaunchInstalledApp();
        Close();
    }

    private void LaunchInstalledApp()
    {
        try
        {
            if (File.Exists(_installedExePath))
            {
                Process.Start(new ProcessStartInfo(_installedExePath)
                {
                    WorkingDirectory = Path.GetDirectoryName(_installedExePath),
                    UseShellExecute = true
                });
            }
            else
            {
                MessageBox.Show(this, $"Не найден файл лаунчера:\n{_installedExePath}", "Запуск", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Установлено успешно, но не удалось запустить лаунчер автоматически:\n{ex.Message}\n\nЗапустите файл вручную:\n{_installedExePath}", "Запуск", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
