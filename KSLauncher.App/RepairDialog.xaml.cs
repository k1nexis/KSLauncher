using System.Windows;
using System.Windows.Input;

namespace KSLauncher.App;

public partial class RepairDialog : Window
{
    public string SelectedAction => RepairActionBox.SelectedItem?.ToString() ?? "Восстановить файлы игры и библиотеки";

    public RepairDialog(string instanceName, string explanation, string logContent, IEnumerable<string>? choices = null)
    {
        InitializeComponent();
        InstanceInfoText.Text = $"Сборка: {instanceName}";
        ExplanationText.Text = explanation;
        LogTextBox.Text = logContent;
        RepairActionBox.Items.Add("Восстановить файлы игры и библиотеки");
        if (choices is not null) foreach (var choice in choices.Distinct()) RepairActionBox.Items.Add(choice);
        RepairActionBox.SelectedIndex = 0;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(LogTextBox.Text);
            MessageBox.Show(this, "Лог ошибки скопирован в буфер обмена!", "Скопировано", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch { }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Repair_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
