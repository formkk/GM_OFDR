using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmixCk.App.Themes;
using GmixCk.App.ViewModels;

namespace GmixCk.App
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            DataContext = new MainViewModel();

            ClockText.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += delegate { ClockText.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"); };
            timer.Start();
        }

        void OnThemeChecked(object sender, RoutedEventArgs e)
        {
            var radio = sender as RadioButton;
            if (radio == null || radio.Tag == null) return;

            ThemeKind kind;
            if (Enum.TryParse(radio.Tag.ToString(), out kind))
            {
                ThemeManager.Apply(kind);
            }
        }
    }
}
