using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Detection.Core;
using Detection.Vendor;

namespace Detection.Orchestration
{
    /// <summary>一次标定的结果：成功的模板 + 没有有效信号的端口 + 由实测推导的阈值。</summary>
    public sealed class JumperCaptureResult
    {
        public JumperBinding Binding;
        public List<int> FailedPorts = new List<int>();
        public JumperThresholdAdvice Advice;
    }

    /// <summary>
    /// 原始帧采集结果。帧按 <c>inXX_outYY/frame_XXX.bin</c> 落盘，附 manifest.csv 与 meta.txt，
    /// 供离线建数据集；不产生台账、不影响特征参数。
    /// </summary>
    public sealed class JumperRawCaptureResult
    {
        public string OutDir;
        public int FramesPerPort;

        /// <summary>本次采集的路径数：固定输入为 8，输入轮询为 64。</summary>
        public int RouteCount;

        /// <summary>是否轮询了 1×8 的 CH1~CH8。</summary>
        public bool PollInputs;

        /// <summary>设备本次上报的点数；采集前失败则为 0。</summary>
        public int PointCount;

        /// <summary>实际落盘帧数（含所有路径）。</summary>
        public int SavedFrames;

        /// <summary>落盘帧数少于请求帧数的路径，形如 <c>IN02-OUT03</c>。</summary>
        public List<string> FailedRoutes = new List<string>();
    }

    /// <summary>
    /// 跳线标定/检查运行器：固定输入通道、逐 OUT 口单通，取跳线本体段做指纹。
    /// 采集序列与 <see cref="MetricTableRunner"/> 一致：STOP 静默门禁 → 逐帧 START。
    /// 一批只进一次 RAW 模式；无论成功失败都还原 OCS 光路。
    /// </summary>
    public sealed class JumperMaintenanceRunner : IDisposable
    {
        readonly string _host;
        readonly OfdrClient _ofdr;
        readonly Ocs1x8Client _ocs1x8;
        readonly Ocs8x8Client _ocs8x8;
        bool _disposed;

        JumperMaintenanceRunner(string host, OfdrClient ofdr, Ocs1x8Client ocs1x8, Ocs8x8Client ocs8x8)
        {
            _host = host;
            _ofdr = ofdr;
            _ocs1x8 = ocs1x8;
            _ocs8x8 = ocs8x8;
        }

        public static JumperMaintenanceRunner Create(string ofdrHost, string port1x8, string port8x8)
        {
            var ofdr = new OfdrClient(new OfdrTcpTransport(ofdrHost, 4300), 2000, 150, 8000);
            var ocs1x8 = new Ocs1x8Client(new OcsSerialTransport(port1x8, 9600), 300);
            var ocs8x8 = new Ocs8x8Client(new OcsSerialTransport(port8x8, 115200), 300);
            try
            {
                ofdr.Connect();
                ocs1x8.Open();
                ocs8x8.Open();
            }
            catch
            {
                ofdr.Dispose();
                ocs1x8.Dispose();
                ocs8x8.Dispose();
                throw;
            }
            return new JumperMaintenanceRunner(ofdrHost, ofdr, ocs1x8, ocs8x8);
        }

        /// <summary>逐个 OUT 口采集并生成跳线库（每口注册为一根新跳线）。参数快照写入绑定文件。</summary>
        public JumperCaptureResult CaptureBinding(JumperFingerprintConfig config,
            Action<int, string> onPort, CancellationToken cancel)
        {
            if (config == null) throw new ArgumentNullException("config");
            config.Validate();

            var result = new JumperCaptureResult
            {
                Binding = new JumperBinding
                {
                    CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                    Config = config.Clone()
                }
            };

            var ports = new List<int>();
            for (int port = 1; port <= 8; port++) ports.Add(port);

            JumperMeasurement[] measured = MeasurePorts(config, ports, onPort, cancel);
            foreach (JumperMeasurement m in measured)
            {
                if (m == null) continue;
                if (m.Vector == null)
                {
                    result.FailedPorts.Add(m.Port);
                    continue;
                }
                // 首次建库：每个 OUT 口一根跳线，自动编号并登记工况表
                result.Binding.Register(new JumperMeasurement
                {
                    Port = m.Port,
                    FarM = m.FarM,
                    Samples = m.Samples,
                    Repeatability = m.Repeatability,
                    Vector = m.Vector
                }, null);
            }

            // 阈值由本次标定的分半重复性与口间相似度推导，不用拍脑袋的绝对值
            result.Advice = JumperFingerprint.AdviseThresholds(measured, config.MaxShift);
            result.Binding.Config.MinSimilarity = result.Advice.MinSimilarity;
            result.Binding.Config.MinMargin = result.Advice.MinMargin;
            return result;
        }

        /// <summary>只提取一个 OUT 口，供部分更换时单根登记。</summary>
        public JumperMeasurement MeasurePort(JumperFingerprintConfig config, int port,
            Action<int, string> onPort, CancellationToken cancel)
        {
            if (config == null) throw new ArgumentNullException("config");
            if (port < 1 || port > 8) throw new ArgumentOutOfRangeException("port", "OUT 口须在 1~8 之间");
            config.Validate();

            JumperMeasurement[] measured = MeasurePorts(config, new[] { port }, onPort, cancel);
            return measured[port - 1];
        }

        /// <summary>
        /// 用绑定文件里的特征参数重新采集并比对。检查必须复用标定时的特征参数，
        /// 否则两边的向量不在同一坐标系，比对无意义；判定阈值可由调用方在
        /// <see cref="JumperBinding.Config"/> 上先行覆盖。
        /// </summary>
        public JumperCheckRow[] Check(JumperBinding binding,
            Action<int, string> onPort, CancellationToken cancel)
        {
            if (binding == null) throw new ArgumentNullException("binding");
            binding.Config.Validate();

            JumperMeasurement[] measured = MeasurePorts(binding.Config, new[] { 1, 2, 3, 4, 5, 6, 7, 8 }, onPort, cancel);
            return JumperFingerprint.Compare(binding, measured);
        }

        /// <summary>
        /// 开发用：逐条路径采集 <paramref name="frames"/> 帧原始曲线并原样落盘。
        /// <paramref name="pollInputs"/> 为 false 时固定 <see cref="JumperFingerprintConfig.InputChannel"/> 扫 8 个 OUT 口；
        /// 为 true 时 1×8 轮询 CH1~CH8，共 8×8 = 64 条路径。
        /// 目录结构 <c>in01_out01/frame_000.bin</c>，附 manifest.csv 与 meta.txt，供离线建数据集。
        /// 只切光路与收帧，不做特征提取，也不读写台账。
        /// </summary>
        public JumperRawCaptureResult CaptureRaw(JumperFingerprintConfig config, int frames, string outDir,
            bool pollInputs, Action<int, string> onRoute, CancellationToken cancel)
        {
            if (config == null) throw new ArgumentNullException("config");
            if (frames < 1 || frames > 64) throw new ArgumentOutOfRangeException("frames", "每口帧数须在 1~64 之间");
            if (string.IsNullOrWhiteSpace(outDir)) throw new ArgumentException("保存目录不能为空", "outDir");
            config.Validate();
            Directory.CreateDirectory(outDir);

            var inputs = new List<int>();
            if (pollInputs)
            {
                for (int input = 1; input <= 8; input++) inputs.Add(input);
            }
            else
            {
                inputs.Add(config.InputChannel);
            }

            var result = new JumperRawCaptureResult
            {
                OutDir = outDir,
                FramesPerPort = frames,
                RouteCount = inputs.Count * 8,
                PollInputs = pollInputs
            };
            var manifest = new List<string>();
            manifest.Add("route,in,out,frame,bytes,file,state_1x8,state_8x8,ts_utc");
            string startedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            int original1x8 = _ocs1x8.QueryState().Output;
            Ocs8x8State original8x8 = _ocs8x8.QueryAll();
            bool rawOn = false;
            bool scanDone = false;

            try
            {
                _ofdr.StopAndAwaitQuiet();
                result.PointCount = _ofdr.QueryPointCount();
                _ofdr.SetRawData(true);
                rawOn = true;

                foreach (int input in inputs)
                {
                    for (int port = 1; port <= 8; port++)
                    {
                        cancel.ThrowIfCancellationRequested();
                        SelectRoute(input, port);
                        Thread.Sleep(200);

                        string state1x8 = _ocs1x8.QueryState().ToString();
                        string state8x8 = _ocs8x8.QueryAll().ToString();
                        string dirName = "in" + input.ToString("00", CultureInfo.InvariantCulture) +
                            "_out" + port.ToString("00", CultureInfo.InvariantCulture);
                        string dir = Path.Combine(outDir, dirName);
                        Directory.CreateDirectory(dir);
                        int route = (input - 1) * 8 + port;

                        int saved = 0;
                        for (int k = 0; k < frames; k++)
                        {
                            cancel.ThrowIfCancellationRequested();
                            try
                            {
                                byte[] frame = ReadOneFrame(result.PointCount, ref scanDone);
                                string name = "frame_" + k.ToString("000", CultureInfo.InvariantCulture) + ".bin";
                                File.WriteAllBytes(Path.Combine(dir, name), frame);
                                saved++;
                                result.SavedFrames++;
                                manifest.Add(string.Join(",",
                                    route.ToString(CultureInfo.InvariantCulture),
                                    input.ToString(CultureInfo.InvariantCulture),
                                    port.ToString(CultureInfo.InvariantCulture),
                                    k.ToString(CultureInfo.InvariantCulture),
                                    frame.Length.ToString(CultureInfo.InvariantCulture),
                                    dirName + "/" + name,
                                    state1x8.Replace(",", ";"),
                                    state8x8.Replace(",", ";"),
                                    DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)));
                            }
                            catch (OfdrException ex)
                            {
                                // 单帧失步不终止整轮；缺帧由 manifest 行数与 FailedPorts 体现
                                if (ex.ErrorClass != ErrorClass.Measurement) throw;
                            }

                            if (onRoute != null)
                            {
                                onRoute(port, "IN" + input.ToString(CultureInfo.InvariantCulture) + " " +
                                    saved.ToString(CultureInfo.InvariantCulture) + "/" +
                                    frames.ToString(CultureInfo.InvariantCulture) + " 帧");
                            }
                        }
                        if (saved < frames)
                        {
                            result.FailedRoutes.Add(string.Format(CultureInfo.InvariantCulture,
                                "IN{0:00}-OUT{1:00}", input, port));
                        }
                    }
                }
            }
            finally
            {
                SafeShutdown(ref rawOn);
                TryRestore(original1x8, original8x8);
                File.WriteAllLines(Path.Combine(outDir, "manifest.csv"), manifest, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(outDir, "meta.txt"),
                    "host=" + _host + Environment.NewLine +
                    "mode=" + (pollInputs ? "in8_out8" : "in" + config.InputChannel + "_out8") + Environment.NewLine +
                    "routes=" + result.RouteCount.ToString(CultureInfo.InvariantCulture) + Environment.NewLine +
                    "point_count=" + result.PointCount.ToString(CultureInfo.InvariantCulture) + Environment.NewLine +
                    "frames_per_route=" + frames.ToString(CultureInfo.InvariantCulture) + Environment.NewLine +
                    "started_utc=" + startedUtc + Environment.NewLine +
                    "finished_utc=" + DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + Environment.NewLine,
                    new UTF8Encoding(false));
            }
            return result;
        }

        /// <summary>把 1×8 与 8×8 切到「IN{input} → OUT{port}」，并回读确认。</summary>
        void SelectRoute(int input, int port)
        {
            _ocs1x8.SetOutput(input);
            var matrix = new int[8];
            matrix[input - 1] = port;
            _ocs8x8.SetMatrix(matrix);

            if (_ocs1x8.QueryState().Output != input)
                throw new InvalidOperationException("1×8 回读与请求不一致");
            if (_ocs8x8.QueryOutput(input) != port)
                throw new InvalidOperationException("8×8 回读与请求不一致：IN" + input + "≠OUT" + port);
        }

        JumperMeasurement[] MeasurePorts(JumperFingerprintConfig cfg, IList<int> ports,
            Action<int, string> onPort, CancellationToken cancel)
        {
            var results = new JumperMeasurement[8];
            int original1x8 = _ocs1x8.QueryState().Output;
            Ocs8x8State original8x8 = _ocs8x8.QueryAll();
            bool rawOn = false;
            bool scanDone = false;

            try
            {
                _ofdr.StopAndAwaitQuiet();
                int pointCount = _ofdr.QueryPointCount();
                _ofdr.SetRawData(true);
                rawOn = true;

                int loRow = cfg.RowOf(cfg.AnchorLowM);
                int hiRow = cfg.RowOf(cfg.AnchorHighM);

                foreach (int port in ports)
                {
                    cancel.ThrowIfCancellationRequested();

                    SelectRoute(cfg.InputChannel, port);
                    Thread.Sleep(200);
                    PrewarmFrame(pointCount, ref scanDone);

                    var vectors = new List<float[]>();
                    var farRows = new List<int>();
                    var prominences = new List<double>();
                    var stats = new List<JumperFrameStat>();
                    for (int f = 0; f < cfg.Frames; f++)
                    {
                        cancel.ThrowIfCancellationRequested();
                        byte[] frame = ReadOneFrame(pointCount, ref scanDone);

                        int failures;
                        double[] levels = OfdrClient.ParseRawPoints(frame, pointCount, out failures);
                        if (failures > 0) continue;

                        int anchor = JumperFingerprint.FindAnchorRow(levels, loRow, hiRow);
                        if (anchor < 0) continue;

                        float[] vector = JumperFingerprint.Extract(levels, anchor, cfg);
                        if (vector == null) continue;

                        vectors.Add(vector);
                        farRows.Add(anchor);
                        double prominence = JumperFingerprint.PeakProminenceDb(levels, anchor, cfg);
                        if (!double.IsNaN(prominence)) prominences.Add(prominence);
                        stats.Add(new JumperFrameStat
                        {
                            Index = f + 1,
                            AnchorM = anchor * cfg.PitchM,
                            ProminenceDb = prominence
                        });
                    }

                    float[] averaged = JumperFingerprint.Average(vectors);
                    if (averaged != null)
                    {
                        for (int i = 0; i < stats.Count; i++)
                            stats[i].TemplateCosine = JumperFingerprint.ShiftedCosine(vectors[i], averaged, cfg.MaxShift);
                    }
                    results[port - 1] = new JumperMeasurement
                    {
                        Port = port,
                        Vector = averaged,
                        Samples = vectors.Count,
                        Repeatability = JumperFingerprint.Repeatability(vectors, cfg.MaxShift),
                        WorstPair = JumperFingerprint.WorstPairSimilarity(vectors, cfg.MaxShift),
                        TrimmedWorstPair = JumperFingerprint.TrimmedWorstPair(vectors, cfg.MaxShift),
                        PeakProminenceDb = Median(prominences),
                        FrameStats = stats,
                        FarM = averaged == null ? double.NaN : Mean(farRows) * cfg.PitchM
                    };
                    if (onPort != null)
                    {
                        onPort(port, averaged == null
                            ? "无有效帧"
                            : vectors.Count.ToString(CultureInfo.InvariantCulture) + "/" +
                              cfg.Frames.ToString(CultureInfo.InvariantCulture) + " 帧");
                    }
                }
            }
            finally
            {
                SafeShutdown(ref rawOn);
                TryRestore(original1x8, original8x8);
            }
            return results;
        }

        void SafeShutdown(ref bool rawOn)
        {
            try
            {
                _ofdr.Stop();
                bool found;
                _ofdr.DrainToFrameBoundary(3000, out found);
                _ofdr.DrainIncoming(200);
                if (rawOn) _ofdr.SetRawData(false);
                rawOn = false;
            }
            catch (Exception)
            {
                // 收尾失败不覆盖主流程结果
            }
        }

        void TryRestore(int channel, Ocs8x8State matrix)
        {
            try
            {
                _ocs1x8.SetOutput(channel);
                _ocs8x8.SetMatrix(matrix.Outputs);
            }
            catch (Exception)
            {
                // 还原失败交由上层提示；此处不掩盖原始异常
            }
        }

        /// <summary>
        /// 路由切换后丢弃一帧：收满一帧原始曲线实测 450~801 ms，而机械切换后只稳定等待 200 ms，
        /// 第一次 START 可能仍取到切换前的在途扫描。丢一帧的成本是一个扫描周期，
        /// 换来正式帧全部来自切换之后。预热帧失败只做重新同步，不改变本口结论。
        /// </summary>
        void PrewarmFrame(int pointCount, ref bool scanDone)
        {
            try
            {
                ReadOneFrame(pointCount, ref scanDone);
            }
            catch (OfdrException ex)
            {
                if (ex.ErrorClass != ErrorClass.Measurement) throw;
                Flush();
            }
        }

        /// <summary>取一帧；失步后必须把在途字节彻底排空，否则下一次 START 仍从半帧开始。</summary>
        byte[] ReadOneFrame(int pointCount, ref bool scanDone)
        {
            for (int attempt = 1; ; attempt++)
            {
                if (scanDone) Flush();
                _ofdr.StartScan();
                scanDone = true;
                try
                {
                    return _ofdr.ReadRawFrame(pointCount);
                }
                catch (OfdrException ex)
                {
                    if (ex.ErrorClass != ErrorClass.Measurement || attempt >= 3) throw;
                    Flush();
                }
            }
        }

        void Flush()
        {
            _ofdr.Stop();
            bool found;
            _ofdr.DrainToFrameBoundary(3000, out found);
            _ofdr.DrainIncoming(200);
        }

        static double Mean(List<int> values)
        {
            if (values.Count == 0) return double.NaN;
            double sum = 0;
            foreach (int v in values) sum += v;
            return sum / values.Count;
        }

        static double Median(List<double> values)
        {
            if (values == null || values.Count == 0) return double.NaN;
            var copy = new List<double>(values);
            copy.Sort();
            int mid = copy.Count / 2;
            return copy.Count % 2 == 1 ? copy[mid] : 0.5 * (copy[mid - 1] + copy[mid]);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _ofdr.Dispose();
            _ocs1x8.Dispose();
            _ocs8x8.Dispose();
        }
    }
}
