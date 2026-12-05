using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace Raga;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
    }

    private void Link_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Hyperlink { Tag: string target } && !string.IsNullOrWhiteSpace(target))
        {
            try
            {
                Process.Start(new ProcessStartInfo(target)
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                CopyFeedbackText.Text = $"Unable to open link: {ex.Message}";
            }
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string value } && !string.IsNullOrWhiteSpace(value))
        {
            try
            {
                Clipboard.SetText(value);
                CopyFeedbackText.Text = $"Copied to clipboard: {value}";
            }
            catch
            {
                CopyFeedbackText.Text = "Clipboard unavailable.";
            }
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
