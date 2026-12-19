using Avalonia.Controls;
using Avalonia.Interactivity;

namespace FlashDock.Studio;

public partial class DeviceManager
{
    private void BenchDecoder(object? sender, RoutedEventArgs e)
    {
        Display.SelectedIndex = (int)Serial.ByteFormat.Hex;
        Configure(DecoderExamples.Read("bench.json"));
    }

    private async void BenchClick(object? sender, RoutedEventArgs e)
    {
        if (!Ready || !BenchPanel.IsVisible || !BenchPanel.IsEnabled ||
            sender is not Button button || !byte.TryParse(button.Tag?.ToString(), out byte command)) return;
        if (command != 1 && !BenchActions.IsVisible) return;
        if (command is 5 or 6 && !MonitorOptions.IsVisible) return;
        var session = owner!;
        if (command == 1)
        {
            Display.SelectedIndex = (int)Serial.ByteFormat.Hex;
            BenchActions.IsVisible = MonitorOptions.IsVisible = false;
        }
        byte[] payload = command switch
        {
            2 => [0, 0x55, 0xA5, 0xFF],
            5 => [(byte)MonitorRate.SelectedIndex],
            _ => []
        };
        BenchPanel.IsEnabled = false;
        BenchStatus.Text = "Waiting for " + OwnedPort + "…";
        try
        {
            var response = await buffer.Bench.Request(buffer, command, payload, session.Token);
            if (owner != session || !Ready) return;
            if (command == 1 && response is [1 or 2, 1])
            {
                bool stm = response[0] == 1;
                if (stm != active!.Port.InstanceId.Contains("VID_0483", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Unexpected board ID.");
                BenchActions.IsVisible = true;
                MonitorOptions.IsVisible = stm;
                BenchStatus.Text = (stm ? "STM32H563" : "nRF5340") + " · bench v1 on " + OwnedPort;
            }
            else BenchStatus.Text = command switch
            {
                2 when response.SequenceEqual(payload) => "Echo verified · four bytes matched.",
                3 when response is [1 or 2] => "Challenge received. Check the frame log for Counter accepted if armed.",
                5 when response.SequenceEqual(payload) => payload[0] == 0 ? "LPUART1 off." :
                    $"RX acknowledged at {(payload[0] == 1 ? 9600 : 115200)} baud for 10 s.",
                6 when response is [0] => "Readback · LPUART1 off.",
                6 when response is [1 or 2] => $"Readback · RX only at {(response[0] == 1 ? 9600 : 115200)} baud.",
                7 => Serial.BenchClient.DescribeStatus(response, MonitorOptions.IsVisible),
                _ => "Unexpected response. Check the terminal."
            };
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (owner == session) BenchStatus.Text = ex is TimeoutException
                ? command == 7 ? "No status reply. Check the port and use bench firmware v0.2.0 or later."
                    : "No matching reply. Check firmware and port."
                : ex.Message;
        }
        finally { if (owner == session) BenchPanel.IsEnabled = true; }
    }
}
