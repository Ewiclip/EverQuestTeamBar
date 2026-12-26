using W = System.Windows;
using C = System.Windows.Controls;
using I = System.Windows.Input;

namespace TeamBar;

public partial class GameViewSwapButtonAppearance : C.UserControl
{
    private bool loading;
    private string committedText = "";
    private const string exampleText = "Swap to {character}";
    private string sampleCharacter = "Character";
    internal string SampleCharacter
    {
        get => sampleCharacter;
        set
        {
            sampleCharacter = string.IsNullOrWhiteSpace(value) ? "Character" : value.Trim();
            RefreshSamples();
        }
    }
    internal event EventHandler? Changed;
    internal GameViewSwapButtonStyle ButtonStyle => StylePicker.SelectedValue is GameViewSwapButtonStyle style
        ? style : GameViewSwapButtonStyle.CharacterName;
    internal string ButtonText => LabelField.Text.Trim();

    public GameViewSwapButtonAppearance()
    {
        InitializeComponent();
        ByName.Tag = GameViewSwapButtonStyle.CharacterName;
        ByIcon.Tag = GameViewSwapButtonStyle.Icon;
        ByText.Tag = GameViewSwapButtonStyle.CustomText;
        LabelField.MaxLength = GameViewLayout.MaxSwapButtonTextLength;
        Load(GameViewSwapButtonStyle.CharacterName, "");
    }

    internal void Load(GameViewSwapButtonStyle style, string text)
    {
        loading = true;
        try
        {
            StylePicker.SelectedValue = style;
            LabelField.Text = committedText = text;
            ShowTextOptions();
        }
        finally { loading = false; }
    }

    private void ShowTextOptions()
    {
        TextOptions.Visibility = ButtonStyle == GameViewSwapButtonStyle.CustomText ? W.Visibility.Visible : W.Visibility.Collapsed;
        RefreshSamples();
    }

    private void RefreshSamples()
    {
        NameSample.ToolTip = NameSample.Text = SampleCharacter;
        string template = ButtonText.Length != 0 ? ButtonText :
            ButtonStyle == GameViewSwapButtonStyle.CustomText ? "{character}" : exampleText;
        CustomSample.Text = template.Replace("{character}", SampleCharacter, StringComparison.OrdinalIgnoreCase);
        CustomSample.ToolTip = CustomSample.Text;
    }

    private void Label_Changed(object sender, C.TextChangedEventArgs e)
    {
        if (!loading && LabelField != null) RefreshSamples();
    }

    private void Style_Changed(object sender, C.SelectionChangedEventArgs e)
    {
        if (loading || TextOptions is null || StylePicker.SelectedIndex < 0) return;
        if (ButtonStyle == GameViewSwapButtonStyle.CustomText && ButtonText.Length == 0)
            LabelField.Text = exampleText;
        committedText = ButtonText;
        ShowTextOptions();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void CommitLabel()
    {
        if (loading || ButtonText == committedText) return;
        committedText = ButtonText;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Label_KeyDown(object sender, I.KeyEventArgs e)
    {
        if (e.Key != I.Key.Enter) return;
        e.Handled = true;
        CommitLabel();
    }

    private void Label_LostKeyboardFocus(object sender, I.KeyboardFocusChangedEventArgs e) => CommitLabel();
}
