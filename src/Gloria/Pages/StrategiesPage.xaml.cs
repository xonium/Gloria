using Gloria.ViewModels;

namespace Gloria.Pages;

public partial class StrategiesPage : ContentPage
{
	private readonly StrategiesViewModel _viewModel;

	public StrategiesPage(StrategiesViewModel viewModel)
	{
		_viewModel = viewModel;
		InitializeComponent();
		BindingContext = viewModel;
		viewModel.Redraw += (_, _) => MapView.Invalidate();
	}

	protected override async void OnAppearing()
	{
		base.OnAppearing();
		await _viewModel.Page.AppearAsync();
	}

	protected override void OnDisappearing()
	{
		base.OnDisappearing();
		_viewModel.Stop();
		_viewModel.Page.Disappear();
	}
}
