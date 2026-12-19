using Android.Content;
using Android.Provider;
using Sheaf.Core.Services;

namespace Sheaf.Android;

/// <summary>
/// Android's "Remove animations" (Accessibility), which sets the animator duration scale to 0; the developer
/// options' "Animator duration scale: Animation off" does the same.
/// </summary>
public sealed class AndroidMotionPreference(Context context) : IMotionPreference
{
    public bool ReduceMotion
    {
        get
        {
            try
            {
                return Settings.Global.GetFloat(context.ContentResolver, Settings.Global.AnimatorDurationScale, 1f) == 0f;
            }
            catch (Java.Lang.Exception)
            {
                return false;
            }
        }
    }
}
