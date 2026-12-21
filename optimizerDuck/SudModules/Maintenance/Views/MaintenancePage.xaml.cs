using optimizerDuck.SudModules.Maintenance.ViewModels;
using Wpf.Ui.Abstractions.Controls;

namespace optimizerDuck.SudModules.Maintenance.Views;

/// <summary>Code-behind for the <c>Manutenção &amp; Winget</c> page.</summary>
public partial class MaintenancePage : INavigableView<MaintenancePageViewModel>
{
    /// <summary>Initializes a new instance of <see cref="MaintenancePage" />.</summary>
    public MaintenancePage(MaintenancePageViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = this;

        InitializeComponent();
    }

    /// <inheritdoc />
    public MaintenancePageViewModel ViewModel { get; }
}
