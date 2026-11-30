using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sheaf.Platform;

internal enum BarLayout { TwoRows, Scroll }

internal sealed class AppSettings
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
    public Ui.ThemeMode Theme { get; set; } = Ui.ThemeMode.Dark;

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
    public Pages.ShelfView RecentView { get; set; } = Pages.ShelfView.Row;
    public Pages.ShelfView NotebookView { get; set; } = Pages.ShelfView.Grid;

    /// <summary>How the tabs that show all recent files, or all notebooks, lay them out.</summary>
    public Pages.ShelfView RecentTabView { get; set; } = Pages.ShelfView.Grid;
    public Pages.ShelfView NotebookTabView { get; set; } = Pages.ShelfView.Grid;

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
        if (!SaveNextToOriginal && !Directory.Exists(OutputFolder)) SaveNextToOriginal = true;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(List<HistoryEntry>))]
[JsonSerializable(typeof(Core.Editing.PageObject))]
[JsonSerializable(typeof(List<int>))]
[JsonSerializable(typeof(List<PenPreset>))]
internal sealed partial class AppJson : JsonSerializerContext;

/// <summary>Colours picked by hand (a custom colour, or one taken from the page), newest first, kept between runs.</summary>
internal static class RecentColors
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

/// <summary>The signature people sign with: kept on this computer only, in the data folder.</summary>
/// <summary>A pen kept in one of the style bar's five slots: what kind, its colour, width and opacity.</summary>
internal sealed record PenPreset(Core.Editing.PenKind Kind, int Color, float Width, float Opacity);

/// <summary>The five pens kept in pens.json, switched with the keys 1 to 5.</summary>
internal static class PenPresets
{
    public const int Count = 5;

    public static IReadOnlyList<PenPreset> Usual { get; } =
    [
        new(Core.Editing.PenKind.Pen, unchecked((int)0xFF111113), 1.5f, 1),
        new(Core.Editing.PenKind.Pen, unchecked((int)0xFF2563EB), 1.5f, 1),
        new(Core.Editing.PenKind.Pen, unchecked((int)0xFFDC2626), 1.5f, 1),
        new(Core.Editing.PenKind.Pencil, unchecked((int)0xFF52525B), 1, 1),
        new(Core.Editing.PenKind.Highlighter, unchecked((int)0xFFFACC15), 12, 0.4f),
    ];

    public static List<PenPreset> Load()
    {
        var saved = SettingsStore.ReadJson(AppPaths.PensFile, AppJson.Default.ListPenPreset) ?? [];
        return [.. Enumerable.Range(0, Count).Select(i => i < saved.Count && saved[i] is { Width: > 0 } preset ? preset : Usual[i])];
    }

    public static void Save(List<PenPreset> presets) => SettingsStore.WriteJson(AppPaths.PensFile, presets, AppJson.Default.ListPenPreset);
}

internal static class SignatureStore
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
internal static class SettingsStore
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
