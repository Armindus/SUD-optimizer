using System.Globalization;
using System.Windows.Data;
using optimizerDuck.SudModules.Diagnostics.Models;
using optimizerDuck.SudModules.Diagnostics.ViewModels;
using Wpf.Ui.Abstractions.Controls;

namespace optimizerDuck.SudModules.Diagnostics.Views;

/// <summary>Code-behind for the <c>Diagnóstico &amp; Relatório</c> page.</summary>
public partial class DiagnosticsPage : INavigableView<DiagnosticsPageViewModel>
{
    /// <summary>Initializes a new instance of <see cref="DiagnosticsPage"/>.</summary>
    public DiagnosticsPage(DiagnosticsPageViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = this;

        InitializeComponent();

        ViewModel.BringCpuRadarIntoViewRequested += OnBringCpuRadarIntoViewRequested;
    }

    /// <inheritdoc />
    public DiagnosticsPageViewModel ViewModel { get; }

    private void OnBringCpuRadarIntoViewRequested(object? sender, EventArgs e)
    {
        CpuRadarSection.BringIntoView();
    }
}

/// <summary>Maps <see cref="CpuHogTargetKind"/> values to Portuguese display labels.</summary>
public sealed class DiagnosticKindLabelConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is CpuHogTargetKind kind
            ? kind switch
            {
                CpuHogTargetKind.WindowsService => "Serviço",
                CpuHogTargetKind.ScheduledTask => "Tarefa",
                _ => "Outro",
            }
            : "Outro";

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Maps <see cref="FindingSeverity"/> values to Portuguese display labels.</summary>
public sealed class DiagnosticFindingSeverityLabelConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is FindingSeverity severity
            ? severity switch
            {
                FindingSeverity.Critical => "Crítico",
                FindingSeverity.Warning => "Aviso",
                _ => "Info",
            }
            : "Info";

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Formats <see cref="VisualAppMatch"/> installation/running status.</summary>
public sealed class DiagnosticVisualAppStatusConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is VisualAppMatch match
            ? (match.IsRunning, match.IsInstalled) switch
            {
                (true, true) => "Em execução · Instalado",
                (true, false) => "Em execução",
                (false, true) => "Instalado",
                _ => "Detetado",
            }
            : "Detetado";

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Joins a list of strings with comma separators.</summary>
public sealed class DiagnosticStringListJoinConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is IEnumerable<string> items ? string.Join(", ", items) : string.Empty;

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Maps an integer delta to its sign string (<c>"1"</c>, <c>"0"</c>, or <c>"-1"</c>).</summary>
public sealed class DiagnosticDeltaSignConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is int delta
            ? Math.Sign(delta).ToString(CultureInfo.InvariantCulture)
            : "0";

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
