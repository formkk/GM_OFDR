using System;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GmixCk.App.ViewModels;
using GmixLx.Orchestration;

namespace GmixCk.App.Views
{
    /// <summary>
    /// 距离域曲线页：把 ViewModel 的帧结果推给曲线控件，并承担弹窗与 OCS 切路入口。
    /// 布局与交互对齐 GM-IX-LX 的 DeviceDebugView，但只有单页、无指标表。
    /// </summary>
    public partial class DeviceDebugView : UserControl
    {
        DeviceDebugViewModel _viewModel;

        bool _viewInitialized;
        bool _cursorsInitialized;
        bool _closedHooked;
        bool _lockYOnNextFrame;
        double _displayMaxM;

        public DeviceDebugView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            Plot.CursorsChanged += OnCursorsChanged;
            Loaded += OnLoaded;
        }

        void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            Detach(_viewModel);
            _viewModel = e.NewValue as DeviceDebugViewModel;
            Attach(_viewModel);
        }

        void Attach(DeviceDebugViewModel viewModel)
        {
            if (viewModel == null) return;
            viewModel.FrameReady += OnFrameReady;
            viewModel.ErrorRaised += OnError;
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        void Detach(DeviceDebugViewModel viewModel)
        {
            if (viewModel == null) return;
            viewModel.FrameReady -= OnFrameReady;
            viewModel.ErrorRaised -= OnError;
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        /// <summary>左侧参数面板折叠：收窄到按钮宽度，隐藏内容与按钮。</summary>
        void OnParamsToggle(object sender, RoutedEventArgs e)
        {
            bool collapsed = ParamsToggle.IsChecked == true;
            ParamsColumn.Width = new GridLength(collapsed ? 26 : 140);
            ParamsPanel.Padding = collapsed ? new Thickness(1, 6, 1, 8) : new Thickness(8, 6, 8, 8);
            ParamsContent.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            ParamsButtons.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            ParamsToggle.HorizontalAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Right;
            ParamsToggle.Content = collapsed ? "▶" : "◀";
        }

        async void OnSingleClick(object sender, RoutedEventArgs e)
        {
            if (_viewModel != null) await _viewModel.RunOnceAsync();
        }

        void OnContinuousClick(object sender, RoutedEventArgs e)
        {
            if (_viewModel != null) _viewModel.ToggleContinuous();
        }

        void OnSaveClick(object sender, RoutedEventArgs e)
        {
            if (_viewModel != null) _viewModel.SaveFrame();
        }

        async void OnApplyOcsClick(object sender, RoutedEventArgs e)
        {
            if (_viewModel != null) await _viewModel.ApplyOcsAsync();
        }

        void OnApplyDutClick(object sender, RoutedEventArgs e)
        {
            if (_viewModel != null) _viewModel.ApplyDutCoordinates();
        }

        void OnFrameReady(YinXun2SingleFrame frame, double displayMaxM, bool resetView)
        {
            Plot.Values = frame.LevelsDb;
            Plot.XScale = frame.PitchM;
            Plot.XOffset = frame.AxisStartM;
            Plot.Peaks = frame.Peaks;
            Plot.PeakThresholdDb = frame.ThresholdDb;
            // 参考线默认落在阈值上；用户拖动后不再被后续帧覆盖。
            if (double.IsNaN(Plot.ReferenceLevelDb))
            {
                Plot.ReferenceLevelDb = frame.ThresholdDb;
            }
            // 曲线与 ROI 统一用扣除内部参考段后的 DUT 坐标。
            double internalRefM = _viewModel == null ? 0.0 : _viewModel.InternalReferencePeakM;
            Plot.RoiStartM = frame.RoiStartM - internalRefM;
            Plot.RoiEndM = frame.RoiEndM - internalRefM;

            double dataEndM = frame.LevelsDb.Length > 1
                ? frame.AxisStartM + (frame.LevelsDb.Length - 1) * frame.PitchM
                : frame.AxisStartM;
            bool displayChanged = Math.Abs(displayMaxM - _displayMaxM) > 1e-9;
            _displayMaxM = displayMaxM;
            Plot.ResetWidthM = displayMaxM;
            if (!_viewInitialized || displayChanged || resetView)
            {
                Plot.ViewStartM = 0.0;
                Plot.ViewEndM = Math.Min(displayMaxM, dataEndM);
                _viewInitialized = true;
            }
            if (!_cursorsInitialized)
            {
                Plot.CursorAM = frame.RoiStartM - internalRefM;
                Plot.CursorBM = frame.RoiEndM - internalRefM;
                _cursorsInitialized = true;
            }

            // 连续采集：第一帧按数据自动定 Y 范围，随后锁定，避免画面每帧上下跳。
            if (_lockYOnNextFrame)
            {
                Plot.LockLevelRange();
                _lockYOnNextFrame = false;
            }
        }

        void OnCursorsChanged(double a, double b)
        {
            if (_viewModel != null) _ = _viewModel.ApplyCursorsAsync(a, b);
        }

        void OnViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_viewModel == null) return;
            if (e.PropertyName == "RoiStartText" || e.PropertyName == "RoiEndText")
            {
                SyncCursors();
            }
            else if (e.PropertyName == "DisplayMaxText")
            {
                ApplyDisplayMaxToView();
            }
            else if (e.PropertyName == "IsContinuous")
            {
                if (_viewModel.IsContinuous)
                {
                    _lockYOnNextFrame = true;
                }
                else
                {
                    _lockYOnNextFrame = false;
                    Plot.AutoScaleY = true;
                }
            }
        }

        /// <summary>显示上限变化时立即刷新视窗（不等下一帧）；上限非法时不动。</summary>
        void ApplyDisplayMaxToView()
        {
            if (_viewModel == null) return;

            double width;
            if (!double.TryParse((_viewModel.DisplayMaxText ?? "").Trim(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out width) || width <= 0)
            {
                return;
            }

            Plot.ResetWidthM = width;
            Plot.ViewStartM = 0.0;

            double[] values = Plot.Values;
            if (values == null || values.Length < 2 || Plot.XScale <= 0)
            {
                // 尚未采集：横轴先按显示上限铺开。
                Plot.ViewEndM = width;
                return;
            }

            double dataEndM = (values.Length - 1) * Plot.XScale;
            Plot.ViewEndM = Math.Min(width, dataEndM);
        }

        /// <summary>外部（ROI 输入框）同步游标位置，不触发重采。</summary>
        void SyncCursors()
        {
            if (_viewModel == null) return;

            double a;
            double b;
            if (!double.TryParse((_viewModel.RoiStartText ?? "").Trim(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out a)) return;
            if (!double.TryParse((_viewModel.RoiEndText ?? "").Trim(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out b)) return;
            if (b <= a) return;
            Plot.CursorAM = a;
            Plot.CursorBM = b;
        }

        void OnError(string message)
        {
            Window owner = Window.GetWindow(this);
            if (owner != null)
            {
                MessageBox.Show(owner, message, "GM-IX-CK", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                MessageBox.Show(message, "GM-IX-CK", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_closedHooked) return;
            Window window = Window.GetWindow(this);
            if (window == null) return;
            _closedHooked = true;
            window.Closed += delegate
            {
                DeviceDebugViewModel current = _viewModel;
                Detach(current);
                _viewModel = null;
                if (current != null) current.Dispose();
            };

            // 启动即按显示上限铺开横轴，等首帧再画曲线。
            ApplyDisplayMaxToView();
        }
    }
}
