using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Detection.Core;
using Detection.Vendor;

namespace Detection.Tests
{
    /// <summary>
    /// 指纹采集（仅手动触发）：逐路单通，连续抓取 N 帧原始曲线落盘。
    /// 用法：Detection.Tests --live-capture [host] [frames] [outDir] [settleMs] [inChannel] [outChannel]
    ///   inChannel=0 且 outChannel=0：按 IN j → OUT j 取 8 路；
    ///   inChannel=1..8：固定该输入，只扫 OUT 1..8；
    ///   outChannel=1..8：固定该输出，只扫 IN 1..8（用于判断特征属于「口」还是「(i,j) 路由」）。
    /// 输出：outDir/route_XX/frame_XXX.bin + manifest.csv + meta.txt
    /// 采集序列与 <see cref="MetricTableRunner"/> 一致：STOP 静默门禁 → 每帧 START 取一帧。
    /// </summary>
    internal static class LiveCapture
    {
        public static int Run(string host, int framesPerRoute, string outDir, int settleMs,
            int inChannel, int outChannel)
        {
            if (framesPerRoute <= 0) throw new ArgumentOutOfRangeException("framesPerRoute");
            if (string.IsNullOrWhiteSpace(outDir)) throw new ArgumentException("outDir 不能为空", "outDir");
            if (settleMs < 0) throw new ArgumentOutOfRangeException("settleMs");
            if (inChannel < 0 || inChannel > 8) throw new ArgumentOutOfRangeException("inChannel");
            if (outChannel < 0 || outChannel > 8) throw new ArgumentOutOfRangeException("outChannel");
            if (inChannel > 0 && outChannel > 0) throw new ArgumentException("不能同时固定输入和输出");

            Directory.CreateDirectory(outDir);

            var ofdr = new OfdrClient(new OfdrTcpTransport(host, 4300), 2000, 150, 8000);
            var ocs1x8 = new Ocs1x8Client(new OcsSerialTransport("COM4", 9600), 300);
            var ocs8x8 = new Ocs8x8Client(new OcsSerialTransport("COM3", 115200), 300);

            var manifest = new List<string>();
            manifest.Add("route,in,out,frame,bytes,file,state_1x8,state_8x8,ts_utc");

            string startedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            int pointCount = 0;
            int original1x8 = 0;
            var original8x8 = new int[8];
            bool rawOn = false;

            try
            {
                ofdr.Connect();
                ocs1x8.Open();
                ocs8x8.Open();

                original1x8 = ocs1x8.QueryState().Output;
                Ocs8x8State state8 = ocs8x8.QueryAll();
                for (int i = 0; i < 8; i++) original8x8[i] = state8.Outputs[i];
                Console.WriteLine("原始状态 1x8=CH" + original1x8 + "  8x8=" + state8);

                ofdr.StopAndAwaitQuiet();
                pointCount = ofdr.QueryPointCount();
                ofdr.SetRawData(true);
                rawOn = true;
                Console.WriteLine("点数=" + pointCount + " 每路帧数=" + framesPerRoute +
                    " 模式=" + (outChannel > 0 ? "固定OUT" + outChannel + "扫IN" :
                                inChannel > 0 ? "固定IN" + inChannel + "扫OUT" : "随路(IN=OUT)") +
                    " 输出=" + outDir);

                bool scanDone = false;
                for (int route = 1; route <= 8; route++)
                {
                    int source = outChannel > 0 ? route : (inChannel == 0 ? route : inChannel);
                    int target = outChannel > 0 ? outChannel : route;
                    ocs1x8.SetOutput(source);

                    // 整矩阵只连通当前一路：单路命令会静默清掉其它占用者
                    var matrix = new int[8];
                    matrix[source - 1] = target;
                    ocs8x8.SetMatrix(matrix);

                    if (settleMs > 0) System.Threading.Thread.Sleep(settleMs);

                    string readBack1 = ocs1x8.QueryState().ToString();
                    string readBack8 = ocs8x8.QueryAll().ToString();
                    if (ocs1x8.QueryState().Output != source)
                        throw new InvalidOperationException("1x8 回读与请求不一致：" + readBack1);

                    string dir = Path.Combine(outDir, "route_" + route.ToString("00", CultureInfo.InvariantCulture));
                    Directory.CreateDirectory(dir);
                    Console.WriteLine("OUT" + route + "  " + readBack1 + "  " + readBack8);

                    for (int k = 0; k < framesPerRoute; k++)
                    {
                        byte[] frame = ReadOneFrame(ofdr, pointCount, ref scanDone);
                        string name = "frame_" + k.ToString("000", CultureInfo.InvariantCulture) + ".bin";
                        File.WriteAllBytes(Path.Combine(dir, name), frame);
                        manifest.Add(string.Join(",",
                            route.ToString(CultureInfo.InvariantCulture),
                            source.ToString(CultureInfo.InvariantCulture),
                            route.ToString(CultureInfo.InvariantCulture),
                            k.ToString(CultureInfo.InvariantCulture),
                            frame.Length.ToString(CultureInfo.InvariantCulture),
                            "route_" + route.ToString("00", CultureInfo.InvariantCulture) + "/" + name,
                            readBack1.Replace(",", ";"),
                            readBack8.Replace(",", ";"),
                            DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)));
                        Console.WriteLine("  frame " + (k + 1) + "/" + framesPerRoute + " " + frame.Length + " B");
                    }
                }
            }
            finally
            {
                try
                {
                    ofdr.Stop();
                    bool found;
                    ofdr.DrainToFrameBoundary(3000, out found);
                    ofdr.AwaitQuiet();
                    if (rawOn) ofdr.SetRawData(false);
                }
                catch (Exception ex) { Console.WriteLine("收尾: " + ex.Message); }

                try
                {
                    ocs1x8.SetOutput(original1x8);
                    ocs8x8.SetMatrix(original8x8);
                    Console.WriteLine("已还原 1x8=" + ocs1x8.QueryState() + "  8x8=" + ocs8x8.QueryAll());
                }
                catch (Exception ex) { Console.WriteLine("还原失败: " + ex.Message); }

                File.WriteAllLines(Path.Combine(outDir, "manifest.csv"), manifest, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(outDir, "meta.txt"),
                    "host=" + host + Environment.NewLine +
                    "point_count=" + pointCount.ToString(CultureInfo.InvariantCulture) + Environment.NewLine +
                    "frames_per_route=" + framesPerRoute.ToString(CultureInfo.InvariantCulture) + Environment.NewLine +
                    "started_utc=" + startedUtc + Environment.NewLine +
                    "finished_utc=" + DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + Environment.NewLine,
                    new UTF8Encoding(false));

                ofdr.Dispose();
                ocs1x8.Dispose();
                ocs8x8.Dispose();
            }

            Console.WriteLine("完成：" + (manifest.Count - 1) + " 帧");
            return 0;
        }

        static byte[] ReadOneFrame(OfdrClient ofdr, int pointCount, ref bool scanDone)
        {
            for (int attempt = 1; ; attempt++)
            {
                if (scanDone)
                {
                    Flush(ofdr);
                }

                ofdr.StartScan();
                scanDone = true;

                try
                {
                    return ofdr.ReadRawFrame(pointCount);
                }
                catch (OfdrException ex)
                {
                    if (ex.ErrorClass != ErrorClass.Measurement || attempt >= 3) throw;
                    // 失步后必须把在途字节彻底排空，否则下一次 START 仍从半帧开始
                    Flush(ofdr);
                }
            }
        }

        /// <summary>停扫并把链路排空到连续 200 ms 无新数据，避免半帧污染下一帧。</summary>
        static void Flush(OfdrClient ofdr)
        {
            ofdr.Stop();
            bool found;
            ofdr.DrainToFrameBoundary(3000, out found);
            ofdr.DrainIncoming(200);
        }
    }
}
