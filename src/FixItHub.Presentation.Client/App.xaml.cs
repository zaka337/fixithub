namespace FixItHub.Presentation.Client
{
    // Fully qualified: FixItHub.Presentation.Client.Application is now a namespace (the application layer), which would shadow MAUI's Application.
    public partial class App : Microsoft.Maui.Controls.Application
    {
        public App()
        {
            InitializeComponent();
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            // A NavigationPage lets the Blazor hybrid view open the native Diagnostics page and come back to it.
            var main = new MainPage();
            NavigationPage.SetHasNavigationBar(main, false);
            return new Window(new NavigationPage(main)) { Title = "FixItHub" };
        }
    }
}
