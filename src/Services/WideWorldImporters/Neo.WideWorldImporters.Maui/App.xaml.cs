using Neo.Maui;

namespace Neo.WideWorldImporters.Maui;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        this.UseNeoTheme();
    }

    protected override Window CreateWindow(IActivationState? activationState)
        => new(new AppShell()) { Title = "Neo WideWorldImporters" };
}
