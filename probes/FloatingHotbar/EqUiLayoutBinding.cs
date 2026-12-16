using System.Globalization;
using System.Text.RegularExpressions;

namespace TeamBar;

// A screen preset selects one saved INI and one of its geometry sets. Character,
// persona and installation remain verified snapshot metadata, not editable aliases.
internal sealed record EqUiLayoutBinding(string SnapshotId, string LayoutKey, int Width, int Height)
{
    private static readonly Regex IdPattern = new("\\A[0-9a-f]{32}\\z", RegexOptions.CultureInvariant);
    private static readonly Regex SizePattern = new("\\A([1-9][0-9]{0,4})x([1-9][0-9]{0,4})\\z", RegexOptions.CultureInvariant);
    internal const int MaximumBindings = 64;

    internal static EqUiLayoutBinding[]? Validate(EqUiLayoutBinding[]? bindings)
    {
        if (bindings is null || bindings.Length == 0) return null;
        if (bindings.Length > MaximumBindings)
            throw new InvalidDataException($"A screen preset can select at most {MaximumBindings} saved EQ UI layouts.");
        var selected = new HashSet<(string, string)>();
        foreach (var binding in bindings)
        {
            if (binding is null || binding.SnapshotId is null || !IdPattern.IsMatch(binding.SnapshotId))
                throw new InvalidDataException("Choose a valid saved EQ UI snapshot.");
            if (binding.Width is < 1 or > EqUiLayoutParser.MaximumCanvasDimension ||
                binding.Height is < 1 or > EqUiLayoutParser.MaximumCanvasDimension)
                throw new InvalidDataException("Choose a saved EQ UI preview size between 1 and 32768 pixels.");
            if (binding.LayoutKey is not { } layoutKey)
                throw new InvalidDataException("Choose a saved EQ UI geometry set.");
            if (layoutKey != "Windowed")
            {
                var match = SizePattern.Match(layoutKey);
                if (!match.Success || !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int width) ||
                    !int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int height) ||
                    width > EqUiLayoutParser.MaximumCanvasDimension || height > EqUiLayoutParser.MaximumCanvasDimension)
                    throw new InvalidDataException("Choose Windowed or a valid saved EQ UI resolution.");
            }
            if (!selected.Add((binding.SnapshotId, layoutKey)))
                throw new InvalidDataException("A saved EQ UI geometry set can only be selected once in a screen preset.");
        }
        return bindings.ToArray();
    }
}
