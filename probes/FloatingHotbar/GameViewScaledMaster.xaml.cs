using System.ComponentModel;
using W = System.Windows;
using C = System.Windows.Controls;

namespace TeamBar;

internal enum GameViewScalingMode { Preserve, Match, Custom, Native }

public partial class GameViewScaledMaster : C.UserControl, INotifyPropertyChanged
{
    private sealed record Choice(GameViewScalingMode Mode, string Label, string Description)
    {
        public bool Preserve => Mode == GameViewScalingMode.Preserve;
        public string Group => Mode is GameViewScalingMode.Match or GameViewScalingMode.Custom ? "Advanced" : "Primary";
        public string Hint => Mode is GameViewScalingMode.Preserve or GameViewScalingMode.Custom
            ? "Requires windowed EQ and a connected sender." : Description;
    }
    private bool loading;
    private EqUiLayoutBinding[]? bindings;
    internal Func<GameViewClientResolution[]>? CurrentClients { get; set; }
    internal GameViewResolution? Value { get; private set; }
    internal bool PreserveCurrentUi { get; private set; }
    public bool MaintainAspectRatio { get; private set; } = true;
    internal bool MatchMasterResolution { get; private set; }
    internal bool Scaled => PreserveCurrentUi || Value is not null;
    internal GameViewScalingMode Mode => PreserveCurrentUi ? GameViewScalingMode.Preserve :
        Value != null ? GameViewScalingMode.Custom :
        MatchMasterResolution ? GameViewScalingMode.Match : GameViewScalingMode.Native;
    public bool FixedPreviewHint => Mode == GameViewScalingMode.Match;
    public bool ResizesWindows => !PreserveCurrentUi && !MatchMasterResolution;
    public event PropertyChangedEventHandler? PropertyChanged;
    internal event EventHandler? Changed;
    private bool advancedOpen;
    public bool AdvancedOpen
    {
        get => advancedOpen;
        set
        {
            if (advancedOpen == value) return;
            advancedOpen = value;
            RefreshAdvanced();
        }
    }

    public string AdvancedLabel => (advancedOpen, Mode) switch
    {
        (false, GameViewScalingMode.Match) => "Advanced · Match master",
        (false, GameViewScalingMode.Custom) => $"Advanced · Custom {Value}",
        _ => "Advanced scaling"
    };

    private void RefreshAdvanced()
    {
        CustomOptions.Visibility = AdvancedOpen && Value != null ? W.Visibility.Visible : W.Visibility.Collapsed;
        PropertyChanged?.Invoke(this, new(nameof(AdvancedOpen)));
        PropertyChanged?.Invoke(this, new(nameof(AdvancedLabel)));
    }

    public GameViewScaledMaster()
    {
        InitializeComponent();
        ModePicker.ItemsSource = new Choice[]
        {
            new(GameViewScalingMode.Preserve, "Preserve current UI", "Keep each character’s current EQ resolution."),
            new(GameViewScalingMode.Native, "Resize EQ windows", "EQ may move UI panels to fit each slot."),
            new(GameViewScalingMode.Match, "Match master", "Scale other views from the master slot."),
            new(GameViewScalingMode.Custom, "Custom resolution", "Choose a resolution for the starred slot.")
        };
        ModePicker.Items.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(Choice.Group)));
        Load(true, false, null, null);
    }

    internal void Load(bool preserve, bool match, GameViewResolution? value, EqUiLayoutBinding[]? assigned,
        bool maintainAspectRatio = true)
    {
        var previous = Mode;
        bindings = assigned;
        PreserveCurrentUi = preserve;
        MaintainAspectRatio = maintainAspectRatio;
        MatchMasterResolution = match;
        Value = value;
        loading = true;
        try
        {
            ModePicker.SelectedValue = Mode;
            AllScreens.IsChecked = match;
            Resolution.Content = value is null ? "" : $"{value}  ›";
            if (Mode != previous) advancedOpen = Mode is GameViewScalingMode.Match or GameViewScalingMode.Custom;
            RefreshAdvanced();
        }
        finally { loading = false; }
        PropertyChanged?.Invoke(this, new(nameof(FixedPreviewHint)));
        PropertyChanged?.Invoke(this, new(nameof(ResizesWindows)));
        PropertyChanged?.Invoke(this, new(nameof(MaintainAspectRatio)));
    }

    private void Commit(bool preserve, bool match, GameViewResolution? value)
    {
        if (PreserveCurrentUi == preserve && MatchMasterResolution == match && Value == value) return;
        Load(preserve, match, value, bindings, MaintainAspectRatio);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Mode_Changed(object sender, C.SelectionChangedEventArgs e)
    {
        if (loading || ModePicker.SelectedItem is not Choice choice || choice.Mode == Mode) return;
        var mode = choice.Mode;
        if (mode == GameViewScalingMode.Custom)
        {
            // Leave the running layout untouched until the user accepts a size.
            Choose_Click(sender, e);
            if (Value is null) Load(PreserveCurrentUi, MatchMasterResolution, null, bindings, MaintainAspectRatio);
            return;
        }
        Commit(mode == GameViewScalingMode.Preserve, mode == GameViewScalingMode.Match, null);
    }

    private void Aspect_Click(object sender, W.RoutedEventArgs e)
    {
        if (loading || !PreserveCurrentUi || sender is not C.CheckBox box) return;
        MaintainAspectRatio = box.IsChecked == true;
        PropertyChanged?.Invoke(this, new(nameof(MaintainAspectRatio)));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void AllScreens_Click(object sender, W.RoutedEventArgs e) =>
        Commit(false, AllScreens.IsChecked == true, Value);

    internal void ChooseResolution(GameViewResolution resolution) =>
        Commit(false, Value is null || MatchMasterResolution, resolution);

    private void Choose_Click(object sender, W.RoutedEventArgs e)
    {
        var owner = W.Window.GetWindow(this);
        if (owner is null) return;
        var picker = new GameViewResolutionWindow(owner, Value, bindings, clients: CurrentClients?.Invoke());
        if (picker.ShowDialog() == true && picker.Chosen is { } chosen) ChooseResolution(chosen);
    }
}
