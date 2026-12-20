using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Android.Runtime;
using Avalonia.Android;
using Sheaf.Core.Services;
using Sheaf.UI;
using Sheaf.UI.Theme;

namespace Sheaf.Android;

/// <summary>The app as Android starts it: Sheaf's Avalonia app, with Android's own PDF renderer, its files in the app's own storage.</summary>
[Application]
public sealed class SheafApplication : AvaloniaAndroidApplication<App>
{
    public SheafApplication(IntPtr javaReference, JniHandleOwnership transfer) : base(javaReference, transfer)
    {
    }

    public override void OnCreate()
    {
        PlatformServices.Pdf = new AndroidPdfRenderer();
        PlatformServices.Motion = new AndroidMotionPreference(this);
        PlatformServices.Fonts = new AndroidSystemFonts();
        MainActivity.UseTextSettings(Resources?.Configuration);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Shared.ActivityLog.Error("unhandled", e.ExceptionObject as Exception ?? new Exception("Unknown error"));
        base.OnCreate();
    }
}

/// <summary>
/// The one screen: Sheaf's main view, turning with the device and resizing with split screen. Other apps can open PDFs
/// with it ("Open with Sheaf"); a PDF opened that way saves back to where it came from when that app allows it.
/// </summary>
[Activity(Label = "Sheaf", Theme = "@style/Theme.Sheaf", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize |
        ConfigChanges.FontScale | ConfigChanges.FontWeightAdjustment,
    WindowSoftInputMode = global::Android.Views.SoftInput.AdjustResize)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable], DataMimeType = "application/pdf")]
public sealed class MainActivity : AvaloniaMainActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        PlatformServices.Haptics = new AndroidHaptics(this);
#if DEBUG
        // Debug builds only: "adb shell am start -n …/.MainActivity --ei inspect 17890" starts the inspector, reached
        // from the PC with "adb forward tcp:17890 tcp:17890".
        int port = Intent?.GetIntExtra("inspect", 0) ?? 0;
        if (port > 0) Sheaf.UI.Inspect.Inspector.Start(port);
#endif
        _ = OpenFromAsync(Intent);
    }

    /// <summary>Font size and bold text changed in Android's settings while Sheaf was open: the text follows.</summary>
    public override void OnConfigurationChanged(global::Android.Content.Res.Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        UseTextSettings(newConfig);
    }

    /// <summary>Android's font size and, from Android 12, bold text (which adds 300 to font weights).</summary>
    internal static void UseTextSettings(global::Android.Content.Res.Configuration? config)
    {
        if (config is null) return;
        bool bold = OperatingSystem.IsAndroidVersionAtLeast(31) && config.FontWeightAdjustment > 0;
        TextLook.Use(config.FontScale, bold);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        _ = OpenFromAsync(intent);
    }

    /// <summary>A PDF another app handed over: copied in, opened, and saved back when that app lets Sheaf write.</summary>
    async Task OpenFromAsync(Intent? intent)
    {
        if (intent?.Action != Intent.ActionView || intent.Data is not { } uri || ContentResolver is not { } resolver) return;
        try
        {
            await using Stream source = resolver.OpenInputStream(uri) ?? throw new IOException("The file can't be read.");
            bool writable = intent.Flags.HasFlag(ActivityFlags.GrantWriteUriPermission);
            Func<Task<Stream>>? writeBack = writable ? () => Task.FromResult(resolver.OpenOutputStream(uri, "wt") ?? throw new IOException("The file can't be written.")) : null;
            string path = await OpenedFiles.CopyInAsync(NameOf(resolver, uri), source, writeBack);
            App.Open(path);
        }
        catch (Exception ex) when (ex is IOException or Java.Lang.SecurityException or Java.IO.IOException)
        {
            Shared.ActivityLog.Error($"opening {uri} from another app", ex);
        }
    }

    static string NameOf(ContentResolver resolver, global::Android.Net.Uri uri)
    {
        using var cursor = resolver.Query(uri, [IOpenableColumns.DisplayName], null, null, null);
        if (cursor is not null && cursor.MoveToFirst() && cursor.GetString(0) is { Length: > 0 } name) return name;
        return uri.LastPathSegment ?? "Document.pdf";
    }
}
