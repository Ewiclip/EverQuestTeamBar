namespace TeamBar;

public partial class ItemCollectorWindow
{
    // Hidden startup and later attachment to Settings share InitializeRuntime's
    // single-start and permission checks; neither path changes sharing choices.
    internal Task StartCollection() => InitializeRuntime();
}
