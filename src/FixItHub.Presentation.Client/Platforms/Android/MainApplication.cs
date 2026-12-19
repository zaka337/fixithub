using Android.App;
using Android.Runtime;

namespace FixItHub.Presentation.Client
{
#if DEBUG
    // Debug only: lets the emulator call the local API over plain HTTP. Never ship this to production.
    [global::Android.App.Application(UsesCleartextTraffic = true)]
#else
    [global::Android.App.Application]
#endif
    public class MainApplication : MauiApplication
    {
        public MainApplication(IntPtr handle, JniHandleOwnership ownership)
            : base(handle, ownership)
        {
        }

        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }
}
