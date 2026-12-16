using Gloria.ViewModels;

namespace Gloria.Pages;

public partial class HighlightsPage : ContentPage
{
	private readonly HighlightsViewModel _viewModel;

	public HighlightsPage(HighlightsViewModel viewModel)
	{
		_viewModel = viewModel;
		InitializeComponent();
		BindingContext = viewModel;
	}

	protected override async void OnAppearing()
	{
		base.OnAppearing();
		await _viewModel.Page.AppearAsync();
	}

	protected override void OnDisappearing()
	{
		base.OnDisappearing();
		_viewModel.Page.Disappear();
	}
}
