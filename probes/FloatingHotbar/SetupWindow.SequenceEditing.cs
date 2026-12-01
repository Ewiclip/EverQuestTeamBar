using W = System.Windows;
using C = System.Windows.Controls;

namespace TeamBar;

public partial class SetupWindow
{
    private void SequenceTargetRequirement_Changed(object sender, C.SelectionChangedEventArgs e) => CaptureSequenceOptions();
    private void StopSequenceOnTargetChange_Changed(object sender, W.RoutedEventArgs e) => CaptureSequenceOptions();
    private void RepeatSeconds_Changed(object sender, C.TextChangedEventArgs e) => CaptureRepeatOptions();

    private void CaptureRepeatOptions()
    {
        if (!initialized || loading || selected is null) return;
        selected.RepeatMinimumSeconds = RepeatMinimumSeconds.Text;
        selected.RepeatMaximumSeconds = RepeatMaximumSeconds.Text;
        MarkChanged();
    }

    private void CaptureSequenceOptions()
    {
        if (!initialized || loading || selected is null || SequenceTargetRequirement.SelectedIndex < 0) return;
        selected.TargetRequirement = (TargetRequirement)SequenceTargetRequirement.SelectedIndex;
        selected.StopOnTargetChange = StopSequenceOnTargetChange.IsChecked == true;
        MarkChanged();
    }
}
