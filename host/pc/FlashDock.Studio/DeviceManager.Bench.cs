using Avalonia.Controls;
using Avalonia.Interactivity;

namespace FlashDock.Studio;

public partial class DeviceManager
{
    internal GpioMonitor? GpioView { get; private set; }

    internal InstrumentWindow? Instruments { get; private set; }

    private async void OpenInstruments(object? sender, RoutedEventArgs e)
    {
        if (!Ready || !MonitorOptions.IsVisible || !BenchPanel.IsEnabled) return;
        var session = owner!;
        BenchPanel.IsEnabled = false;
        try
        {
            if (Armed || Repeating) throw new InvalidOperationException("Disable automatic replies and repeat first.");
            var status = await buffer.Bench.Request(buffer,7,[],session.Token);
            if (session != owner || !Ready) return;
            Serial.BenchClient.DescribeStatus(status,true);
            if (status[2] != 0 || status[3] != 4)
                throw new InvalidOperationException("Install STM32 bench v0.4.x for instruments.");
            var link = new Serial.InstrumentClient(buffer);
            var info = await link.Request([0],session.Token);
            if (session != owner || !Ready) return;
            Instruments = new InstrumentWindow();
            UpdateActions();
            BenchStatus.Text = "Instruments open. Close the window to resume bench commands.";
            await Instruments.Open(link,OwnedPort!,info.Fixture,session.Token);
            if (session == owner && Ready) BenchStatus.Text = "Instrument window closed.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (session == owner) BenchStatus.Text = ex is TimeoutException ?
                "No reply. Check STM32 firmware and port." : ex.Message;
        }
        finally
        {
            if (session == owner)
            {
                Instruments = null;
                BenchPanel.IsEnabled = true;
                UpdateActions();
            }
        }
    }

    private async void OpenGpio(object? sender, RoutedEventArgs e)
    {
        if (!Ready || !BenchActions.IsVisible || !BenchPanel.IsEnabled || GpioView != null) return;
        var session = owner!;
        bool stm = MonitorOptions.IsVisible;
        BenchPanel.IsEnabled = false;
        try
        {
            if (Armed || Repeating) throw new InvalidOperationException("Disable automatic replies and repeat first.");
            var status = await buffer.Bench.Request(buffer,7,[],session.Token);
            if (session != owner || !Ready) return;
            Serial.BenchClient.DescribeStatus(status,stm);
            if ((status[5] & 0x80)==0)
                throw new InvalidOperationException("GPIO needs bench firmware v0.3.0 or later.");
            var view = new GpioMonitor();
            GpioView = view;
            BenchStatus.Text = "GPIO monitor open. Close it to resume bench commands.";
            view.Show();
            await view.Monitor(buffer,stm,OwnedPort!,session.Token);
            if (session == owner && Ready) BenchStatus.Text = "GPIO monitoring stopped.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (session == owner) BenchStatus.Text = ex is TimeoutException ?
                "No reply. Check the port and bench firmware." : ex.Message;
        }
        finally
        {
            if (session == owner)
            {
                GpioView = null;
                BenchPanel.IsEnabled = true;
            }
        }
    }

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
