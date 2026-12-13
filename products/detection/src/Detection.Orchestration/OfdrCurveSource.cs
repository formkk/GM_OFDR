using System;
using Detection.Core;
using Detection.Vendor;

namespace Detection.Orchestration
{
    /// <summary>
    /// LGA50-D 曲线源：把原来散在 <see cref="MetricTableRunner"/> 里的
    /// `STOP → 排空 → START → 收帧 → 解析` 收口到这里，行为与改造前一致
    /// （一批只进一次 RAW 模式；帧长不符重试 3 次）。
    /// </summary>
    public sealed class OfdrCurveSource : ILga50CurveSource
    {
        readonly OfdrClient _ofdr;
        readonly int _boundaryTimeoutMs;
        int _pointCount;
        bool _streaming;

        public OfdrCurveSource(OfdrClient ofdr, int boundaryTimeoutMs = 3000)
        {
            if (ofdr == null) throw new ArgumentNullException("ofdr");
            if (boundaryTimeoutMs <= 0) throw new ArgumentOutOfRangeException("boundaryTimeoutMs");
            _ofdr = ofdr;
            _boundaryTimeoutMs = boundaryTimeoutMs;
        }

        /// <summary>LGA50 自身就是参考系：按数据步距、无偏移。</summary>
        public double AxisScaleM
        {
            get { return 0.0; }
        }

        public double AxisOffsetM
        {
            get { return 0.0; }
        }

        public void Begin()
        {
            _ofdr.StopAndAwaitQuiet();
            _pointCount = _ofdr.QueryPointCount();
            _ofdr.SetRawData(true);
            _streaming = false;
        }

        public double[] TryNextCurve(out string failure)
        {
            failure = null;

            for (int attempt = 1; ; attempt++)
            {
                // 先停再取下一帧；首次 START 之前不能插 STOP（RAW_DATA_ON 后立即 STOP 会导致不推流）
                if (_streaming) StopAndDrain();

                _ofdr.StartScan();
                try
                {
                    byte[] frame = _ofdr.ReadRawFrame(_pointCount);
                    _streaming = true;

                    int parseFailures;
                    double[] levels = OfdrClient.ParseRawPoints(frame, _pointCount, out parseFailures);
                    if (parseFailures > 0)
                    {
                        failure = "解析失败 " + parseFailures + " 点";
                        return null;
                    }
                    return levels;
                }
                catch (OfdrException ex)
                {
                    // 帧长不符多因 STOP 打断了在途帧：排空边界后重试，最多 3 次
                    if (ex.ErrorClass != ErrorClass.Measurement || attempt >= 3)
                    {
                        if (ex.ErrorClass == ErrorClass.Measurement)
                        {
                            failure = ex.Message;
                            return null;
                        }
                        throw;
                    }

                    StopAndDrain();
                }
            }
        }

        public void End()
        {
            try
            {
                _ofdr.Stop();
                bool found;
                _ofdr.DrainToFrameBoundary(3000, out found);
                _ofdr.AwaitQuiet();
                _ofdr.SetRawData(false);
            }
            catch (Exception)
            {
                // 收尾失败不覆盖主流程结果；设备级异常在主流程已抛出
            }
            _streaming = false;
        }

        public void Dispose()
        {
            End();
        }

        void StopAndDrain()
        {
            _ofdr.Stop();
            bool found;
            _ofdr.DrainToFrameBoundary(_boundaryTimeoutMs, out found);
        }
    }
}
