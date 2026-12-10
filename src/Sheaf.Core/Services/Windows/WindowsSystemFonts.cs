using Microsoft.Win32;

namespace Sheaf.Core.Services;

/// <summary>The TrueType fonts installed in Windows, as its registry lists them.</summary>
public sealed class WindowsSystemFonts : ISystemFonts
{
    /// <summary>"Arial Bold (TrueType)" → C:\Windows\Fonts\arialbd.ttf. Font collections (.ttc) are skipped.</summary>
    public Dictionary<string, string> Installed()
    {
        var fonts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        // Fonts installed for everyone, then those installed for this user only (their paths are full).
        foreach (RegistryKey root in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            using RegistryKey? key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts");
            if (key is null) continue;
            foreach (string valueName in key.GetValueNames())
            {
                if (key.GetValue(valueName) is not string file || !file.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)) continue;
                string name = valueName.Replace("(TrueType)", "", StringComparison.OrdinalIgnoreCase).Trim();
                string path = Path.IsPathRooted(file) ? file : Path.Combine(folder, file);
                if (File.Exists(path)) fonts.TryAdd(name, path);
            }
        }
        return fonts;
    }
}
