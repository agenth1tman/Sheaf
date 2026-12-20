using System.Text.Json;
using System.Text.Json.Serialization;
using Sheaf.Shared.Design;

namespace Sheaf.Shared;

public enum BarLayout { TwoRows, Scroll }

public sealed class AppSettings
{
    public int WindowX { get; set; }
    public int WindowY { get; set; }
    public int WindowWidth { get; set; }
    public int WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    public string LastPage { get; set; } = "home";
    public bool SaveNextToOriginal { get; set; } = true;
    public string OutputFolder { get; set; } = "";
    public bool OpenFolderWhenDone { get; set; }
    public string LastOpenFolder { get; set; } = "";
    public List<string> RecentTools { get; set; } = [];
    public ThemeMode Theme { get; set; } = ThemeMode.Dark;

    /// <summary>The notebook library's folder; empty for the usual one (<see cref="AppPaths.DefaultNotebookFolder"/>).</summary>
    public string NotebookFolder { get; set; } = "";

    /// <summary>Fingers scroll and zoom rather than draw, once a pen has been used (<see cref="PenSeen"/>).</summary>
    public bool PenOnly { get; set; } = true;

    /// <summary>A pen has been used on this PC, so pen-only drawing can apply.</summary>
    public bool PenSeen { get; set; }

    /// <summary>New handwriting is lined up with the rest a moment after each pause.</summary>
    public bool TidyAsYouWrite { get; set; }

    /// <summary>Reads a drawing tablet's pen pressure from its driver (Wintab) when Windows Ink doesn't give it.</summary>
    public bool UseTablet { get; set; } = true;

    /// <summary>Notebooks save themselves a moment after each change.</summary>
    public bool AutosaveNotebooks { get; set; } = true;

    /// <summary>Other PDFs save themselves too (over the file opened).</summary>
    public bool AutosaveFiles { get; set; }

    /// <summary>On a narrow or upright window: the top bars on two rows, or one row that scrolls sideways.</summary>
    public BarLayout BarLayout { get; set; } = BarLayout.TwoRows;

    /// <summary>How Home shows the recent files and the notebooks: a row to slide, a grid or a list.</summary>
    public ShelfView RecentView { get; set; } = ShelfView.Row;
    public ShelfView NotebookView { get; set; } = ShelfView.Grid;

    /// <summary>How the tabs that show all recent files, or all notebooks, lay them out.</summary>
    public ShelfView RecentTabView { get; set; } = ShelfView.Grid;
    public ShelfView NotebookTabView { get; set; } = ShelfView.Grid;

    /// <summary>The editor's page strip and Style panel as last dragged wide, in DIPs; 0 for their usual widths.</summary>
    public double StripWidth { get; set; }
    public double StylePanelWidth { get; set; }

    /// <summary>How wide Sheaf Preview's precise eraser rubs, in points.</summary>
    public float EraserSize { get; set; } = 16;

    /// <summary>Sheaf Preview has said its first-run welcome.</summary>
    public bool Welcomed { get; set; }

    /// <summary>The symbols last put in text boxes, the latest first, shown at the top of Sheaf Preview's symbols.</summary>
    public List<string> RecentSymbols { get; set; } = [];

    public bool HasWindowBounds => WindowWidth > 0 && WindowHeight > 0;

    public void Clamp()
    {
        WindowWidth = Math.Clamp(WindowWidth, 0, 20000);
        WindowHeight = Math.Clamp(WindowHeight, 0, 20000);
        LastPage ??= "home";
        OutputFolder ??= "";
        LastOpenFolder ??= "";
        NotebookFolder ??= "";
        RecentTools = [.. (RecentTools ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().Take(SettingsStore.RecentToolLimit)];
        RecentSymbols = [.. (RecentSymbols ?? []).Where(symbol => !string.IsNullOrEmpty(symbol)).Distinct().Take(8)];
        if (!SaveNextToOriginal && !Directory.Exists(OutputFolder)) SaveNextToOriginal = true;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(List<HistoryEntry>))]
[JsonSerializable(typeof(Core.Editing.PageObject))]
[JsonSerializable(typeof(List<int>))]
[JsonSerializable(typeof(List<PenPreset>))]
[JsonSerializable(typeof(List<Ink.OwnBrush>))]
public sealed partial class AppJson : JsonSerializerContext;

/// <summary>Colours picked by hand (a custom colour, or one taken from the page), newest first, kept between runs.</summary>
public static class RecentColors
{
    public const int Limit = 5;
    static List<int>? _colors;

    public static IReadOnlyList<Color> All => [.. Load().Select(Color.FromArgb)];

    public static void Add(Color color)
    {
        if (color.A == 0) return;
        List<int> colors = Load();
        colors.Remove(color.ToArgb());
        colors.Insert(0, color.ToArgb());
        if (colors.Count > Limit) colors.RemoveRange(Limit, colors.Count - Limit);
        SettingsStore.WriteJson(AppPaths.ColorsFile, colors, AppJson.Default.ListInt32);
    }

    static List<int> Load() => _colors ??= SettingsStore.ReadJson(AppPaths.ColorsFile, AppJson.Default.ListInt32) ?? [];
}

/// <summary>
/// A pen kept in one of the five places of the pen case: what kind, its colour, the width in use and its opacity. Sheaf
/// 2 adds which brush it is, its three widths and which is in use, and how it feels (each null for the brush's own),
/// all left out of pens.json until set, so Sheaf 1.2 reads the same file.
/// </summary>
public sealed record PenPreset(Core.Editing.PenKind Kind, int Color, float Width, float Opacity)
{
    /// <summary>The brush's id (see <c>BrushSet</c>); null for the brush that stands for <see cref="Kind"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Brush { get; init; }

    /// <summary>The pen's three widths, thinnest first; null for ones made from <see cref="Width"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? Widths { get; init; }

    /// <summary>Which of the three widths is in use.</summary>
    public int WidthChoice { get; init; } = 1;

    /// <summary>How much the line thins when the hand is fast, from 0 to 1; null for the brush's own.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? Speed { get; init; }

    /// <summary>How long the ends taper, as a share of the brush's own (0 to 2); null for the brush's own.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? Taper { get; init; }

    /// <summary>How much pressure changes the width, from 0 (not at all) to 1 (the brush's own); null for 1.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? Pressure { get; init; }

    /// <summary>How far the line trails the pen to steady it, in DIPs (0 to 12, Procreate's StreamLine); null for the brush's own.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? Streamline { get; init; }
}

/// <summary>The five pens kept in pens.json, switched with the keys 1 to 5.</summary>
public static class PenPresets
{
    public const int Count = 5;

    // Sheaf 2's case (picked from the mock-ups): a ballpoint, a fountain pen, a pencil, a highlighter and an ink
    // brush. Sheaf 1.2 sees their kinds: pen, pen, pencil, highlighter, brush.
    public static IReadOnlyList<PenPreset> Usual { get; } =
    [
        new(Core.Editing.PenKind.Pen, unchecked((int)0xFF1F2A44), 1.5f, 1) { Brush = "ball" },
        new(Core.Editing.PenKind.Pen, unchecked((int)0xFF1C3D8C), 1.6f, 1) { Brush = "fountain" },
        new(Core.Editing.PenKind.Pencil, unchecked((int)0xFF52525B), 1, 1) { Brush = "pencil" },
        // 3.5 points draws a band about one line of text high (a highlighter is drawn five times its width; 12 covered two lines).
        new(Core.Editing.PenKind.Highlighter, unchecked((int)0xFFFACC15), 3.5f, 0.4f) { Brush = "highlighter" },
        new(Core.Editing.PenKind.Brush, unchecked((int)0xFFB23A2E), 3, 1) { Brush = "inkbrush" },
    ];

    public static List<PenPreset> Load()
    {
        var saved = SettingsStore.ReadJson(AppPaths.PensFile, AppJson.Default.ListPenPreset) ?? [];
        return [.. Enumerable.Range(0, Count).Select(i => i < saved.Count && saved[i] is { Width: > 0 } preset ? preset : Usual[i])];
    }

    public static void Save(List<PenPreset> presets) => SettingsStore.WriteJson(AppPaths.PensFile, presets, AppJson.Default.ListPenPreset);
}

public static class SignatureStore
{
    public static Core.Editing.PageObject? Load() => SettingsStore.ReadJson(AppPaths.SignatureFile, AppJson.Default.PageObject);

    public static void Save(Core.Editing.PageObject signature) => SettingsStore.WriteJson(AppPaths.SignatureFile, signature, AppJson.Default.PageObject);

    public static void Remove()
    {
        try { File.Delete(AppPaths.SignatureFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ActivityLog.Error("removing the signature", ex); }
    }
}

/// <summary>Loads and saves settings.json in the data folder. Never Properties.Settings: that is tied to the exe path.</summary>
public static class SettingsStore
{
    public const int RecentToolLimit = 4;

    public static event EventHandler? Saved;

    public static AppSettings Load()
    {
        AppSettings settings = ReadJson(AppPaths.SettingsFile, AppJson.Default.AppSettings) ?? new AppSettings();
        settings.Clamp();
        return settings;
    }

    public static void Save(AppSettings settings)
    {
        WriteJson(AppPaths.SettingsFile, settings, AppJson.Default.AppSettings);
        Saved?.Invoke(null, EventArgs.Empty);
    }

    internal static T? ReadJson<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), type);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            ActivityLog.Error($"reading {Path.GetFileName(path)}; kept it as .bad and started from defaults", ex);
            try { File.Move(path, path + ".bad", overwrite: true); } catch (IOException) { }
            return null;
        }
    }

    /// <summary>Writes a temporary file first and swaps it in, so a crash mid-write never corrupts the file.</summary>
    internal static void WriteJson<T>(string path, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        try
        {
            AppPaths.EnsureDataFolder();
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(value, type));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ActivityLog.Error($"saving {Path.GetFileName(path)}", ex);
        }
    }
}
