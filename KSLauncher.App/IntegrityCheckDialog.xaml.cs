using System.Windows;
using System.Windows.Input;
using KSLauncher.App.Services;

namespace KSLauncher.App;

public partial class IntegrityCheckDialog : Window
{
    private readonly MinecraftService _minecraft;
    private readonly GameInstanceInfo _instance;
    private readonly string _lang;
    private IntegrityReport? _report;
    private CancellationTokenSource? _cts;

    public bool AnyDownloaded { get; private set; }

    public IntegrityCheckDialog(MinecraftService minecraft, GameInstanceInfo instance, string lang)
    {
        InitializeComponent();
        _minecraft = minecraft;
        _instance = instance;
        _lang = lang;

        if (Application.Current?.MainWindow is { } owner)
        {
            foreach (var key in new[] { "Accent", "SurfaceBorder" })
            {
                if (owner.Resources[key] != null)
                    Resources[key] = owner.Resources[key];
            }
        }

        InstanceInfoText.Text = LocalizationService.T(_lang,
            $"Сборка: {_instance.Name} ({_instance.Version} · {_instance.Loader})",
            $"Build: {_instance.Name} ({_instance.Version} · {_instance.Loader})");
        DialogTitleText.Text = LocalizationService.T(_lang, "Проверка целостности файлов", "File Integrity Check");
        SummaryTitleText.Text = LocalizationService.T(_lang, "РЕЗУЛЬТАТ ПРОВЕРКИ:", "CHECK RESULT:");
        OkSubtext.Text = LocalizationService.T(_lang,
            "Все библиотеки (включая OpenAL), нативные DLL, клиент и ресурсы не повреждены и готовы к запуску.",
            "All libraries (including OpenAL), native DLLs, client and assets passed verification and are ready to launch.");
        CloseButton.Content = LocalizationService.T(_lang, "Закрыть", "Close");
        RecheckButton.Content = LocalizationService.T(_lang, "🔄 Проверить заново", "🔄 Re-check");
        DownloadButton.Content = LocalizationService.T(_lang, "⬇   Скачать недостающие файлы", "⬇   Download Missing Files");

        Loaded += async (_, _) => await RunCheckAsync();
        Closed += (_, _) => { try { _cts?.Cancel(); } catch { } };
    }

    private async Task RunCheckAsync()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        SetBusy(true);
        OkBanner.Visibility = Visibility.Collapsed;
        IssuesList.Visibility = Visibility.Visible;
        IssuesList.ItemsSource = null;
        DownloadButton.IsEnabled = false;
        DownloadProgress.Visibility = Visibility.Visible;
        DownloadProgress.IsIndeterminate = true;
        SummaryText.Text = LocalizationService.T(_lang,
            "Сканирую файлы игры, библиотеки (OpenAL, LWJGL) и контрольные суммы SHA-1...",
            "Scanning game files, libraries (OpenAL, LWJGL) and SHA-1 checksums...");

        try
        {
            _report = await _minecraft.CheckIntegrityAsync(
                _instance.FolderPath,
                _instance.Name,
                _instance.Version,
                _instance.Loader,
                msg => Dispatcher.Invoke(() => ProgressStatusText.Text = msg),
                ct);

            DownloadProgress.IsIndeterminate = false;
            DownloadProgress.Value = 100;

            if (_report.Issues.Count == 0)
            {
                IssuesList.Visibility = Visibility.Collapsed;
                OkBanner.Visibility = Visibility.Visible;
                DownloadButton.IsEnabled = false;
                SummaryText.Text = LocalizationService.T(_lang,
                    $"Проверено файлов: {_report.TotalChecked}. Недостающих или повреждённых файлов не найдено!",
                    $"Checked {_report.TotalChecked} files. No missing or corrupted files found!");
                ProgressStatusText.Text = LocalizationService.T(_lang, "Целостность 100%.", "100% integrity.");
            }
            else
            {
                OkBanner.Visibility = Visibility.Collapsed;
                IssuesList.Visibility = Visibility.Visible;
                IssuesList.ItemsSource = _report.Issues;
                DownloadButton.IsEnabled = true;

                bool hasOpenAl = _report.Issues.Any(i =>
                    i.FileName.Contains("openal", StringComparison.OrdinalIgnoreCase) ||
                    i.RelativePath.Contains("openal", StringComparison.OrdinalIgnoreCase));
                SummaryText.Text = hasOpenAl
                    ? LocalizationService.T(_lang,
                        $"Проверено файлов: {_report.TotalChecked}. Найдено недостающих/повреждённых: {_report.Issues.Count} (в том числе OpenAL!). Нажмите «Скачать недостающие файлы».",
                        $"Checked {_report.TotalChecked} files. Missing/corrupted: {_report.Issues.Count} (including OpenAL!). Click «Download Missing Files».")
                    : LocalizationService.T(_lang,
                        $"Проверено файлов: {_report.TotalChecked}. Найдено недостающих или повреждённых файлов: {_report.Issues.Count}. Нажмите «Скачать недостающие файлы».",
                        $"Checked {_report.TotalChecked} files. Missing or corrupted files: {_report.Issues.Count}. Click «Download Missing Files».");
                ProgressStatusText.Text = LocalizationService.T(_lang,
                    $"Готово к загрузке: {_report.Issues.Count} файл(ов) (с резервными зеркалами).",
                    $"Ready to download: {_report.Issues.Count} file(s) with mirror fallback.");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            DownloadProgress.IsIndeterminate = false;
            SummaryText.Text = LocalizationService.T(_lang,
                $"Ошибка при проверке файлов: {ex.Message}",
                $"Integrity check failed: {ex.Message}");
            ProgressStatusText.Text = ex.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void DownloadMissing_Click(object sender, RoutedEventArgs e)
    {
        if (_report == null || _report.Issues.Count == 0) return;

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        SetBusy(true);
        DownloadButton.IsEnabled = false;
        DownloadProgress.Visibility = Visibility.Visible;
        DownloadProgress.IsIndeterminate = false;
        DownloadProgress.Value = 0;

        try
        {
            var (fixedCount, failed) = await _minecraft.DownloadMissingFilesAsync(
                _report,
                _instance.FolderPath,
                (msg, pct) => Dispatcher.Invoke(() =>
                {
                    ProgressStatusText.Text = msg;
                    DownloadProgress.Value = pct;
                }),
                ct);

            if (fixedCount > 0)
                AnyDownloaded = true;

            await RunCheckAsync();

            if (failed.Count > 0)
            {
                ConfirmDialog.ShowInfo(this,
                    LocalizationService.T(_lang, "Частично восстановлено", "Partially Restored"),
                    LocalizationService.T(_lang,
                        $"Восстановлено файлов: {fixedCount}. Не удалось скачать ({failed.Count}):\n• {string.Join("\n• ", failed.Take(8))}",
                        $"Restored files: {fixedCount}. Failed ({failed.Count}):\n• {string.Join("\n• ", failed.Take(8))}"));
            }
            else if (_report?.Issues.Count == 0)
            {
                ProgressStatusText.Text = LocalizationService.T(_lang,
                    $"Успешно скачано и проверено файлов: {fixedCount}!",
                    $"Successfully downloaded and verified {fixedCount} files!");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ConfirmDialog.ShowError(this,
                LocalizationService.T(_lang, "Ошибка загрузки", "Download Error"),
                ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void Recheck_Click(object sender, RoutedEventArgs e) => await RunCheckAsync();

    private void SetBusy(bool busy)
    {
        RecheckButton.IsEnabled = !busy;
        if (busy) DownloadButton.IsEnabled = false;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
