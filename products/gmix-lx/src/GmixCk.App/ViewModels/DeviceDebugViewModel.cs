using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GmixLx.Core;
using GmixLx.Orchestration;
using Microsoft.Win32;

namespace GmixCk.App.ViewModels
{
    /// <summary>峰表一行：序号、位置、RL 与状态均为显示文本，避免 UI 再做格式化。</summary>
    public sealed class PeakRow
    {
        public string Number { get; set; }
        public string Position { get; set; }
        public string Level { get; set; }
        public string Status { get; set; }
    }

    /// <summary>
    /// 距离域曲线页：单路实时采集，卡片/参数/峰表逻辑对齐 WinForms `DeviceDebugPanel`。
    /// 只依赖 Orchestration 与 Core，不接触 Vendor 类型。
    /// </summary>
    public sealed class DeviceDebugViewModel : INotifyPropertyChanged, IDisposable
    {
        /// <summary>与原软件 8 峰口径一致的峰判定阈值（dB，demo 的「RL门限」）；合并间隔固定 50 行。</summary>
        const int PeakMergeGapRows = 50;

        /// <summary>与原软件一致的局部平均半窗（行）。</summary>
        const int AvgHalfWindowRows = 250;

        /// <summary>右下角事件表只显示该距离之后的峰（0.05 m 之前为零距/连接器伪峰）。</summary>
        const double MinimumTablePositionM = 0.05;

        /// <summary>相邻峰最小间距（米）：小于该值合并为一个事件，保留较强者。</summary>
        const double MinPeakSeparationM = 0.005;

        /// <summary>旁瓣检查窗口（米）：窗口内存在高出 dropDb 的峰即判旁瓣。</summary>
        const double SidelobeWindowM = 0.010;

        /// <summary>旁瓣判定的电平差（dB）。</summary>
        const double SidelobeDropDb = 8.0;

        const double MaxDistanceM = 68.1334;

        readonly string _sdkDirectory;
        double _sessionOffsetDb;

        string _spatialAverageText;
        string _temporalAverageText;
        string _roiStartText;
        string _roiEndText;
        string _displayMaxText;
        string _ilText = "-- dB";
        string _rlText = "-- dB";
        string _continuousButtonText = "连续采集";
        string _continuousButtonGlyph = "▶▶";

        YinXun2SingleSession _session;
        CancellationTokenSource _cts;
        Task _continuousTask;
        bool _acquiring;
        bool _disposed;

        // OCS 通道设定：IN = 1×8 输出 / 8×8 输入，OUT = 8×8 输出。
        string _ocsInChannelText = "";
        string _ocsOutChannelText = "";
        string _com1x8Text = "COM4";
        string _com8x8Text = "COM3";
        string _ocsStatusText = "未应用";
        bool _applyingOcs;
        OcsRouteController _ocsRoute;
        string _ocsPort1x8;
        string _ocsPort8x8;

        // 8 峰自动判定的 A/D 坐标（DUT 坐标系，米）；NaN 表示当前帧不可用。
        double _dutAM = double.NaN;
        double _dutDM = double.NaN;
        string _dutCoordinatesText = "未检出 8 峰";

        // 检测结果（当前 ROI 的 A/D 区间，按原软件 8 峰口径计算）。
        string _detectionChannelsText = "IN:-- - OUT:--";
        string _detectionIlDutText = "--";
        string _detectionRlDutText = "--";

        string _statusText = "就绪";
        StatusKind _statusTone = StatusKind.Normal;

        public DeviceDebugViewModel(string sdkDirectory)
        {
            _sdkDirectory = sdkDirectory;

            // 开机默认值来自程序目录 config.txt；界面输入优先。
            DeviceConfig config = AppSettings.Current.Device;
            _spatialAverageText = config.SpatialAverageM.ToString(CultureInfo.InvariantCulture);
            _temporalAverageText = config.TemporalAverageN.ToString(CultureInfo.InvariantCulture);
            // GM-IX-CK 的 ROI 缺省值固定为 4.50 / 10.50 m。
            _roiStartText = "4.50";
            _roiEndText = "10.50";
            _displayMaxText = config.DisplayMaxM.ToString("F2", CultureInfo.InvariantCulture);
        }

        /// <summary>帧就绪，由视图负责把曲线/峰/ROI 推给画布控件（附带显示上限，单位 m；单次采集需复位视窗）。</summary>
        public event Action<YinXun2SingleFrame, double, bool> FrameReady;

        /// <summary>可读错误消息，由视图弹窗展示。</summary>
        public event Action<string> ErrorRaised;

        public ObservableCollection<PeakRow> PeakRows { get; } = new ObservableCollection<PeakRow>();

        /// <summary>状态栏文本，由采集/切路结果驱动。</summary>
        public string StatusText
        {
            get { return _statusText; }
            private set { Set(ref _statusText, value, "StatusText"); }
        }

        public StatusKind StatusTone
        {
            get { return _statusTone; }
            private set
            {
                if (_statusTone == value) return;
                _statusTone = value;
                OnPropertyChanged("StatusTone");
            }
        }

        // ---------------- OCS 通道设定 ----------------

        public string OcsInChannelText
        {
            get { return _ocsInChannelText; }
            set
            {
                if (_ocsInChannelText == value) return;
                _ocsInChannelText = value;
                OnPropertyChanged("OcsInChannelText");
                OnPropertyChanged("CanApplyOcs");
                UpdateDetectionChannelsText();
            }
        }

        public string OcsOutChannelText
        {
            get { return _ocsOutChannelText; }
            set
            {
                if (_ocsOutChannelText == value) return;
                _ocsOutChannelText = value;
                OnPropertyChanged("OcsOutChannelText");
                OnPropertyChanged("CanApplyOcs");
                UpdateDetectionChannelsText();
            }
        }

        public string Com1x8Text
        {
            get { return _com1x8Text; }
            set { Set(ref _com1x8Text, value, "Com1x8Text"); }
        }

        public string Com8x8Text
        {
            get { return _com8x8Text; }
            set { Set(ref _com8x8Text, value, "Com8x8Text"); }
        }

        /// <summary>IN/OUT 都是 1~8 的整数且未在应用时才允许点“应用”。</summary>
        public bool CanApplyOcs
        {
            get
            {
                if (_applyingOcs) return false;
                int inChannel;
                int outChannel;
                return TryReadChannel(_ocsInChannelText, out inChannel)
                    && TryReadChannel(_ocsOutChannelText, out outChannel);
            }
        }

        public string OcsStatusText
        {
            get { return _ocsStatusText; }
            private set { Set(ref _ocsStatusText, value, "OcsStatusText"); }
        }

        /// <summary>按当前 IN/OUT 切路：1×8 选通 IN，8×8 把 IN 输入路由到 OUT。</summary>
        public async Task ApplyOcsAsync()
        {
            if (_disposed || !CanApplyOcs) return;

            int inChannel;
            int outChannel;
            if (!TryReadChannel(_ocsInChannelText, out inChannel)
                || !TryReadChannel(_ocsOutChannelText, out outChannel))
            {
                RaiseError("OCS 通道号需为 1~8 的整数");
                return;
            }

            string port1x8 = (_com1x8Text ?? "").Trim();
            string port8x8 = (_com8x8Text ?? "").Trim();
            if (port1x8.Length == 0 || port8x8.Length == 0)
            {
                RaiseError("OCS 串口不能为空");
                return;
            }

            _applyingOcs = true;
            OnPropertyChanged("CanApplyOcs");
            OcsStatusText = "正在应用…";
            SetStatus("正在切换 OCS 光路…", StatusKind.Accent);
            try
            {
                await Task.Run(delegate
                {
                    EnsureOcsRoute(port1x8, port8x8);
                    _ocsRoute.Apply(inChannel, outChannel);
                });

                OcsStatusText = string.Format(CultureInfo.InvariantCulture,
                    "已应用 IN{0} → OUT{1}", inChannel, outChannel);
                SetStatus(OcsStatusText, StatusKind.Success);
            }
            catch (Exception ex)
            {
                CloseOcsRoute();
                OcsStatusText = "应用失败";
                SetStatus("OCS 应用失败：" + ex.Message, StatusKind.Danger);
                RaiseError("OCS 应用失败：" + ex.Message);
            }
            finally
            {
                _applyingOcs = false;
                OnPropertyChanged("CanApplyOcs");
            }
        }

        void EnsureOcsRoute(string port1x8, string port8x8)
        {
            if (_ocsRoute != null && _ocsPort1x8 == port1x8 && _ocsPort8x8 == port8x8) return;

            CloseOcsRoute();
            _ocsRoute = OcsRouteController.Open(port1x8, port8x8);
            _ocsPort1x8 = port1x8;
            _ocsPort8x8 = port8x8;
        }

        void CloseOcsRoute()
        {
            if (_ocsRoute == null) return;
            _ocsRoute.Dispose();
            _ocsRoute = null;
            _ocsPort1x8 = null;
            _ocsPort8x8 = null;
        }

        // ---------------- DUT 坐标（8 峰自动判定） ----------------

        /// <summary>A/D 判定结果文本，显示在“应用DUT坐标”按钮旁。</summary>
        public string DutCoordinatesText
        {
            get { return _dutCoordinatesText; }
            private set { Set(ref _dutCoordinatesText, value, "DutCoordinatesText"); }
        }

        /// <summary>当前帧恰好 8 峰且 A/D 坐标有效时才允许应用。</summary>
        public bool CanApplyDutCoordinates
        {
            get { return !double.IsNaN(_dutAM) && !double.IsNaN(_dutDM) && _dutDM > _dutAM; }
        }

        /// <summary>把 8 峰判定的 A/D 坐标写入 ROI 起点/终点输入框。</summary>
        public void ApplyDutCoordinates()
        {
            if (!CanApplyDutCoordinates) return;

            RoiStartText = _dutAM.ToString("F2", CultureInfo.InvariantCulture);
            RoiEndText = _dutDM.ToString("F2", CultureInfo.InvariantCulture);
            SetStatus("已应用 DUT 坐标 A=" + RoiStartText + " m，D=" + RoiEndText + " m",
                StatusKind.Success);
        }

        /// <summary>
        /// 8 峰判定：按原软件口径要求恰好 8 个峰；
        /// A 取第 3、4 峰质心中点，D 取第 7、8 峰质心中点，再换算到 DUT 坐标（扣除内部参考段）。
        /// </summary>
        void UpdateDutCoordinates(IReadOnlyList<CurvePeak> peaks, double pitch)
        {
            double a = double.NaN;
            double d = double.NaN;
            int count = peaks == null ? 0 : peaks.Count;

            if (count == 8)
            {
                a = ((peaks[2].Centroid + peaks[3].Centroid) / 2.0) * pitch - InternalReferencePeakM;
                d = ((peaks[6].Centroid + peaks[7].Centroid) / 2.0) * pitch - InternalReferencePeakM;
                if (!(d > a) || a < 0 || d > MaxDistanceM)
                {
                    a = double.NaN;
                    d = double.NaN;
                }
            }

            _dutAM = a;
            _dutDM = d;
            if (double.IsNaN(a))
            {
                DutCoordinatesText = count == 8
                    ? "A/D 越界，无法应用"
                    : "峰数 " + count + " ≠ 8，无法判定 A/D";
            }
            else
            {
                DutCoordinatesText = "A " + a.ToString("F2", CultureInfo.InvariantCulture)
                    + " m  /  D " + d.ToString("F2", CultureInfo.InvariantCulture) + " m";
            }
            OnPropertyChanged("CanApplyDutCoordinates");
        }

        // ---------------- 检测结果（IL-DUT / RL-DUT） ----------------

        /// <summary>当前 OCS 通道显示文本：in:x - out:y。</summary>
        public string DetectionChannelsText
        {
            get { return _detectionChannelsText; }
            private set { Set(ref _detectionChannelsText, value, "DetectionChannelsText"); }
        }

        /// <summary>IL-DUT（dB）；不可计算时为 --。</summary>
        public string DetectionIlDutText
        {
            get { return _detectionIlDutText; }
            private set { Set(ref _detectionIlDutText, value, "DetectionIlDutText"); }
        }

        /// <summary>RL-DUT（dB）；不可计算时为 --。</summary>
        public string DetectionRlDutText
        {
            get { return _detectionRlDutText; }
            private set { Set(ref _detectionRlDutText, value, "DetectionRlDutText"); }
        }

        /// <summary>OCS 通道变化时刷新结果区标题，并清掉旧路径的检测值。</summary>
        void UpdateDetectionChannelsText()
        {
            int inChannel;
            int outChannel;
            if (TryReadChannel(_ocsInChannelText, out inChannel)
                && TryReadChannel(_ocsOutChannelText, out outChannel))
            {
                DetectionChannelsText = string.Format(CultureInfo.InvariantCulture,
                    "IN:{0} - OUT:{1}", inChannel, outChannel);
            }
            else
            {
                DetectionChannelsText = "IN:-- - OUT:--";
            }

            DetectionIlDutText = "--";
            DetectionRlDutText = "--";
        }

        /// <summary>
        /// 按当前 ROI 的 A/D 区间和原软件 8 峰口径计算 IL-DUT / RL-DUT。
        /// ROI 是 DUT 坐标，转回原生轴后作为 A/D 锚点。
        /// </summary>
        void UpdateDetectionResult(YinXun2SingleFrame frame, double pitch)
        {
            int inChannel;
            int outChannel;
            double roiStart;
            double roiEnd;
            if (frame == null
                || !TryReadChannel(_ocsInChannelText, out inChannel)
                || !TryReadChannel(_ocsOutChannelText, out outChannel)
                || !double.TryParse((_roiStartText ?? "").Trim(), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out roiStart)
                || !double.TryParse((_roiEndText ?? "").Trim(), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out roiEnd)
                || roiEnd <= roiStart
                || !(pitch > 0))
            {
                DetectionIlDutText = "--";
                DetectionRlDutText = "--";
                return;
            }

            var config = new CurveMetricsConfig
            {
                PeakThresholdDb = AppSettings.Current.PeakThresholdDb,
                PeakMergeGapRows = PeakMergeGapRows,
                LevelOffsetDb = AppSettings.Current.LevelOffsetDb,
                MarkAM = roiStart + InternalReferencePeakM,
                MarkDM = roiEnd + InternalReferencePeakM,
                AvgHalfWindowRows = AvgHalfWindowRows,
                MetersPerRow = pitch
            };

            PathMetrics metrics = CurveMetrics.Compute(frame.LevelsDb, inChannel, outChannel, config);
            if (!metrics.Succeeded)
            {
                DetectionIlDutText = "--";
                DetectionRlDutText = "--";
                return;
            }

            DetectionIlDutText = metrics.IlDut.ToString("0.00", CultureInfo.InvariantCulture) + " dB";
            DetectionRlDutText = metrics.RlDut.ToString("0.00", CultureInfo.InvariantCulture) + " dB";
        }

        public string TemporalAverageText
        {
            get { return _temporalAverageText; }
            set { Set(ref _temporalAverageText, value, "TemporalAverageText"); }
        }

        /// <summary>全局测量设置：峰阈值与电平偏移。</summary>
        public AppSettings Settings
        {
            get { return AppSettings.Current; }
        }

        /// <summary>设备内部参考段距离（m）：界面距离与 ROI 均以扣除后的 DUT 坐标表示。</summary>
        public double InternalReferencePeakM
        {
            get { return AppSettings.Current.InternalReferencePeakM; }
        }

        /// <summary>空间平均（m），对应厂商 UI 的同名参数；默认 1。</summary>
        public string SpatialAverageText
        {
            get { return _spatialAverageText; }
            set { Set(ref _spatialAverageText, value, "SpatialAverageText"); }
        }

        public string RoiStartText
        {
            get { return _roiStartText; }
            set { Set(ref _roiStartText, value, "RoiStartText"); }
        }

        public string RoiEndText
        {
            get { return _roiEndText; }
            set { Set(ref _roiEndText, value, "RoiEndText"); }
        }

        public string DisplayMaxText
        {
            get { return _displayMaxText; }
            set
            {
                if (_displayMaxText == value) return;
                _displayMaxText = value;
                OnPropertyChanged("DisplayMaxText");
                ApplyDefaultRoiFromDisplayMax();
            }
        }

        /// <summary>显示上限变化时，A/B 重算为视窗中央 80%（两端各留 10%）；上限非法时保持原值。</summary>
        void ApplyDefaultRoiFromDisplayMax()
        {
            double width;
            if (!double.TryParse((_displayMaxText ?? "").Trim(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out width) || width <= 0)
            {
                return;
            }

            RoiStartText = (width * 0.1).ToString("F2", CultureInfo.InvariantCulture);
            RoiEndText = (width * 0.9).ToString("F2", CultureInfo.InvariantCulture);
        }

        public string IlText
        {
            get { return _ilText; }
            private set { Set(ref _ilText, value, "IlText"); }
        }

        public string RlText
        {
            get { return _rlText; }
            private set { Set(ref _rlText, value, "RlText"); }
        }

        public string ContinuousButtonText
        {
            get { return _continuousButtonText; }
            private set { Set(ref _continuousButtonText, value, "ContinuousButtonText"); }
        }

        /// <summary>连续采集按钮左侧图标：运行中为实心方块，空闲为主播三角。</summary>
        public string ContinuousButtonGlyph
        {
            get { return _continuousButtonGlyph; }
            private set { Set(ref _continuousButtonGlyph, value, "ContinuousButtonGlyph"); }
        }

        /// <summary>是否处于连续采集。</summary>
        public bool IsContinuous
        {
            get { return _cts != null; }
        }

        /// <summary>单次采集可用：未在采集中、未连续采集。</summary>
        public bool CanRunOnce
        {
            get { return !_acquiring && _cts == null; }
        }

        public YinXun2SingleFrame LastFrame { get; private set; }

        // ---------------- 采集 ----------------

        sealed class AcquireRequest
        {
            public uint SpatialM;
            public uint TemporalN;
            public double RoiStartM;
            public double RoiEndM;
        }

        bool TryReadRequest(out AcquireRequest request, out string error)
        {
            request = null;
            error = null;

            if (string.IsNullOrEmpty(_sdkDirectory))
            {
                error = "未找到 SDK 目录（references/YinXun_2/customer）";
                return false;
            }

            uint spatial;
            uint temporal;
            double start;
            double end;
            if (!TryReadInt(SpatialAverageText, 1, 20, "空间平均 m", out spatial, out error)) return false;
            if (!TryReadInt(TemporalAverageText, 1, 100, "时间平均", out temporal, out error)) return false;
            if (!TryReadMeters(RoiStartText, "ROI 起点", out start, out error)) return false;
            if (!TryReadMeters(RoiEndText, "ROI 终点", out end, out error)) return false;
            if (end <= start)
            {
                error = "ROI 终点必须大于起点";
                return false;
            }

            request = new AcquireRequest
            {
                SpatialM = spatial,
                TemporalN = temporal,
                // 界面用扣除内部参考段后的 DUT 坐标；SDK 需要原生距离。
                RoiStartM = start + InternalReferencePeakM,
                RoiEndM = end + InternalReferencePeakM
            };
            return true;
        }

        YinXun2SingleFrame AcquireFrame(AcquireRequest request)
        {
            double offsetDb = AppSettings.Current.LevelOffsetDb;
            EnsureSession(request, offsetDb);

            try
            {
                return _session.Acquire(AppSettings.Current.PeakThresholdDb, PeakMergeGapRows);
            }
            catch (Exception ex) when (IsSessionLost(ex))
            {
                // 设备采集缓冲偶发失效（厂商 upringbuffer 冲突）：
                // 重建会话后重试一次，仍失败则把错误交给界面。
                CloseSession();
                EnsureSession(request, offsetDb);
                return _session.Acquire(AppSettings.Current.PeakThresholdDb, PeakMergeGapRows);
            }
        }

        void EnsureSession(AcquireRequest request, double offsetDb)
        {
            if (_session != null && !_session.IsDisposed
                && _session.SpatialAverageM == request.SpatialM
                && _session.TemporalAverageN == request.TemporalN
                && Math.Abs(_sessionOffsetDb - offsetDb) <= 1e-9)
            {
                if (Math.Abs(_session.RoiStartM - request.RoiStartM) > 1e-9
                    || Math.Abs(_session.RoiEndM - request.RoiEndM) > 1e-9)
                {
                    _session.SetRoi(request.RoiStartM, request.RoiEndM);
                }
                return;
            }

            CloseSession();
            _session = YinXun2SingleSession.Open(_sdkDirectory,
                request.SpatialM, request.TemporalN, request.RoiStartM, request.RoiEndM,
                offsetDb, InternalReferencePeakM);
            _sessionOffsetDb = offsetDb;
        }

        void CloseSession()
        {
            if (_session == null) return;
            _session.Dispose();
            _session = null;
        }

        /// <summary>会话失效类错误：句柄已被释放，或设备采集缓冲被其它会话占用。</summary>
        static bool IsSessionLost(Exception ex)
        {
            if (ex is ObjectDisposedException) return true;
            var detection = ex as DetectionException;
            return detection != null && detection.ErrorClass == ErrorClass.Device;
        }

        public async Task RunOnceAsync()
        {
            if (_disposed || _cts != null || _acquiring) return;

            AcquireRequest request;
            string error;
            if (!TryReadRequest(out request, out error))
            {
                RaiseError(error);
                return;
            }

            _acquiring = true;
            RaiseStateChanged();
            SetStatus("采集中…", StatusKind.Accent);
            try
            {
                YinXun2SingleFrame frame = await Task.Run(() => AcquireFrame(request));
                RenderFrame(frame, true);
                SetStatus("采集完成", StatusKind.Success);
            }
            catch (Exception ex)
            {
                SetStatus("采集失败：" + ex.Message, StatusKind.Danger);
                RaiseError("采集失败：" + ex.Message);
            }
            finally
            {
                _acquiring = false;
                RaiseStateChanged();
            }
        }

        public void ToggleContinuous()
        {
            if (_disposed) return;
            if (_cts == null) StartContinuous();
            else StopContinuous();
        }

        void StartContinuous()
        {
            AcquireRequest request;
            string error;
            if (!TryReadRequest(out request, out error))
            {
                RaiseError(error);
                return;
            }

            _cts = new CancellationTokenSource();
            ContinuousButtonText = "停止";
            ContinuousButtonGlyph = "■";
            RaiseStateChanged();
            _continuousTask = ContinuousLoopAsync(request, _cts.Token);
        }

        void StopContinuous()
        {
            CancellationTokenSource cts = _cts;
            if (cts == null) return;
            cts.Cancel();
        }

        async Task ContinuousLoopAsync(AcquireRequest request, CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    YinXun2SingleFrame frame;
                    try
                    {
                        frame = await Task.Run(() => AcquireFrame(request), token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        // 会话被取消/外部关闭时不再弹错。
                        if (token.IsCancellationRequested) break;
                        RaiseError("采集失败：" + ex.Message);
                        break;
                    }

                    RenderFrame(frame, false);
                    try
                    {
                        await Task.Delay(50, token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
            finally
            {
                ContinuousButtonText = "连续采集";
                ContinuousButtonGlyph = "▶▶";
                CancellationTokenSource cts = _cts;
                _cts = null;
                if (cts != null) cts.Dispose();
                RaiseStateChanged();
            }
        }

        /// <summary>A/B 拖动结束后把该段设为 ROI 并重采一帧；连续采集中先停止再采。</summary>
        public async Task ApplyCursorsAsync(double a, double b)
        {
            if (_disposed || b <= a) return;

            RoiStartText = ClampMeters(a).ToString("F2", CultureInfo.InvariantCulture);
            RoiEndText = ClampMeters(b).ToString("F2", CultureInfo.InvariantCulture);

            if (_cts != null)
            {
                StopContinuous();
                Task running = _continuousTask;
                if (running != null)
                {
                    try
                    {
                        await running;
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            }
            await RunOnceAsync();
        }

        // ---------------- 渲染 ----------------

        void RenderFrame(YinXun2SingleFrame frame, bool resetView)
        {
            LastFrame = frame;

            IlText = FormatDb(frame.RoiIlDb);
            // 厂商 SDK 的 ROI RL 是未加显示偏移的原始电平，需叠加曲线偏移才能与厂商 GUI 对上。
            RlText = FormatDb(frame.RoiRlDb + AppSettings.Current.LevelOffsetDb);

            double pitch = frame.PitchM > 0 ? frame.PitchM : YinXun2Station.NativePitchM;
            // 先用原始峰表做 8 峰判定，再被事件表过滤改写。
            UpdateDutCoordinates(frame.Peaks, pitch);
            UpdateDetectionResult(frame, pitch);
            List<PeakEvent> events = PeakEventFilter.Apply(frame.Peaks, pitch,
                MinPeakSeparationM, SidelobeWindowM, SidelobeDropDb);

            // 曲线只画有效事件（旁瓣不画），事件表则全部列出并标注状态。
            var plotPeaks = new List<CurvePeak>();
            foreach (PeakEvent item in events)
            {
                if (item.Status != PeakEventStatus.Sidelobe) plotPeaks.Add(item.Peak);
            }
            frame.Peaks = plotPeaks;

            PeakRows.Clear();
            int number = 0;
            foreach (PeakEvent item in events)
            {
                CurvePeak peak = item.Peak;
                double positionM = peak.Centroid * pitch - InternalReferencePeakM;
                // 内部参考段及 0.05 m 之前的零距/连接器伪峰不进事件表。
                if (positionM < MinimumTablePositionM) continue;

                string label;
                if (item.Status == PeakEventStatus.Sidelobe)
                {
                    label = "—";
                }
                else
                {
                    number++;
                    label = number.ToString(CultureInfo.InvariantCulture);
                }

                PeakRows.Add(new PeakRow
                {
                    Number = label,
                    Position = positionM.ToString("F5", CultureInfo.InvariantCulture),
                    Level = peak.Db.ToString("F2", CultureInfo.InvariantCulture),
                    Status = PeakStatusText(item.Status)
                });
            }

            Action<YinXun2SingleFrame, double, bool> handler = FrameReady;
            if (handler != null) handler(frame, ReadMetersOr(DisplayMaxText, 12.0), resetView);
        }

        static string FormatDb(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return "-- dB";
            return value.ToString("0.00", CultureInfo.InvariantCulture) + " dB";
        }

        static string PeakStatusText(PeakEventStatus status)
        {
            switch (status)
            {
                case PeakEventStatus.Merged: return "合并";
                case PeakEventStatus.Sidelobe: return "旁瓣";
                default: return "";
            }
        }

        // ---------------- 保存 ----------------

        public void SaveFrame()
        {
            YinXun2SingleFrame frame = LastFrame;
            if (frame == null)
            {
                RaiseError("当前没有可保存的曲线");
                return;
            }

            var dialog = new SaveFileDialog
            {
                Filter = "CSV|*.csv",
                FileName = "yinXun2_frame_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".csv",
                Title = "保存当前曲线"
            };
            if (dialog.ShowDialog() != true) return;

            try
            {
                using (var writer = new StreamWriter(dialog.FileName, false, new UTF8Encoding(false)))
                {
                    writer.WriteLine("distance_m,reflection_db");
                    for (int i = 0; i < frame.LevelsDb.Length; i++)
                    {
                        writer.Write(frame.DistanceM[i].ToString("F9", CultureInfo.InvariantCulture));
                        writer.Write(',');
                        writer.WriteLine(frame.LevelsDb[i].ToString("F4", CultureInfo.InvariantCulture));
                    }
                }
            }
            catch (Exception ex)
            {
                RaiseError("保存失败：" + ex.Message);
            }
        }

        // ---------------- 输入解析 ----------------

        static bool TryReadInt(string text, int min, int max, string name, out uint value, out string error)
        {
            value = 0;
            error = null;
            int parsed;
            if (!int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)
                || parsed < min || parsed > max)
            {
                error = name + " 需为 " + min + "~" + max + " 的整数";
                return false;
            }
            value = (uint)parsed;
            return true;
        }

        static bool TryReadChannel(string text, out int channel)
        {
            channel = 0;
            return int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                       out channel)
                && channel >= 1 && channel <= 8;
        }

        static bool TryReadMeters(string text, string name, out double value, out string error)
        {
            value = 0;
            error = null;
            if (!double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || value < 0 || value > MaxDistanceM)
            {
                error = name + " 需为 0~68.13 之间的数";
                return false;
            }
            return true;
        }

        static double ReadMetersOr(string text, double fallback)
        {
            double value;
            if (!double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                return fallback;
            return value > 0 ? value : fallback;
        }

        static decimal ClampMeters(double meters)
        {
            if (meters < 0) meters = 0;
            if (meters > MaxDistanceM) meters = MaxDistanceM;
            return Math.Round((decimal)meters, 2);
        }

        // ---------------- 状态与通知 ----------------

        void SetStatus(string text, StatusKind tone)
        {
            StatusText = text;
            StatusTone = tone;
        }

        void RaiseError(string message)
        {
            Action<string> handler = ErrorRaised;
            if (handler != null) handler(message);
        }

        void RaiseStateChanged()
        {
            OnPropertyChanged("CanRunOnce");
            OnPropertyChanged("IsContinuous");
        }

        void Set(ref string field, string value, string name)
        {
            if (field == value) return;
            field = value;
            OnPropertyChanged(name);
        }

        void OnPropertyChanged(string name)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(name));
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            CancellationTokenSource cts = _cts;
            _cts = null;
            if (cts != null)
            {
                cts.Cancel();
                cts.Dispose();
            }
            CloseSession();
            CloseOcsRoute();
        }
    }
}
