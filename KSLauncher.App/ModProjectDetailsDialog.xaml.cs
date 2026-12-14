using System.Windows;
using KSLauncher.App.Services;

namespace KSLauncher.App;

public sealed record ModVersionEntry(string Id, string Version, string FileName, string Compatibility, string Published, long Downloads);

public partial class ModProjectDetailsDialog : Window
{
    public ModVersionEntry? SelectedVersion => VersionsList.SelectedItem as ModVersionEntry;

    public ModProjectDetailsDialog(UnifiedModItem project, IReadOnlyList<ModVersionEntry> versions)
    {
        InitializeComponent();
        ProjectTitleText.Text = project.Title;
        ProjectDescriptionText.Text = string.IsNullOrWhiteSpace(project.Description) ? "Описание для этого проекта пока не добавлено." : project.Description;
        PlatformText.Text = project.Platform;
        PlatformText.Foreground = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(project.PlatformColor));
        VersionsList.ItemsSource = versions;
        VersionsList.SelectedIndex = versions.Count > 0 ? 0 : -1;
        VersionsCountText.Text = versions.Count switch { 1 => "1 вариант", 2 or 3 or 4 => $"{versions.Count} варианта", _ => $"{versions.Count} вариантов" };
        InstallSelectedButton.IsEnabled = versions.Count > 0;
        SelectionHintText.Text = versions.Count > 0 ? "Выбрана наиболее свежая совместимая версия" : "Совместимых версий не найдено";
    }

    private void InstallSelected_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedVersion is null) return;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
