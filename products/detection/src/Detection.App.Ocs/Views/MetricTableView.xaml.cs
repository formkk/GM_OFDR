using System.Windows.Controls;
using System.Windows.Input;
using Detection.App.Ocs.ViewModels;

namespace Detection.App.Ocs.Views
{
    public partial class MetricTableView : UserControl
    {
        public MetricTableView()
        {
            InitializeComponent();
        }

        void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var grid = sender as DataGrid;
            if (grid == null) return;
            var row = grid.SelectedItem as MetricTableRowViewModel;
            var viewModel = DataContext as MetricTableViewModel;
            if (viewModel != null) viewModel.Activate(row);
        }

        void OnExportClick(object sender, System.Windows.RoutedEventArgs e)
        {
            var viewModel = DataContext as MetricTableViewModel;
            if (viewModel != null) viewModel.SaveCsv();
        }

        void OnStartClick(object sender, System.Windows.RoutedEventArgs e)
        {
            var viewModel = DataContext as MetricTableViewModel;
            if (viewModel != null) viewModel.Start();
        }

        void OnStopClick(object sender, System.Windows.RoutedEventArgs e)
        {
            var viewModel = DataContext as MetricTableViewModel;
            if (viewModel != null) viewModel.Stop();
        }
    }
}
