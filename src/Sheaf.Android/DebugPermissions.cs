// Debug and measuring builds only: the inspector (Sheaf.UI/Inspect) listens on 127.0.0.1, and Android lets an app open
// even a local socket only with the network permission. Release builds, the ones people install, still ask for no
// permissions.
#if DEBUG || MEASURE
[assembly: Android.App.UsesPermission(Android.Manifest.Permission.Internet)]
#endif
