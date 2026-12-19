using System.Globalization;
using System.Windows.Data;
using optimizerDuck.Domain.Optimizations.Models.Cleanup;
using optimizerDuck.SudModules.Nvidia.Models;
using optimizerDuck.SudModules.Nvidia.ViewModels;
using Wpf.Ui.Abstractions.Controls;

namespace optimizerDuck.SudModules.Nvidia.Views;

/// <summary>Code-behind for the <c>NVIDIA &amp; GPU Pro</c> page.</summary>
public partial class NvidiaPage : INavigableView<NvidiaPageViewModel>
{
    /// <summary>Initializes a new instance of <see cref="NvidiaPage"/>.</summary>
    public NvidiaPage(NvidiaPageViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = this;

        InitializeComponent();
    }

    /// <inheritdoc />
    public NvidiaPageViewModel ViewModel { get; }
}

/// <summary>Formats byte counts using <see cref="CleanupItem.FormatBytes"/>.</summary>
public sealed class NvidiaBytesConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is long bytes ? CleanupItem.FormatBytes(bytes) : "0 B";

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Maps <see cref="NvDrsPowerMode"/> values to Portuguese display labels.</summary>
public sealed class NvidiaPowerModeConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is NvDrsPowerMode mode
            ? mode switch
            {
                NvDrsPowerMode.Normal => "Normal (Frio)",
                NvDrsPowerMode.PreferMaxPerformance => "Desempenho Máximo",
                NvDrsPowerMode.Adaptive => "Adaptativo",
                _ => "Padrão do Driver",
            }
            : "Padrão do Driver";

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
