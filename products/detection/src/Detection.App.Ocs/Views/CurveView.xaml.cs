using System;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Detection.App.Ocs.ViewModels;
using Detection.Orchestration;

namespace Detection.App.Ocs.Views
{
    /// <summary>
    /// GM-IX-GE 单页：把 ViewModel 的帧结果推给曲线控件，并承担路径解析与弹窗。
    /// 只有距离域曲线一项主功能，不再提供页签或指标表。
    /// </summary>
    public partial class CurveView : UserControl
    {
        CurveViewModel _viewModel;

        bool _viewInitialized;
        bool _cursorsInitialized;
        bool _closedHooked;
        bool _lockYOnNextFrame;
        double _displayMaxM;

        public CurveView()
        {
            InitializeComponent();
            Plot.CursorsChanged += OnCursorsChanged;
            Plot.CursorDragCompleted += OnCursorDragCompleted;
            Plot.ReferenceLineDragCompleted += OnReferenceLineDragCompleted;
            Loaded += OnLoaded;
            DataContextChanged += OnDataContextChanged;
        }

        void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            DetachViewModel();
            _viewModel = e.NewValue as CurveViewModel;
            AttachViewModel();
        }

        void AttachViewModel()
        {
            if (_viewModel == null) return;
            _viewModel.FrameReady += OnFrameReady;
            _viewModel.ErrorRaised += OnError;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.Settings.PropertyChanged += OnSettingsPropertyChanged;
        }

        void DetachViewModel()
        {
            if (_viewModel == null) return;
            _viewModel.FrameReady -= OnFrameReady;
            _viewModel.ErrorRaised -= OnError;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.Settings.PropertyChanged -= OnSettingsPropertyChanged;
            _viewModel = null;
        }

        /// <summary>系统参数区默认折叠：点击标题行展开/收起。</summary>
        void OnSystemParamsToggle(object sender, RoutedEventArgs e)
        {
            bool expanded = SystemParamsToggle.IsChecked == true;
            SystemParamsBody.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            SystemParamsGlyph.Text = expanded ? "▾" : "▸";
        }

        /// <summary>左侧参数面板折叠：收窄到按钮宽度，隐藏内容与按钮。</summary>
        void OnParamsToggle(object sender, RoutedEventArgs e)
        {
            bool collapsed = ParamsToggle.IsChecked == true;
            ParamsColumn.Width = new GridLength(collapsed ? 44 : 224);
            ParamsPanel.Padding = collapsed ? new Thickness(2, 8, 2, 10) : new Thickness(12, 8, 12, 10);
            ParamsContent.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            ParamsButtons.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            ParamsToggle.HorizontalAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Right;
            ParamsToggleFlip.ScaleX = collapsed ? -1 : 1;
        }

        async void OnSingleClick(object sender, RoutedEventArgs e)
        {
            if (_viewModel == null) return;
            await _viewModel.RunOnceAsync();
        }

        void OnContinuousClick(object sender, RoutedEventArgs e)
        {
            if (_viewModel == null) return;
            _viewModel.ToggleContinuous();
        }

        void OnSaveClick(object sender, RoutedEventArgs e)
        {
            if (_viewModel == null) return;
            _viewModel.SaveFrame();
        }

        void OnZoomInClick(object sender, RoutedEventArgs e)
        {
            Plot.Zoom(0.8);
        }

        void OnZoomOutClick(object sender, RoutedEventArgs e)
        {
            Plot.Zoom(1.25);
        }

        void OnResetViewClick(object sender, RoutedEventArgs e)
        {
            Plot.ResetView();
        }

        void OnSaveImageClick(object sender, RoutedEventArgs e)
        {
            Plot.SaveImageWithDialog();
        }

        /// <summary>最大化曲线区域：隐藏参数面板与峰表；再次点击恢复（恢复时遵循参数面板折叠状态）。</summary>
        void OnMaximizeClick(object sender, RoutedEventArgs e)
        {
            bool maximized = MaximizeToggle.IsChecked == true;
            if (maximized)
            {
                ParamsPanel.Visibility = Visibility.Collapsed;
                ParamsColumn.Width = new GridLength(0);
                PeakCard.Visibility = Visibility.Collapsed;
                PeakRowDef.Height = new GridLength(0);
            }
            else
            {
                ParamsPanel.Visibility = Visibility.Visible;
                ParamsColumn.Width = new GridLength(ParamsToggle.IsChecked == true ? 44 : 224);
                PeakCard.Visibility = Visibility.Visible;
                PeakRowDef.Height = new GridLength(170);
            }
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
            double internalRefM = _viewModel.InternalReferencePeakM;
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

        /// <summary>拖动过程中不重算 ROI/峰表（曲线本身由控件自行重绘），避免每个鼠标事件都全量刷新。</summary>
        void OnCursorsChanged(double a, double b)
        {
        }

        /// <summary>拖动结束后一次性更新 ROI 输入框、重算 IL/RL 与峰表。</summary>
        void OnCursorDragCompleted(double a, double b)
        {
            if (_viewModel == null) return;
            _viewModel.ApplyCursors(a, b);
        }

        /// <summary>水平参考线拖动结束：用缓存帧按新阈值重新选峰，不采集。</summary>
        void OnReferenceLineDragCompleted(double referenceDb)
        {
            if (_viewModel == null) return;
            _viewModel.ApplyPeakThreshold(referenceDb);
        }

        /// <summary>ROI 起终点输入框失焦后，用当前帧数据重算 IL/RL 并重绘（不采集）。</summary>
        void OnRoiLostFocus(object sender, RoutedEventArgs e)
        {
            if (_viewModel == null) return;
            _viewModel.RefreshRoiFromCurrentFrame();
        }

        /// <summary>取样点数变化：立即用缓存帧重算 IL（不采集）。</summary>
        void OnSettingsPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_viewModel == null) return;
            if (e.PropertyName == "RoiIlSamplePointsText")
            {
                _viewModel.RefreshRoiFromCurrentFrame();
            }
        }

        /// <summary>取样点数失焦：越界或非法输入归一为 0~100 的整数并重算 IL。</summary>
        void OnSamplePointsLostFocus(object sender, RoutedEventArgs e)
        {
            if (_viewModel == null) return;
            AppSettings settings = _viewModel.Settings;
            settings.RoiIlSamplePointsText = settings.RoiIlSamplePoints.ToString(CultureInfo.InvariantCulture);
            _viewModel.RefreshRoiFromCurrentFrame();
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
                MessageBox.Show(owner, message, "距离域曲线", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                MessageBox.Show(message, "距离域曲线", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_closedHooked) return;
            Window window = Window.GetWindow(this);
            if (window == null) return;
            _closedHooked = true;
            CurveViewModel viewModel = _viewModel;
            if (viewModel != null)
            {
                window.Closed += delegate { viewModel.Dispose(); };
            }

            // 启动即按显示上限铺开横轴，等首帧再画曲线。
            ApplyDisplayMaxToView();
        }
    }
}
