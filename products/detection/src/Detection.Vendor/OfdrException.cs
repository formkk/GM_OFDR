using System;
using Detection.Core;

namespace Detection.Vendor
{
    /// <summary>
    /// LGA50-D 协议层异常。前三类错误分类在 Vendor 出口完成映射（SRS §4.14）。
    /// </summary>
    public sealed class OfdrException : DetectionException
    {
        public OfdrException(ErrorClass errorClass, string message) : base(errorClass, message)
        {
        }

        public OfdrException(ErrorClass errorClass, string message, Exception inner) : base(errorClass, message, inner)
        {
        }
    }
}
