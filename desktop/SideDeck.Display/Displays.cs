using System.Text;

namespace SideDeck.Display;

/// <summary>One of the computer's displays, as the panel window can use it.</summary>
public sealed record PanelDisplay(int Number, string DeviceName, Rectangle Bounds, bool Primary)
{
    public string Label => $"屏幕 {Number} · {Bounds.Width}×{Bounds.Height}"
        + (Primary ? " · 主屏" : "") + $"  ({DeviceName.Replace(@"\\.\", "")})";
}

/// <summary>
/// Picks the display the panel opens on. Screen.AllScreens already reports device names in the same form the Windows
/// display settings use (\\.\DISPLAY1), so a saved choice survives a reboot while a saved index may not.
/// </summary>
public static class Displays
{
    public static IReadOnlyList<PanelDisplay> All()
    {
        var screens = Screen.AllScreens;
        // stable order: the primary display first, then left to right — the same order the tray menu lists them in
        var ordered = screens
            .OrderByDescending(s => s.Primary)
            .ThenBy(s => s.Bounds.X)
            .ThenBy(s => s.Bounds.Y)
            .ToArray();

        return ordered.Select((s, i) => new PanelDisplay(i + 1, s.DeviceName, s.Bounds, s.Primary)).ToArray();
    }

    /// <summary>
    /// "secondary" (the default — a desk panel belongs on the second screen), "primary", a 1-based number, or part of a
    /// device name such as "DISPLAY1". Falls back to the secondary display when the request cannot be matched.
    /// </summary>
    public static PanelDisplay Resolve(string? spec)
    {
        var all = All();
        if (all.Count == 0) throw new InvalidOperationException("no display found");

        var key = (spec ?? "").Trim();
        if (key.Length == 0 || key.Equals("default", StringComparison.OrdinalIgnoreCase)) key = "secondary";

        if (key.Equals("primary", StringComparison.OrdinalIgnoreCase))
            return all.FirstOrDefault(d => d.Primary) ?? all[0];

        if (key.Equals("secondary", StringComparison.OrdinalIgnoreCase))
            return all.FirstOrDefault(d => !d.Primary) ?? all[0];

        if (int.TryParse(key, out var number))
            return all.FirstOrDefault(d => d.Number == number) ?? Secondary(all);

        return all.FirstOrDefault(d => d.DeviceName.Contains(key, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(d => key.Contains(d.DeviceName.Replace(@"\\.\", ""), StringComparison.OrdinalIgnoreCase))
               ?? Secondary(all);
    }

    static PanelDisplay Secondary(IReadOnlyList<PanelDisplay> all) => all.FirstOrDefault(d => !d.Primary) ?? all[0];

    /// <summary>The saved device name when it is still plugged in, else whatever the saved spec resolves to now.</summary>
    public static PanelDisplay ResolveSaved(string? savedDeviceName, string? fallbackSpec)
    {
        var all = All();
        if (!string.IsNullOrWhiteSpace(savedDeviceName))
        {
            var same = all.FirstOrDefault(d => d.DeviceName.Equals(savedDeviceName, StringComparison.OrdinalIgnoreCase));
            if (same is not null) return same;
        }
        return Resolve(fallbackSpec);
    }

    /// <summary>--list: the tray menu cannot show this to a console, so it is written to a file or stdout on demand.</summary>
    public static string Describe()
    {
        var sb = new StringBuilder();
        foreach (var d in All()) sb.AppendLine($"{d.Number}\t{d.Bounds.Width}x{d.Bounds.Height}\t{(d.Primary ? "primary" : "secondary")}\t{d.DeviceName}");
        return sb.ToString().TrimEnd();
    }
}
