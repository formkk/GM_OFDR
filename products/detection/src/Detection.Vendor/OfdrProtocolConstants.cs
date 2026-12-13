namespace Detection.Vendor
{
    /// <summary>
    /// LGA50-D 远程协议常量唯一来源（规则 30：其他文件不得出现协议字面量）。
    /// 依据：docs/lga50/LGA50-D_远程控制协议分析.md、docs/detection/LGA50_采集实测_D10.md v0.4。
    /// 注意：**超时不在此文件**——它们是配置项（SDD §8.1），由调用方注入。
    /// </summary>
    public static class OfdrProtocolConstants
    {
        // ---- 会话 ----

        /// <summary>建连后设备主动下发的握手串，无任何结束符。</summary>
        public const string Handshake = "OSI";

        // ---- 帧结构 ----

        /// <summary>帧尾定界符 <c>!</c>（0x21）。帧边界只认它，不能按固定字节数硬切。</summary>
        public const byte FrameTerminator = 0x21;

        /// <summary>每个采样点的定长 ASCII：<c>%9.2f</c> + <c>\n</c>（末点用 <c>\r</c>）。</summary>
        public const int BytesPerPoint = 10;

        /// <summary>原始帧长度 = 点数 × 10 + 1（帧尾 <c>!</c>）。</summary>
        public static int FrameLength(int pointCount)
        {
            return pointCount * BytesPerPoint + 1;
        }

        // ---- 指令（白名单，必须整串精确匹配）----

        public const string CmdStop = "STOP";
        public const string CmdStart = "START";
        public const string CmdLength = "LENGTH";
        public const string CmdRawDataOn = "RAW_DATA_ON";
        public const string CmdRawDataOff = "RAW_DATA_OFF";

        /// <summary>起点设置前缀：<c>FIBER_START_x.xxx</c>（3 位小数）。</summary>
        public const string CmdFiberStartPrefix = "FIBER_START_";

        // ---- 回执 ----

        /// <summary><c>RAW_DATA_ON/OFF</c> 的成功回执，5 字节、无结束符。</summary>
        public const string ReplySetOk = "SETOK";

        /// <summary><c>LENGTH</c> 的回执为纯数字，5 字节、无结束符。</summary>
        public const int LengthReplyBytes = 5;

        public const int SetOkReplyBytes = 5;

        // ---- 就绪判据（实测三类"不可用"取值：-2147483648 / 2147483647 / 非法串）----

        /// <summary>点数下限（含）。</summary>
        public const int MinReadyPointCount = 1;

        /// <summary>点数上限（含）；超出即判未就绪，禁止写死 82152/82153。</summary>
        public const int MaxReadyPointCount = 999999;

        /// <summary>点数是否落在就绪区间。</summary>
        public static bool IsReadyPointCount(int pointCount)
        {
            return pointCount >= MinReadyPointCount && pointCount <= MaxReadyPointCount;
        }

        /// <summary>
        /// 指令白名单校验。<c>LENGTH</c> 必须裸发：实测 <c>LENGTH_41076</c> 会被前缀匹配执行并让设备
        /// 进入不可远程终止的自主扫描（TBD-D13），因此白名单只接受精确匹配。
        /// </summary>
        public static bool IsAllowedCommand(string command)
        {
            if (string.IsNullOrEmpty(command)) return false;
            if (command == CmdStop || command == CmdStart || command == CmdLength ||
                command == CmdRawDataOn || command == CmdRawDataOff)
                return true;
            return IsFiberStart(command);
        }

        /// <summary>校验 <c>FIBER_START_x.xxx</c> 形态（非负、恰好 3 位小数）。</summary>
        public static bool IsFiberStart(string command)
        {
            if (command == null || !command.StartsWith(CmdFiberStartPrefix, System.StringComparison.Ordinal))
                return false;

            string value = command.Substring(CmdFiberStartPrefix.Length);
            int dot = value.IndexOf('.');
            if (dot <= 0 || value.Length - dot - 1 != 3) return false;

            for (int i = 0; i < value.Length; i++)
            {
                if (i == dot) continue;
                if (value[i] < '0' || value[i] > '9') return false;
            }
            return true;
        }
    }
}
