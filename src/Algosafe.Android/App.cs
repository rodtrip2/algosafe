namespace Algosafe.Mobile;

public class App : Application
{
    protected override Window CreateWindow(IActivationState? activationState)
    {
        PlainCache.Purge(TimeSpan.FromHours(1));
        return new Window(new NavigationPage(new Pages.HomePage())) { Title = "Algosafe" };
    }

    protected override void OnResume()
    {
        base.OnResume();
        PlainCache.Purge(TimeSpan.FromHours(1));
    }
}
