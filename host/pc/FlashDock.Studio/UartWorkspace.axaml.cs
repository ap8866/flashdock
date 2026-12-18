using Avalonia.Controls;
using Avalonia.Interactivity;
using FlashDock.Studio.Serial;
using System.Collections.ObjectModel;
using System.ComponentModel;

namespace FlashDock.Studio;

public partial class UartWorkspace : UserControl
{
    private sealed class Channel(int id, DeviceManager view) : INotifyPropertyChanged
    {
        public DeviceManager View { get; } = view;
        public string Title => $"Channel {id}    /    {View.ConnectionLabel}";
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Refresh() => PropertyChanged?.Invoke(this, new(nameof(Title)));
    }

    private readonly ObservableCollection<Channel> channels = [];
    private readonly Dictionary<Channel, Window> detached = [];
    private IEnumerable<Channel> All => channels.Concat(detached.Keys);
    private bool shuttingDown;
    private int next;
    private bool showing;
    public DeviceManager Selected => (DeviceManager)CurrentView.Content!;
    public Func<ISerialBackend> CreateBackend { get; set; } = () => new SerialBackend();
    internal event Action<string>? BadgeChanged;
    internal Func<string> EditorText { get; set; } = () => "";

    public UartWorkspace()
    {
        InitializeComponent();
        Channels.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(Channel.Title));
        Channels.ItemsSource = channels;
        AddChannel();
    }

    private void AddClick(object? sender, RoutedEventArgs e) => AddChannel();

    private void AddChannel()
    {
        if (All.Count() >= 8) return;
        var view = new DeviceManager { Backend = CreateBackend() };
        var channel = new Channel(++next, view);
        view.Reserved = name => All.Any(c => c != channel &&
            string.Equals(c.View.OwnedPort, name, StringComparison.OrdinalIgnoreCase));
        view.EditorText = () => EditorText();
        view.StateChanged += () =>
        {
            if (shuttingDown) return;
            channel.Refresh();
            if (detached.TryGetValue(channel, out var pop)) pop.Title = "FlashDock Studio   /   " + channel.Title;
            UpdateBadge();
        };
        channels.Add(channel);
        Channels.SelectedItem = channel;
    }

    private void PopClick(object? sender, RoutedEventArgs e)
    {
        if (channels.Count < 2 || Channels.SelectedItem is not Channel item ||
            TopLevel.GetTopLevel(this) is not Window parent) return;
        // Move the existing view. Never recreate the reader or transfer a COM handle.
        Channels.SelectedItem = channels.First(c => c != item);
        CurrentView.UpdateLayout();
        channels.Remove(item);
        var host = new Border { Padding = new Avalonia.Thickness(14), Child = item.View };
        var pop = new Window
        {
            Content = host, Width = 990, Height = 750, MinWidth = 845, MinHeight = 560,
            Background = parent.Background, Foreground = parent.Foreground,
            Title = "FlashDock Studio   /   " + item.Title,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        detached.Add(item, pop);
        pop.Closed += (_, _) =>
        {
            host.Child = null;
            detached.Remove(item);
            if (shuttingDown) return;
            item.View.SetPageVisible(false);
            channels.Add(item);
            Channels.SelectedItem = item;
            UpdateBadge();
        };
        item.View.SetPageVisible(true);
        pop.Show(parent);
        UpdateBadge();
    }

    private void RemoveClick(object? sender, RoutedEventArgs e)
    {
        if (Channels.SelectedItem is not Channel item || channels.Count <= 1 || item.View.OwnedPort != null) return;
        var index = Channels.SelectedIndex;
        item.View.Shutdown();
        channels.Remove(item);
        Channels.SelectedIndex = Math.Min(index, channels.Count - 1);
    }

    private void SwitchChannel(object? sender, SelectionChangedEventArgs e)
    {
        if (Channels.SelectedItem is not Channel channel) return;
        if (CurrentView.Content is DeviceManager old) old.SetPageVisible(false);
        CurrentView.Content = channel.View;
        channel.View.SetPageVisible(showing);
        UpdateBadge();
    }

    private void UpdateBadge()
    {
        AddButton.IsEnabled = All.Count() < 8;
        PopButton.IsEnabled = channels.Count > 1;
        RemoveButton.IsEnabled = channels.Count > 1 && Selected.OwnedPort == null;
        var open = All.Count(c => c.View.OwnedPort != null);
        int armed = All.Count(c => c.View.Armed || c.View.Repeating);
        BadgeChanged?.Invoke(armed > 0 ? $"{open} open · {armed} armed" : open > 0 ? (open == 1 ? "1 port active" : $"{open} ports active") : "Disconnected");
    }

    internal void SetPageVisible(bool visible)
    {
        showing = IsVisible = visible;
        Selected.SetPageVisible(visible);
    }

    internal void Shutdown()
    {
        shuttingDown = true;
        foreach (var channel in All.ToArray()) channel.View.Shutdown();
        foreach (var pop in detached.Values.ToArray()) pop.Close();
    }
}
