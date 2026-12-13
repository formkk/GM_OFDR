using System;
using System.Collections.Generic;
using Detection.Orchestration;

namespace Detection.App.Ocs.ViewModels
{
    /// <summary>
    /// 进程内设备会话登记处。映讯 SDK 同一时刻只允许一个采集会话：
    /// 指标表开表前先关闭曲线页缓存的会话，否则再采集会报
    /// "mla_upringbuffer_start failed (-1)"。
    /// </summary>
    internal static class DeviceSessionRegistry
    {
        static readonly object Gate = new object();
        static readonly List<YinXun2SingleSession> Sessions = new List<YinXun2SingleSession>();

        /// <summary>设备被其它页面接管（会话已关闭），曲线页据此丢弃本地引用。</summary>
        public static event Action DeviceTakenByOtherPage;

        public static void Register(YinXun2SingleSession session)
        {
            lock (Gate) Sessions.Add(session);
        }

        public static void Unregister(YinXun2SingleSession session)
        {
            lock (Gate) Sessions.Remove(session);
        }

        /// <summary>关闭并移除所有缓存会话；在另一页打开设备前调用。</summary>
        public static void CloseAll()
        {
            YinXun2SingleSession[] snapshot;
            lock (Gate)
            {
                snapshot = Sessions.ToArray();
                Sessions.Clear();
            }
            foreach (YinXun2SingleSession session in snapshot)
            {
                session.Dispose();
            }

            Action handler = DeviceTakenByOtherPage;
            if (handler != null) handler();
        }
    }
}
