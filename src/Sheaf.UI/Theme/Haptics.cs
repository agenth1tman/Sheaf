using Sheaf.Core.Services;

namespace Sheaf.UI.Theme;

/// <summary>The platform's tick for a long press (Android); nothing on a PC.</summary>
public static class Haptics
{
    public static void Tick() => PlatformServices.Haptics.Tick();
}
