using Avalonia.Controls;
using Avalonia.Interactivity;
using FlashDock.Core;

namespace FlashDock.Studio;

public record ToolEntry(string Icon, string Title, string Description, string Help, string ActionLabel, Action Open)
{
    public string InfoLabel => $"About {Title}";
}

public partial class ToolLauncher : UserControl
{
    internal event Action? LabRequested;
    internal event Action? DevicesRequested;
    internal event Action? I2cRequested;
    internal event Action<string>? BusRequested;

    public ToolLauncher()
    {
        InitializeComponent();
        var tools = new List<ToolEntry>
        {
            new("RX", "UART analyser", "Monitor live ports, review recordings and configure protocol decoders.",
                "Choose Live to connect COM ports. Add a channel and choose Open in window to compare ports. Recording replays saved data locally. Protocol configuration lets you edit and check JSON. Repeat and armed replies continue while hidden. Disconnect to stop output and release the port.",
                "Open UART", () => DevicesRequested?.Invoke()),
            new("V", "Signal lab", "Generate waveforms, trigger on logic edges and test motor feedback with JSON sequences.",
                "Choose a simulated source. Use Single to sample the edited settings or Run to scroll the scope. Click two points to measure time. Test sequence runs JSON checks. Inspect a result and export its samples as CSV. No physical pins are used.",
                "Open lab", () => LabRequested?.Invoke()),
            new("I²C", "I²C analyser", "Stream register traffic, replay recordings and inspect SCL and SDA signals.",
                "Choose Live capture for streaming, JSON replies and replay. Signals & registers opens the logic CSV and virtual devices. Select a transfer to see the clock, data and acknowledgements. A final NACK from the controller ends a normal read. Simulation never connects to a board.",
                "Open I²C", () => I2cRequested?.Invoke())
        };
        foreach (var bus in BusProfile.All.Where(b => b.Id is not ("i2c" or "can-fd" or "modbus-tcp")))
        {
            string title = bus.Id switch { "can" => "CAN / CAN FD", "modbus-rtu" => "Modbus RTU / TCP", _ => bus.Name };
            string action = bus.Id == "modbus-rtu" ? "Modbus" : bus.Name;
            string detail = bus.Id switch
            {
                "ble" => "Simulate GATT values or capture legacy advertisements with the nRF5340 DK observer.",
                "can" => "Inspect classic CAN and FD frames, identifiers and payload sizes.",
                "modbus-rtu" => "Inspect RTU checksums, TCP transaction IDs and Modbus functions.",
                _ => bus.Description
            };
            tools.Add(new(bus.Icon,title + " analyser",detail,
                bus.Id == "ble" ? detail + " Open Advertising sniffer for passive, address-filtered reports or a local demo. GATT values uses software streams only." :
                detail + " Use the simulator or a local UDP feed. Record and replay packets, or edit the JSON protocol and explicitly arm replies. Software only. Leaving the tool stops its stream.",
                "Open " + action,() => BusRequested?.Invoke(bus.Id)));
        }
        Catalogue.ItemsSource = tools;
    }

    private void OpenTool(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ToolEntry tool }) tool.Open();
    }
}
