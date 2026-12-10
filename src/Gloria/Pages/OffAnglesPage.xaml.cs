using Gloria.ViewModels;

namespace Gloria.Pages;

public partial class OffAnglesPage : ContentPage
{
	private readonly OffAnglesViewModel _viewModel;

	public OffAnglesPage(OffAnglesViewModel viewModel)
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
