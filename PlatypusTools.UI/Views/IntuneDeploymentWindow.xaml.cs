using System.ComponentModel;
using System.Windows;
using PlatypusTools.UI.ViewModels;

namespace PlatypusTools.UI.Views;

public partial class IntuneDeploymentWindow : Window
{
    private readonly IntuneDeploymentViewModel _viewModel;

    public IntuneDeploymentWindow(string? packagePath)
    {
        InitializeComponent();
        DataContext = _viewModel = new IntuneDeploymentViewModel(packagePath);
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_viewModel.IsBusy) return;
        e.Cancel = true;
        _viewModel.Cancel();
    }

    private void Window_Closed(object? sender, EventArgs e) => _viewModel.Dispose();
}
