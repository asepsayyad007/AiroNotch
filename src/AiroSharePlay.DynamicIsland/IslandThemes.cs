using System.Windows;
using System.Windows.Media;

namespace AiroSharePlay.DynamicIsland;

/// <summary>
/// Curated Apple-grade Dynamic Island themes inspired by dynamic-island-windows (Obsidian,
/// Midnight Glass, Aurora, Ocean, Sunset, Frost Light) with top-lit translucent glass cards.
/// </summary>
public sealed record IslandThemeSpec(
    string Id,
    string Name,
    bool IsDark,
    Color BgTop,
    Color BgBottom,
    Color RimTop,
    Color RimBottom,
    Color TileBgTop,
    Color TileBgBottom,
    Color TileHover,
    Color TileStrokeTop,
    Color TileStrokeBottom,
    Color ChipBg,
    Color Accent,
    Color AccentBlue,
    Color Danger,
    Color Warning,
    Color PlayBg,
    Color PlayFg,
    string SwatchHexA,
    string SwatchHexB)
{
    public Brush SwatchBrush
    {
        get
        {
            var b = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString(SwatchHexA),
                (Color)ColorConverter.ConvertFromString(SwatchHexB),
                45);
            b.Freeze();
            return b;
        }
    }
}

public static class IslandThemes
{
    static Color C(uint argb) => Color.FromArgb(
        (byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    public static readonly IslandThemeSpec[] All =
    [
        new("Obsidian", "Obsidian", true,
            C(0xF8000000), C(0xF8050609),
            C(0x28FFFFFF), C(0x0AFFFFFF),
            C(0x1CFFFFFF), C(0x0DFFFFFF),
            C(0x2CFFFFFF),
            C(0x24FFFFFF), C(0x07FFFFFF),
            C(0x22FFFFFF),
            C(0xFF30D158), C(0xFF0A84FF), C(0xFFFF453A), C(0xFFFFD60A),
            C(0xFFFFFFFF), C(0xFF000000),
            "#1E1E22", "#000000"),

        new("Midnight", "Midnight", true,
            C(0xEC0D111A), C(0xF2080A11),
            C(0x2CFFFFFF), C(0x0AFFFFFF),
            C(0x1EFFFFFF), C(0x0EFFFFFF),
            C(0x2EFFFFFF),
            C(0x26FFFFFF), C(0x08FFFFFF),
            C(0x24FFFFFF),
            C(0xFF34D399), C(0xFF4F8BFF), C(0xFFFB7185), C(0xFFFBBF24),
            C(0xFFFFFFFF), C(0xFF0B1018),
            "#253459", "#0D111A"),

        new("Aurora", "Aurora", true,
            C(0xEC1B1438), C(0xF00B2A2E),
            C(0x32FFFFFF), C(0x0DFFFFFF),
            C(0x20FFFFFF), C(0x0FFFFFFF),
            C(0x32FFFFFF),
            C(0x2BFFFFFF), C(0x09FFFFFF),
            C(0x26FFFFFF),
            C(0xFF2DD4BF), C(0xFF818CF8), C(0xFFFB7185), C(0xFFFDE047),
            C(0xFFFFFFFF), C(0xFF14112B),
            "#6D28D9", "#0D9488"),

        new("Ocean", "Ocean", true,
            C(0xEC08203A), C(0xF008364A),
            C(0x32FFFFFF), C(0x0DFFFFFF),
            C(0x20FFFFFF), C(0x0FFFFFFF),
            C(0x32FFFFFF),
            C(0x2BFFFFFF), C(0x09FFFFFF),
            C(0x26FFFFFF),
            C(0xFF34D399), C(0xFF38BDF8), C(0xFFF87171), C(0xFFFACC15),
            C(0xFFFFFFFF), C(0xFF08203A),
            "#0284C7", "#0F766E"),

        new("Sunset", "Sunset", true,
            C(0xEC2E131D), C(0xF03D1A18),
            C(0x32FFFFFF), C(0x0DFFFFFF),
            C(0x20FFFFFF), C(0x0FFFFFFF),
            C(0x32FFFFFF),
            C(0x2BFFFFFF), C(0x09FFFFFF),
            C(0x26FFFFFF),
            C(0xFFFBBF24), C(0xFFFB923C), C(0xFFFB7185), C(0xFFFDE047),
            C(0xFFFFFFFF), C(0xFF2E131D),
            "#EA580C", "#BE185D"),

        new("FrostLight", "Frost", false,
            C(0xF2F7F8FA), C(0xF2ECEDF2),
            C(0xFF000000 & 0x20FFFFFF | 0x26FFFFFF), C(0x16000000),
            C(0xEBFFFFFF), C(0xB8FFFFFF),
            C(0xFFFFFFFF),
            C(0xFFFFFFFF), C(0x16000000),
            C(0x14000000),
            C(0xFF16A34A), C(0xFF007AFF), C(0xFFEF4444), C(0xFFD97706),
            C(0xFF1C1C1E), C(0xFFFFFFFF),
            "#FFFFFF", "#DCE3EE"),
    ];

    public static IslandThemeSpec Get(string? id) =>
        All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    public static IslandThemeSpec Next(string? currentId)
    {
        var idx = Array.FindIndex(All, t => string.Equals(t.Id, currentId, StringComparison.OrdinalIgnoreCase));
        return All[(idx + 1) % All.Length];
    }

    public static void ApplyToResources(ResourceDictionary res, string? themeId)
    {
        var spec = Get(themeId);
        var bg = Grad(spec.BgTop, spec.BgBottom);
        var rim = Grad(spec.RimTop, spec.RimBottom);
        res["NotchBg"] = bg;
        res["NotchFill"] = bg;
        res["NotchBorder"] = rim;
        res["NotchRim"] = rim;
        res["NotchSurface"] = Grad(spec.TileBgTop, spec.TileBgBottom);
        res["NotchSurfaceHover"] = Solid(spec.TileHover);
        res["NotchTileStroke"] = Grad(spec.TileStrokeTop, spec.TileStrokeBottom);
        res["NotchChipBg"] = Solid(spec.ChipBg);
        res["NotchText"] = Solid(spec.IsDark ? Colors.White : Color.FromRgb(0x1C, 0x1C, 0x1E));
        res["NotchTextSub"] = Solid(spec.IsDark ? Color.FromRgb(0xB4, 0xB6, 0xC0) : Color.FromRgb(0x5A, 0x5A, 0x62));
        res["NotchTextMuted"] = Solid(spec.IsDark ? Color.FromRgb(0x7C, 0x80, 0x8C) : Color.FromRgb(0x8E, 0x8E, 0x93));
        res["NotchAccent"] = Solid(spec.AccentBlue);
        res["NotchAccentSubtle"] = Solid(Color.FromArgb(0x2E, spec.AccentBlue.R, spec.AccentBlue.G, spec.AccentBlue.B));
        res["NotchSuccess"] = Solid(spec.Accent);
        res["NotchSuccessSubtle"] = Solid(Color.FromArgb(0x2C, spec.Accent.R, spec.Accent.G, spec.Accent.B));
        res["NotchWarning"] = Solid(spec.Warning);
        res["NotchDanger"] = Solid(spec.Danger);
        res["NotchDangerSubtle"] = Solid(Color.FromArgb(0x2A, spec.Danger.R, spec.Danger.G, spec.Danger.B));
        res["NotchPlayBg"] = Solid(spec.PlayBg);
        res["NotchPlayFg"] = Solid(spec.PlayFg);
        res["NotchInputBg"] = Solid(spec.IsDark ? Color.FromArgb(0x55, 0x00, 0x00, 0x00) : Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF));
        res["NotchTrackBg"] = Solid(spec.IsDark ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x20, 0x00, 0x00, 0x00));
    }

    static SolidColorBrush Solid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    static LinearGradientBrush Grad(Color top, Color bottom)
    {
        var b = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1),
            GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
        };
        b.Freeze();
        return b;
    }
}
