using Android.App;
using Android.Views;
using Sheaf.Core.Services;

namespace Sheaf.Android;

/// <summary>Android's own long-press tick, as the system's lists give when a long press opens a menu; it follows the system's touch feedback setting.</summary>
public sealed class AndroidHaptics(Activity activity) : IHaptics
{
    public void Tick()
    {
        try
        {
            activity.Window?.DecorView?.PerformHapticFeedback(FeedbackConstants.LongPress);
        }
        catch (Java.Lang.Exception)
        {
            // No vibrator, or the view is going: nothing to feel.
        }
    }
}
