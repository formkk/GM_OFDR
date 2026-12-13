using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Detection.Core;

namespace Detection.Orchestration
{
    /// <summary>
    /// 跳线检查诊断导出：把每个口的关键量与实测向量一起落盘，
    /// 便于离线复核「为什么该口判成不确定」。格式与绑定文件一致，向量用 Base64。
    /// v2 起每个口后追加 <c>frame</c> 行（逐帧锚点 / 显著度 / 对模板余弦），
    /// 用来区分「少数帧退化」与「整口发散」；逐帧量不参与判定。
    /// </summary>
    public static class JumperCheckReport
    {
        public static void Write(string path, JumperBinding binding, IList<JumperCheckRow> rows)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("路径不能为空", "path");
            if (binding == null) throw new ArgumentNullException("binding");
            if (rows == null) throw new ArgumentNullException("rows");

            var sb = new StringBuilder();
            sb.Append("# jumper-check v2\n");
            sb.Append("created ").Append(DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("input ").Append(binding.Config.InputChannel.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("frames ").Append(binding.Config.Frames.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("anchorLow ").Append(Num(binding.Config.AnchorLowM)).Append('\n');
            sb.Append("anchorHigh ").Append(Num(binding.Config.AnchorHighM)).Append('\n');
            sb.Append("back ").Append(Num(binding.Config.SegmentBackM)).Append('\n');
            sb.Append("guard ").Append(Num(binding.Config.SegmentGuardM)).Append('\n');
            sb.Append("points ").Append(binding.Config.Points.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("detrend ").Append(binding.Config.DetrendWindow.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("minSimilarity ").Append(Num(binding.Config.MinSimilarity)).Append('\n');
            sb.Append("minMargin ").Append(Num(binding.Config.MinMargin)).Append('\n');

            foreach (JumperCheckRow row in rows)
            {
                sb.Append("port ").Append(row.Port.ToString(CultureInfo.InvariantCulture));
                sb.Append(" expected ").Append(string.IsNullOrEmpty(row.ExpectedId) ? "-" : row.ExpectedId);
                sb.Append(" far ").Append(Num(row.FarM));
                sb.Append(" repeat ").Append(Num(row.Repeatability));
                sb.Append(" worstPair ").Append(Num(row.WorstPair));
                sb.Append(" trimWorst ").Append(Num(row.TrimmedWorstPair));
                sb.Append(" prominence ").Append(Num(row.PeakProminenceDb));
                if (!string.IsNullOrEmpty(row.QualityNote))
                {
                    sb.Append(" quality \"").Append(row.QualityNote.Replace("\"", "'")).Append('"');
                }
                sb.Append(" self ").Append(Num(row.SelfSimilarity));
                sb.Append(" bestId ").Append(string.IsNullOrEmpty(row.BestId) ? "-" : row.BestId);
                sb.Append(" bestPort ").Append(row.BestPort.ToString(CultureInfo.InvariantCulture));
                sb.Append(" best ").Append(Num(row.BestSimilarity));
                sb.Append(" margin ").Append(Num(row.Margin));
                sb.Append(" verdict ").Append(row.Verdict.ToString());
                sb.Append(" vec ").Append(Encode(row.MeasuredVector)).Append('\n');

                if (row.FrameStats != null)
                {
                    foreach (JumperFrameStat st in row.FrameStats)
                    {
                        sb.Append("frame ").Append(row.Port.ToString(CultureInfo.InvariantCulture));
                        sb.Append(' ').Append(st.Index.ToString(CultureInfo.InvariantCulture));
                        sb.Append(" anchor ").Append(Num(st.AnchorM));
                        sb.Append(" prom ").Append(Num(st.ProminenceDb));
                        sb.Append(" cos ").Append(Num(st.TemplateCosine)).Append('\n');
                    }
                }
            }

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        static string Encode(float[] vector)
        {
            if (vector == null || vector.Length == 0) return "-";
            var bytes = new byte[vector.Length * 4];
            Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
            return Convert.ToBase64String(bytes);
        }

        static string Num(double value)
        {
            return double.IsNaN(value) ? "nan" : value.ToString("R", CultureInfo.InvariantCulture);
        }
    }
}
