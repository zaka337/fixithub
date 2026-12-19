using FixItHub.Application.Abstractions;

namespace FixItHub.Presentation.Client;

/// <summary>A native (non-web) MAUI page. The platform service is injected through the constructor; "Back" returns to the hybrid view.</summary>
public partial class DiagnosticsPage : ContentPage
{
    public DiagnosticsPage(IConnectivityService connectivity)
    {
        InitializeComponent();

        VersionLabel.Text = $"Version {AppInfo.Current.VersionString} (build {AppInfo.Current.BuildString})";
        PlatformLabel.Text = "Platform: " + connectivity.DescribePlatform();
        NetworkLabel.Text = "Network: " + connectivity.DescribeNetwork() + (connectivity.HasNetworkAccess ? " - online" : " - offline");
        StylingLabel.Text = DeviceInfo.Current.Platform == DevicePlatform.WinUI
            ? "Windows styling: square corners, wide padding."
            : "Mobile styling: rounded corners, compact padding.";
    }

    private async void OnBackClicked(object? sender, EventArgs e) => await Navigation.PopAsync();
}
