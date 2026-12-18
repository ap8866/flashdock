using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media;
using FlashDock.Core;

namespace FlashDock.Studio;

public record LayoutRow(ByteLayout Byte)
{
    public string Match => Byte.Token == "??" ? "Any" : "Exact";
    public string Scale => Byte.Scale is { } scale
        ? $"{scale.ToString("G29", CultureInfo.InvariantCulture)} {Byte.Unit}".TrimEnd() : "";
}

public partial class DecoderInspector : UserControl
{
    internal Protocol? CheckedDraft { get; private set; }

    public DecoderInspector() => InitializeComponent();

    internal void InvalidateDraft()
    {
        CheckedDraft = null;
        Messages.ItemsSource = null;
        LayoutRows.ItemsSource = null;
        Report.Foreground = Brushes.DarkSlateGray;
        Report.Text = "Draft edited. Choose Check draft to refresh the byte layout.";
    }

    internal void CheckDraft(string json)
    {
        if (CheckedDraft?.Json == json) return;
        InvalidateDraft();
        try
        {
            var protocol = Protocol.Parse(json);
            CheckedDraft = protocol;
            Messages.ItemsSource = protocol.MessageNames.ToArray();
            Messages.SelectedIndex = 0;
            Report.Text = $"Valid v1   ·   {protocol.Name}   ·   {Messages.ItemCount} messages   ·   {protocol.SizeLabel}";
            Report.Foreground = Brushes.DarkGreen;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException)
        {
            Report.Foreground = Brushes.Firebrick;
            Report.Text = ex.Message;
        }
    }

    private void MessageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (CheckedDraft != null && Messages.SelectedIndex >= 0)
            LayoutRows.ItemsSource = CheckedDraft.Layout(Messages.SelectedIndex).Select(b => new LayoutRow(b)).ToArray();
    }
}
