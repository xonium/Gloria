using Gloria.ViewModels;

namespace Gloria.Pages;

/// <summary>The scenario options, shown as a modal over the page before Replay scenario sets up the moment.</summary>
public partial class ScenarioOptionsPage : ContentPage
{
	private readonly ScenarioOptionsViewModel _viewModel;

	public ScenarioOptionsPage(ScenarioOptionsViewModel viewModel)
	{
		_viewModel = viewModel;
		BindingContext = viewModel;
		InitializeComponent();
	}

	protected override bool OnBackButtonPressed()
	{
		_viewModel.Cancel();
		return true;
	}

	// However the modal goes away, the scenario waiting on it must not wait forever.
	protected override void OnDisappearing()
	{
		base.OnDisappearing();
		_viewModel.Cancel();
	}
}
