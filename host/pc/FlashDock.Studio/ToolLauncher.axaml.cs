using Avalonia.Controls;
using Avalonia.Interactivity;

namespace FlashDock.Studio;

public record ToolEntry(string Icon, string Title, string Description, string Help, string ActionLabel, Action Open)
{
    public string InfoLabel => $"About {Title}";
}

public partial class ToolLauncher : UserControl
{
    internal event Action? DevicesRequested;
    internal event Action? I2cRequested;

    public ToolLauncher()
    {
        InitializeComponent();
        Catalogue.ItemsSource = new ToolEntry[]
        {
            new("RX", "UART analyser", "Monitor live ports, review recordings and configure protocol decoders.",
                "Choose Live to connect COM ports. Add a channel and choose Open in window to compare ports. Recording replays saved data locally. Protocol configuration lets you edit and check JSON. Repeat and armed replies continue while hidden. Disconnect to stop output and release the port.",
                "Open UART", () => DevicesRequested?.Invoke()),
            new("I²C", "I²C analyser", "Decode SCL and SDA captures, scan a simulated bus and inspect register transfers.",
                "Open an offline logic CSV or try the simulated thermometer and memory. Select a transfer to see the clock, data and acknowledgements. A final NACK from the controller ends a normal read. Simulation never connects to a board.",
                "Open I²C", () => I2cRequested?.Invoke())
        };
    }

    private void OpenTool(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ToolEntry tool }) tool.Open();
    }
}
