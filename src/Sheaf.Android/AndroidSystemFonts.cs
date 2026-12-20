using Sheaf.Core.Editing;
using Sheaf.Core.Services;

namespace Sheaf.Android;

/// <summary>
/// Android's own fonts, for text in boxes. Android has no Segoe UI Symbol, the font symbols and equations are written
/// in on Windows: Roboto stands in for it (it has the Greek letters, the usual operators and units, and the letters
/// and numbers of an equation); what Roboto lacks is drawn on screen from the system's symbol fonts.
/// </summary>
public sealed class AndroidSystemFonts : ISystemFonts
{
    const string Folder = "/system/fonts";

    public Dictionary<string, string> Installed()
    {
        var fonts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, string file)
        {
            string path = Path.Combine(Folder, file);
            if (File.Exists(path)) fonts[name] = path;
        }
        Add("Roboto", "Roboto-Regular.ttf");
        Add(MathText.SymbolFont, "Roboto-Regular.ttf");
        return fonts;
    }
}
