using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Detection.Core;
using Detection.Orchestration;
using Microsoft.Win32;

namespace Detection.App.Ocs.ViewModels
{
    /// <summary>峰表一行：序号、位置、RL 与状态均为显示文本，避免 UI 再做格式化。</summary>
    public sealed class CurvePeakRow
    {
        public string Number { get; set; }
        public string Position { get; set; }
        public string Level { get; set; }
        public string Status { get; set; }
    }

    /// <summary>
    /// GM-IX-GE 单页距离域曲线：单路实时采集、ROI 汇总、峰事件表与 CSV 保存。
    /// 只依赖 Orchestration 与 Core，不接触 Vendor 类型。
    /// </summary>
    public sealed class CurveViewModel : INotifyPropertyChanged, IDisposable
    {
        /// <summary>峰判定合并间隔固定 50 行，与检测平台/8 峰口径一致。</summary>
        const int PeakMergeGapRows = 50;

        /// <summary>右下角事件表只显示该距离之后的峰（0.05 m 之前为零距/连接器伪峰）。</summary>
        const double MinimumTablePositionM = 0.05;

        /// <summary>相邻峰最小间距（米）：小于该值合并为一个事件，保留较强者。</summary>
        const double MinPeakSeparationM = 0.005;

        /// <summary>旁瓣检查窗口（米）：窗口内存在高出 dropDb 的峰即判旁瓣。</summary>
        const double SidelobeWindowM = 0.010;

        /// <summary>连续采集时界面刷新上限（毫秒）：n=1 时帧率较高，避免每帧都重绘 16 万点。</summary>
        const int ContinuousRenderIntervalMs = 200;

        /// <summary>单次采集允许连续丢弃的坏帧上限；达到即判定链路异常并停止重采。</summary>
        const int MaxDiscardRetries = 10;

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
        string _statusText = "就绪";
        StatusKind _statusTone = StatusKind.Normal;

        YinXun2SingleSession _session;
        CancellationTokenSource _cts;
        Task _continuousTask;
        bool _acquiring;
        bool _disposed;

        /// <summary>连续采集中被丢弃的坏帧数（轴异常），每次启动连续采集清零。</summary>
        int _discardedFrames;

        public CurveViewModel(string sdkDirectory)
        {
            _sdkDirectory = sdkDirectory;

            // 开机默认值来自程序目录 config.txt；界面输入优先。
            DeviceConfig config = AppSettings.Current.Device;
            _spatialAverageText = config.SpatialAverageM.ToString(CultureInfo.InvariantCulture);
            _temporalAverageText = config.TemporalAverageN.ToString(CultureInfo.InvariantCulture);
            _roiStartText = config.RoiStartM.ToString("F2", CultureInfo.InvariantCulture);
            _roiEndText = config.RoiEndM.ToString("F2", CultureInfo.InvariantCulture);
            _displayMaxText = config.DisplayMaxM.ToString("F2", CultureInfo.InvariantCulture);
            DeviceSessionRegistry.DeviceTakenByOtherPage += OnDeviceTakenByOtherPage;
            UpdateReadyStatus();
        }

        /// <summary>指标表接管设备：会话已由登记处关闭，连续采集让位。</summary>
        void OnDeviceTakenByOtherPage()
        {
            if (_cts != null) StopContinuous();
        }

        /// <summary>帧就绪，由视图负责把曲线/峰/ROI 推给画布控件（附带显示上限，单位 m；单次采集需复位视窗）。</summary>
        public event Action<YinXun2SingleFrame, double, bool> FrameReady;

        /// <summary>可读错误消息，由视图弹窗展示。</summary>
        public event Action<string> ErrorRaised;

        public ObservableCollection<CurvePeakRow> PeakRows { get; } = new ObservableCollection<CurvePeakRow>();

        public string TemporalAverageText
        {
            get { return _temporalAverageText; }
            set { Set(ref _temporalAverageText, value, "TemporalAverageText"); }
        }

        /// <summary>全局测量设置：峰阈值与电平偏移，与指标表页共用。</summary>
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

        /// <summary>页面底部状态文字（采集进度、保存结果、错误摘要）。</summary>
        public string StatusText
        {
            get { return _statusText; }
            private set { Set(ref _statusText, value, "StatusText"); }
        }

        /// <summary>状态文字语气，决定状态栏颜色。</summary>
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

        /// <summary>当前帧的原始峰（未过滤旁瓣），重绘 ROI 时始终从原始峰重新过滤。</summary>
        List<Lga50Peak> _rawPeaks;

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
                return _session.Acquire(AppSettings.Current.PeakThresholdDb, PeakMergeGapRows,
                    AppSettings.Current.RoiIlSamplePoints);
            }
            catch (Exception ex) when (IsSessionLost(ex))
            {
                // 指标表刚打开/关闭过设备时，缓存句柄会失效（厂商 upringbuffer 冲突）：
                // 重建会话后重试一次，仍失败则把错误交给界面。
                CloseSession();
                EnsureSession(request, offsetDb);
                return _session.Acquire(AppSettings.Current.PeakThresholdDb, PeakMergeGapRows,
                    AppSettings.Current.RoiIlSamplePoints);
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
            DeviceSessionRegistry.Register(_session);
        }

        void CloseSession()
        {
            if (_session == null) return;
            DeviceSessionRegistry.Unregister(_session);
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

        /// <summary>
        /// 采集期间提升进程优先级：厂商 DLL 的收包线程与界面线程同进程，
        /// 平板 CPU 较弱时提升可减少收包饿死导致的丢样本。
        /// </summary>
        static void BoostPriority()
        {
            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.AboveNormal; }
            catch (Exception) { }
        }

        static void RestorePriority()
        {
            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Normal; }
            catch (Exception) { }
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
            BoostPriority();
            RaiseStateChanged();
            SetStatus("采集中…", StatusKind.Accent);
            try
            {
                int discarded = 0;
                YinXun2SingleFrame frame;
                while (true)
                {
                    try
                    {
                        frame = await Task.Run(() => AcquireFrame(request));
                        break;
                    }
                    catch (DetectionException ex) when (ex.ErrorClass == ErrorClass.Measurement)
                    {
                        // 轴/帧校验异常（疑似网络或 CPU 丢样本）：只写日志并重采，不打断界面状态。
                        discarded++;
                        AppLog.Write("单次采集丢弃第 " + discarded.ToString(CultureInfo.InvariantCulture)
                            + " 帧：" + ex.Message);
                        if (discarded >= MaxDiscardRetries)
                        {
                            SetStatus("采集失败", StatusKind.Danger);
                            RaiseError("连续丢弃 " + MaxDiscardRetries.ToString(CultureInfo.InvariantCulture)
                                + " 帧：帧校验持续未通过（距离轴或峰位不一致），链路可能不通畅，请检查网卡（建议千兆有线）");
                            return;
                        }
                    }
                }

                RenderFrame(frame, true);
                SetStatus("采集完成 · " + frame.AcquireMs.ToString("F0", CultureInfo.InvariantCulture)
                    + " ms · 平均 " + frame.AverageCount.ToString(CultureInfo.InvariantCulture) + " 帧",
                    StatusKind.Success);
            }
            catch (Exception ex)
            {
                SetStatus("采集失败", StatusKind.Danger);
                RaiseError("采集失败：" + ex.Message);
            }
            finally
            {
                _acquiring = false;
                RestorePriority();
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
            _discardedFrames = 0;
            ContinuousButtonText = "停止";
            ContinuousButtonGlyph = "■";
            SetStatus("连续采集运行中", StatusKind.Accent);
            RaiseStateChanged();
            _continuousTask = ContinuousLoopAsync(request, _cts.Token);
        }

        void StopContinuous()
        {
            CancellationTokenSource cts = _cts;
            if (cts == null) return;
            cts.Cancel();
        }

        /// <summary>
        /// 连续采集状态：每秒刷新一次帧率、单帧耗时与更新时间；超过 1 s 没有好帧则提示数据中断。
        /// 丢弃明细只写日志，不在这里展示。
        /// </summary>
        void ReportContinuousStatus(Stopwatch clock, long lastGoodMs, ref long lastStatusMs,
            ref int frames, ref double acquireMs, uint averageCount)
        {
            long nowMs = clock.ElapsedMilliseconds;
            if (nowMs - lastStatusMs < 1000) return;

            double span = Math.Max(0.001, (nowMs - lastStatusMs) / 1000.0);
            if (frames > 0)
            {
                SetStatus("连续采集运行中 · " + (frames / span).ToString("F1", CultureInfo.InvariantCulture)
                    + " 帧/s · 单帧 " + (acquireMs / frames).ToString("F0", CultureInfo.InvariantCulture)
                    + " ms · 时间平均 " + averageCount.ToString(CultureInfo.InvariantCulture)
                    + " · 更新 " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                    StatusKind.Accent);
            }
            else
            {
                SetStatus("连续采集 · 数据中断 " + ((nowMs - lastGoodMs) / 1000.0)
                    .ToString("F0", CultureInfo.InvariantCulture) + " s", StatusKind.Danger);
            }

            lastStatusMs = nowMs;
            frames = 0;
            acquireMs = 0;
        }

        async Task ContinuousLoopAsync(AcquireRequest request, CancellationToken token)
        {
            BoostPriority();
            Stopwatch clock = Stopwatch.StartNew();
            long lastRenderMs = 0;
            long lastStatusMs = 0;
            long lastGoodMs = 0;
            int framesInWindow = 0;
            double windowAcquireMs = 0;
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
                    catch (DetectionException ex) when (ex.ErrorClass == ErrorClass.Measurement)
                    {
                        // 坏帧只丢弃并写日志，继续采下一帧；状态栏只反映是否还在出帧。
                        _discardedFrames++;
                        AppLog.Write("连续采集丢弃第 " + _discardedFrames.ToString(CultureInfo.InvariantCulture)
                            + " 帧：" + ex.Message);
                        ReportContinuousStatus(clock, lastGoodMs, ref lastStatusMs,
                            ref framesInWindow, ref windowAcquireMs, 0u);
                        continue;
                    }
                    catch (Exception ex)
                    {
                        // 设备被指标表接管时会话被关闭，属正常让位，不再弹错。
                        if (token.IsCancellationRequested) break;
                        RaiseError("采集失败：" + ex.Message);
                        break;
                    }

                    lastGoodMs = clock.ElapsedMilliseconds;
                    framesInWindow++;
                    windowAcquireMs += frame.AcquireMs;
                    ReportContinuousStatus(clock, lastGoodMs, ref lastStatusMs,
                        ref framesInWindow, ref windowAcquireMs, frame.AverageCount);

                    // 界面刷新限频：丢掉中间帧只画最新一帧，减少界面线程对收包线程的抢占。
                    if (clock.ElapsedMilliseconds - lastRenderMs >= ContinuousRenderIntervalMs)
                    {
                        lastRenderMs = clock.ElapsedMilliseconds;
                        RenderFrame(frame, false);
                    }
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
                RestorePriority();
                ContinuousButtonText = "连续采集";
                ContinuousButtonGlyph = "▶▶";
                CancellationTokenSource cts = _cts;
                _cts = null;
                if (cts != null) cts.Dispose();
                if (_statusTone != StatusKind.Normal) SetStatus("连续采集已停止", StatusKind.Normal);
                RaiseStateChanged();
            }
        }

        /// <summary>
        /// A/B 拖动结束后更新 ROI：只用缓存帧重算 IL/RL 并重绘，不触发采集，也不打断连续采集。
        /// </summary>
        public void ApplyCursors(double a, double b)
        {
            if (_disposed || b <= a) return;

            RoiStartText = ClampMeters(a).ToString("F2", CultureInfo.InvariantCulture);
            RoiEndText = ClampMeters(b).ToString("F2", CultureInfo.InvariantCulture);
            RefreshRoiFromCurrentFrame();
        }

        /// <summary>ROI 起终点变化后：用当前帧数据重算 IL/RL 并重绘曲线与峰表（不采集）。</summary>
        public void RefreshRoiFromCurrentFrame()
        {
            if (_disposed) return;
            YinXun2SingleFrame frame = LastFrame;
            if (frame == null) return;
            RenderFrame(frame, false);
        }

        // ---------------- 渲染 ----------------

        void RenderFrame(YinXun2SingleFrame frame, bool resetView)
        {
            bool newFrame = !ReferenceEquals(frame, LastFrame);
            if (newFrame)
            {
                _rawPeaks = frame.Peaks;
                LastFrame = frame;
            }

            ApplyRoiToFrame(frame);

            // 峰与峰表只在新帧时重建：ROI 变化（拖游标/改输入框）不影响峰，跳过可省掉整表刷新。
            if (newFrame) RebuildPeaks(frame);

            Action<YinXun2SingleFrame, double, bool> handler = FrameReady;
            if (handler != null) handler(frame, ReadMetersOr(DisplayMaxText, 12.0), resetView);
        }

        /// <summary>
        /// 由 <see cref="_rawPeaks"/> 重建峰事件表与曲线峰：过滤旁瓣、剔除 0.05 m 前的伪峰并按距离编号。
        /// 新帧与阈值变化都走这里，保证曲线、峰表与阈值口径一致。
        /// </summary>
        void RebuildPeaks(YinXun2SingleFrame frame)
        {
            double pitch = frame.PitchM > 0 ? frame.PitchM : YinXun2Station.NativePitchM;
            List<PeakEvent> events = PeakEventFilter.Apply(_rawPeaks, pitch,
                MinPeakSeparationM, SidelobeWindowM, SidelobeDropDb);

            // 曲线只画有效事件（旁瓣不画），事件表则全部列出并标注状态。
            var plotPeaks = new List<Lga50Peak>();
            foreach (PeakEvent item in events)
            {
                if (item.Status != PeakEventStatus.Sidelobe) plotPeaks.Add(item.Peak);
            }
            frame.Peaks = plotPeaks;

            PeakRows.Clear();
            int number = 0;
            foreach (PeakEvent item in events)
            {
                Lga50Peak peak = item.Peak;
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

                PeakRows.Add(new CurvePeakRow
                {
                    Number = label,
                    Position = positionM.ToString("F5", CultureInfo.InvariantCulture),
                    Level = peak.Db.ToString("F2", CultureInfo.InvariantCulture),
                    Status = PeakStatusText(item.Status)
                });
            }
        }

        /// <summary>
        /// 水平参考线拖动结束：参考线即峰判定阈值，用缓存帧按新阈值重新选峰并重建峰表，不采集。
        /// 阈值同时写回设置，后续采集沿用。
        /// </summary>
        public void ApplyPeakThreshold(double thresholdDb)
        {
            if (_disposed || double.IsNaN(thresholdDb) || double.IsInfinity(thresholdDb)) return;

            Settings.PeakThresholdText = thresholdDb.ToString("0.###", CultureInfo.InvariantCulture);

            YinXun2SingleFrame frame = LastFrame;
            if (frame == null) return;

            frame.ThresholdDb = thresholdDb;
            _rawPeaks = Lga50Metrics.FindPeaks(frame.LevelsDb, thresholdDb, PeakMergeGapRows);
            RebuildPeaks(frame);
            // 峰集合变化会影响 ROI 窗口的避峰结果，IL 必须同步重算（仍只用缓存帧）。
            ApplyRoiToFrame(frame);

            Action<YinXun2SingleFrame, double, bool> handler = FrameReady;
            if (handler != null) handler(frame, ReadMetersOr(DisplayMaxText, 12.0), false);
        }

        /// <summary>
        /// 用界面 ROI 与当前帧数据重算 IL/RL 并写回帧；ROI 非法时保留上一组数值。
        /// IL：取样点数 &gt; 0 时为段首/段尾各 k 点均值之差（窗口内检出峰自动跳过）；
        /// = 0 时用本帧采集到的厂商汇总值（采集后拖动过 ROI 则显示 -- dB）。
        /// RL = 段内线性功率积分（见 RoiMetrics）。
        /// </summary>
        void ApplyRoiToFrame(YinXun2SingleFrame frame)
        {
            double startM;
            double endM;
            if (!TryReadRoi(out startM, out endM)) return;

            double nativeStart = startM + InternalReferencePeakM;
            double nativeEnd = endM + InternalReferencePeakM;

            int samplePoints = Settings.RoiIlSamplePoints;
            double ilDb;
            double rlDb;
            RoiMetrics.Compute(frame.LevelsDb, frame.DistanceM, nativeStart, nativeEnd,
                out ilDb, out rlDb, frame.PowerPrefix, _rawPeaks, samplePoints);
            if (samplePoints == 0)
            {
                bool sameRoi = Math.Abs(nativeStart - frame.AcquiredRoiStartM) <= 1e-9
                    && Math.Abs(nativeEnd - frame.AcquiredRoiEndM) <= 1e-9;
                ilDb = sameRoi ? frame.VendorRoiIlDb : double.NaN;
            }

            frame.RoiStartM = nativeStart;
            frame.RoiEndM = nativeEnd;
            frame.RoiIlDb = ilDb;
            frame.RoiRlDb = rlDb;

            IlText = FormatDb(ilDb);
            RlText = FormatDb(rlDb);
        }

        bool TryReadRoi(out double startM, out double endM)
        {
            startM = 0.0;
            endM = 0.0;
            string error;
            double start;
            double end;
            if (!TryReadMeters(RoiStartText, "ROI 起点", out start, out error)) return false;
            if (!TryReadMeters(RoiEndText, "ROI 终点", out end, out error)) return false;
            if (end <= start) return false;
            startM = start;
            endM = end;
            return true;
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
                SetStatus("已保存：" + dialog.FileName, StatusKind.Success);
            }
            catch (Exception ex)
            {
                SetStatus("保存失败", StatusKind.Danger);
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

        void RaiseError(string message)
        {
            Action<string> handler = ErrorRaised;
            if (handler != null) handler(message);
        }

        void SetStatus(string text, StatusKind kind)
        {
            StatusText = text;
            StatusTone = kind;
        }

        void UpdateReadyStatus()
        {
            if (string.IsNullOrEmpty(_sdkDirectory))
            {
                SetStatus("未找到 SDK 目录（references/YinXun_2/customer）", StatusKind.Danger);
                return;
            }
            SetStatus("就绪", StatusKind.Normal);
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
            DeviceSessionRegistry.DeviceTakenByOtherPage -= OnDeviceTakenByOtherPage;

            CancellationTokenSource cts = _cts;
            _cts = null;
            if (cts != null)
            {
                cts.Cancel();
                cts.Dispose();
            }
            CloseSession();
        }
    }
}
