using optimizerDuck.SudModules.Network.ViewModels;
using Wpf.Ui.Abstractions.Controls;

namespace optimizerDuck.SudModules.Network.Views;

public partial class NetworkPage : INavigableView<NetworkPageViewModel>
{
    public NetworkPage(NetworkPageViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = this;

        InitializeComponent();
    }

    public NetworkPageViewModel ViewModel { get; }
}
