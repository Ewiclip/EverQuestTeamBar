namespace TeamBar;

public partial class SpellOverlayManagerWindow
{
    internal Func<DetectedClient?, SpellNames> ReadSpellNames = SpellNameCatalog.ReadForClient;
    private readonly Dictionary<SpellNames, SpellOverlayCatalog> installationCatalogs = new(ReferenceEqualityComparer.Instance);
    private int catalogRequest;
    private string? editorCatalogSource;

    private DetectedClient? SelectedCatalogClient()
    {
        var matches = detected.Where(client => client.Character.Name.Equals(selected?.Character, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private SpellOverlayCatalog CatalogFor(SpellNames names)
    {
        if (installationCatalogs.TryGetValue(names, out var catalog)) return catalog;
        if (installationCatalogs.Count >= 8) installationCatalogs.Clear();
        return installationCatalogs[names] = new(names);
    }

    private SpellOverlayState EvaluateReading(SpellOverlayDefinition definition, TargetCapture? capture, string? error, SpellNames? names) =>
        SpellOverlayRules.Evaluate(definition, capture, error, names is null ? null : CatalogFor(names));

    private Task RefreshEditorCatalog()
    {
        if (review || closed || !runtimeInitialized || !GameDataAccess.IsEnabled(MemoryFeature.SpellBarData)) return Task.CompletedTask;
        return LoadEditorCatalog(SelectedCatalogClient(), selected?.Character);
    }

    private async Task LoadEditorCatalog(DetectedClient? client, string? character)
    {
        int request = ++catalogRequest;
        string source = client?.ExecutablePath ?? "offline:" + character;
        bool changedSource = !string.Equals(source, editorCatalogSource, StringComparison.OrdinalIgnoreCase);
        editorCatalogSource = source;
        if (changedSource) SetCatalog(new(new Dictionary<int, string>(), null, "Loading this character's spell definitions…"));
        try
        {
            var names = await Task.Run(() => ReadSpellNames(client));
            if (closed || request != catalogRequest || !GameDataAccess.IsEnabled(MemoryFeature.SpellBarData)) return;
            SetCatalog(names);
        }
        catch (Exception error)
        {
            if (!closed && request == catalogRequest)
                SetCatalog(new(new Dictionary<int, string>(), null, error.Message));
        }
    }
}
