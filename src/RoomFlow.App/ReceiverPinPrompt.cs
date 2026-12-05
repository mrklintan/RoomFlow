using System.Windows;
using System.Windows.Input;
using Wpf = System.Windows.Controls;
using RoomFlow.Core;

namespace RoomFlow.App;

public sealed class ReceiverPinPrompt : IReceiverPinPrompt
{
    public async Task<string?> RequestAsync(string receiverDisplayName, CancellationToken cancellationToken)
    {
        var application = System.Windows.Application.Current;
        if (application is null || application.Dispatcher.HasShutdownStarted) return null;
        return await application.Dispatcher.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dialog = new Window { Title = "Authorize receiver", Width = 440, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = application.MainWindow, ShowInTaskbar = false };
            var panel = new Wpf.StackPanel { Margin = new Thickness(24) };
            panel.Children.Add(new Wpf.TextBlock { Text = receiverDisplayName, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new Wpf.TextBlock { Text = "Enter the numeric PIN or setup code requested by this receiver. RoomFlow will keep the existing stereo pair.",
                Margin = new Thickness(0, 12, 0, 16), TextWrapping = TextWrapping.Wrap });
            var pinEntry = new Wpf.TextBox { FontSize = 20, MaxLength = 16, Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 20) };
            System.Windows.Automation.AutomationProperties.SetName(pinEntry, "Receiver authorization PIN");
            panel.Children.Add(pinEntry);
            var buttons = new Wpf.StackPanel { Orientation = Wpf.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
            var cancel = new Wpf.Button { Content = "Cancel", IsCancel = true, MinWidth = 90 };
            var authorize = new Wpf.Button { Content = "Authorize", IsDefault = true, MinWidth = 100, Margin = new Thickness(10, 0, 0, 0) };
            authorize.Click += (_, _) =>
            {
                string pin = pinEntry.Text.Trim();
                if (pin.Length <= 16 && pin.All(c => char.IsAsciiDigit(c) || c == '-') && pin.Count(char.IsAsciiDigit) is >= 4 and <= 8)
                    dialog.DialogResult = true;
                else pinEntry.SelectAll();
            };
            buttons.Children.Add(cancel); buttons.Children.Add(authorize); panel.Children.Add(buttons); dialog.Content = panel;
            dialog.Loaded += (_, _) => { pinEntry.Focus(); Keyboard.Focus(pinEntry); };
            using var registration = cancellationToken.Register(() => application.Dispatcher.BeginInvoke(new Action(() =>
            { if (dialog.IsVisible) dialog.DialogResult = false; })));
            string? result = null;
            dialog.Closed += (_, _) => { result = dialog.DialogResult == true ? pinEntry.Text.Trim() : null; pinEntry.Clear(); };
            try { _ = dialog.ShowDialog(); return result; }
            finally { pinEntry.Clear(); }
        }).Task.ConfigureAwait(false);
    }
}
