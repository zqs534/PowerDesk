using System;
using System.Linq;
using PowerDesk.Core;

namespace PowerDesk.Core
{
    internal static class SleepAdvisor
    {
        internal static string Advise(SleepSession session)
        {
            if (session == null || (!session.HighDrain && !session.LowDrips)) return null;
            Offender top = session.Offenders
                .Where(o => o != null)
                .OrderByDescending(o => o.ActivePercent ?? -1)
                .ThenByDescending(o => o.ActiveTime ?? TimeSpan.Zero)
                .FirstOrDefault();
            string type = top == null || top.Type == null ? "" : top.Type.Trim();
            if (type.Equals("Networking", StringComparison.OrdinalIgnoreCase) || type == "网络")
                return Strings.Get("Advice.Networking");
            if (type.Equals("Device", StringComparison.OrdinalIgnoreCase) ||
                type.Equals("Driver", StringComparison.OrdinalIgnoreCase) ||
                type == "设备" || type == "驱动程序")
                return Strings.Get("Advice.DeviceDriver");
            if (type.Equals("Process", StringComparison.OrdinalIgnoreCase) ||
                type.Equals("Service", StringComparison.OrdinalIgnoreCase) ||
                type.Equals("Activator", StringComparison.OrdinalIgnoreCase) ||
                type == "进程" || type == "服务" || type == "激活器")
                return Strings.Get("Advice.ProcessService");
            if (type.Equals("Processor", StringComparison.OrdinalIgnoreCase) || type == "处理器")
                return Strings.Get("Advice.Processor");
            if (session.HighDrain && session.LowDrips) return Strings.Get("Advice.GenericBoth");
            return Strings.Get(session.LowDrips ? "Advice.GenericLowDrips" : "Advice.GenericHighDrain");
        }
    }
}
