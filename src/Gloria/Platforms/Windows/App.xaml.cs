using Gloria.Services;
using Microsoft.UI.Xaml;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace Gloria.WinUI;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : MauiWinUIApplication
{
	/// <summary>
	/// Initializes the singleton application object.  This is the first line of authored code
	/// executed, and as such is the logical equivalent of main() or WinMain().
	/// </summary>
	public App()
	{
		this.InitializeComponent();
		// An exception from a page's query or a command arrives here. WinUI would end the app with only a native
		// crash code: keep the managed details, tell the user, and carry on.
		UnhandledException += (_, e) =>
		{
			e.Handled = true;
			AppErrors.Report(e.Exception);
		};
		AppDomain.CurrentDomain.UnhandledException += (_, e) => AppErrors.Log(e.ExceptionObject as Exception);
		TaskScheduler.UnobservedTaskException += (_, e) =>
		{
			e.SetObserved();
			AppErrors.Log(e.Exception);
		};
	}

	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
