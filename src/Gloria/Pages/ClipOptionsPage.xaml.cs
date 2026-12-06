using Gloria.ViewModels;

namespace Gloria.Pages;

/// <summary>The clip options, shown as a modal over the page before a clip is recorded.</summary>
public partial class ClipOptionsPage : ContentPage
{
	private readonly ClipOptionsViewModel _viewModel;

	public ClipOptionsPage(ClipOptionsViewModel viewModel)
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

	// However the modal goes away, the recording waiting on it must not wait forever.
	protected override void OnDisappearing()
	{
		base.OnDisappearing();
		_viewModel.Cancel();
	}
}
