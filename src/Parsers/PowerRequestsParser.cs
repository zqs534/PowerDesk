using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using PowerDesk.Core;

namespace PowerDesk.Parsers
{
    internal static class PowerConfigText
    {
        internal static IEnumerable<string> Lines(TextReader reader, bool exact = false)
        {
            StringBuilder buffer = new StringBuilder();
            int size = 0;
            for (;;)
            {
                int next = reader.Read();
                if (next == 0 || (next >= 0 && ++size > 1048576)) throw new InvalidDataException();
                if (next == '\r' || next == '\n' || next < 0)
                {
                    string line = buffer.ToString();
                    if (!string.IsNullOrWhiteSpace(line)) yield return exact ? line : line.Trim();
                    if (next < 0) yield break;
                    buffer.Clear();
                }
                else
                {
                    if (buffer.Length == 4096) throw new InvalidDataException();
                    buffer.Append((char)next);
                }
            }
        }

    }

    public sealed class PowerRequestsParser : IPowerRequestsParser
    {
        private static bool Empty(string line)
        {
            string s = line.TrimEnd('.', '。').Trim();
            return s == "无" || s == "没有" || s.Equals("None", StringComparison.OrdinalIgnoreCase);
        }

        // Some console hosts deliver errors on stdout. Do not turn a shared
        // failure string from three device queries into a matching device.
        private static bool Failure(string line)
        {
            return Regex.IsMatch(line,
                @"^\s*(?:access (?:is )?denied\b|you do not have permission\b|this command requires\b|" +
                @"unable to perform operation\b|invalid parameters\b|(?:error|错误)\s*[:：]|" +
                @"拒绝访问|访问被拒绝|你没有执行|您没有执行|无权执行|此命令需要|无法执行操作|参数无效)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private static RequestKind Kind(string text)
        {
            switch (text.Replace(" ", "").ToUpperInvariant())
            {
                case "DISPLAY": case "显示": case "显示器": return RequestKind.Display;
                case "SYSTEM": case "系统": return RequestKind.System;
                case "AWAYMODE": case "离开模式": case "离席模式": return RequestKind.AwayMode;
                case "EXECUTION": case "执行": return RequestKind.Execution;
                case "PERFBOOST": case "性能提升": return RequestKind.PerformanceBoost;
                case "ACTIVELOCKSCREEN": case "活动锁屏": return RequestKind.ActiveLockScreen;
                case "LEGACYKERNELCALLER": case "旧的内核调用程序": case "旧版内核调用程序": return RequestKind.LegacyKernelCaller;
                default: return RequestKind.Unknown;
            }
        }

        private static RequestOwner ParseOwnerKind(string token)
        {
            switch (token.ToUpperInvariant())
            {
                case "PROCESS": case "进程": return RequestOwner.Process;
                case "DRIVER": case "驱动程序": case "驱动": return RequestOwner.Driver;
                case "SERVICE": case "服务": return RequestOwner.Service;
                default: return RequestOwner.Unknown;
            }
        }

        private static bool StartsWithKnownOwner(string text)
        {
            Match m = Regex.Match(text, @"^[\[【]([^\]】]+)[\]】]");
            return m.Success && ParseOwnerKind(m.Groups[1].Value) != RequestOwner.Unknown;
        }

        public OperationResult<ReadOnlyCollection<PowerRequest>> Parse(TextReader output)
        {
            List<PowerRequest> result = new List<PowerRequest>();
            RequestKind kind = RequestKind.Unknown;
            HashSet<RequestKind> seen = new HashSet<RequestKind>();
            PowerRequest last = null;
            bool filled = false;
            try
            {
                foreach (string line in PowerConfigText.Lines(output))
                {
                    int colon = line.IndexOfAny(new[] { ':', '：' });
                    RequestKind candidateHeader = colon < 0 ? RequestKind.Unknown : Kind(line.Substring(0, colon));
                    string afterColon = colon < 0 ? "" : line.Substring(colon + 1).Trim();
                    bool isHeader = candidateHeader != RequestKind.Unknown &&
                        (afterColon.Length == 0 || Empty(afterColon) || StartsWithKnownOwner(afterColon) || last == null);
                    RequestKind header = isHeader ? candidateHeader : RequestKind.Unknown;
                    string text = line;
                    if (header != RequestKind.Unknown)
                    {
                        if (!seen.Add(header) || (kind != RequestKind.Unknown && !filled)) throw new InvalidDataException();
                        kind = header;
                        last = null;
                        filled = false;
                        text = afterColon;
                        if (text.Length == 0) continue;
                    }
                    bool unknownHeading = header == RequestKind.Unknown &&
                        (Regex.IsMatch(text, @"^[A-Z_]+[:：]$") ||
                         (last == null && Regex.IsMatch(text, @"^[\p{L}_ ]+[:：]$")));
                    if (kind == RequestKind.Unknown || Failure(text) || (filled && last == null) || unknownHeading)
                        throw new InvalidDataException();
                    if (Empty(text))
                    {
                        if (filled) throw new InvalidDataException();
                        filled = true;
                        last = null;
                        continue;
                    }
                    Match m = Regex.Match(text, @"^[\[【]([^\]】]+)[\]】]\s*(.*)$");
                    RequestOwner ownerKind = m.Success ? ParseOwnerKind(m.Groups[1].Value) : RequestOwner.Unknown;
                    if (m.Success && ownerKind != RequestOwner.Unknown && string.IsNullOrWhiteSpace(m.Groups[2].Value))
                        throw new InvalidDataException();
                    if (ownerKind == RequestOwner.Unknown && last != null && Kind(text) != RequestKind.LegacyKernelCaller)
                    {
                        if (last.Reason == null) last.Reason = text;
                        continue;
                    }
                    if (m.Success && string.IsNullOrWhiteSpace(m.Groups[2].Value)) throw new InvalidDataException();
                    last = new PowerRequest
                    {
                        Kind = kind, Owner = m.Success ? m.Groups[2].Value : text,
                        OwnerKind = ownerKind
                    };
                    if (result.Count >= 4096) throw new InvalidDataException();
                    result.Add(last);
                    filled = true;
                }
                if (!filled) throw new InvalidDataException();
                return OperationResult<ReadOnlyCollection<PowerRequest>>.Ok(result.AsReadOnly());
            }
            catch (Exception) { return Invalid<ReadOnlyCollection<PowerRequest>>(); }
        }

        public OperationResult<WakeHistory> ParseLastWake(TextReader output)
        {
            try
            {
                int count = -1, groups = 0;
                int? sourceCount = null;
                List<string> sources = new List<string>();
                foreach (string line in PowerConfigText.Lines(output))
                {
                    if (Failure(line)) throw new InvalidDataException();
                    Match m = Regex.Match(line, @"^(?:Wake History Count|唤醒历史记录计数|唤醒历史计数)\s*[-:：]\s*(\d+)$",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    if (m.Success)
                    {
                        if (count != -1) throw new InvalidDataException();
                        count = int.Parse(m.Groups[1].Value);
                        continue;
                    }
                    m = Regex.Match(line, @"^(?:Wake Source Count|唤醒源计数)\s*[-:：]\s*(\d+)$",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    if (m.Success)
                    {
                        if (++groups > count) throw new InvalidDataException();
                        sourceCount = checked((sourceCount ?? 0) + int.Parse(m.Groups[1].Value));
                        continue;
                    }
                    m = Regex.Match(line, @"^(?:Type|Friendly Name|Description|类型|友好名称|描述)\s*[:：]\s*(.+)$",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    if (m.Success && sources.Count < 64) sources.Add(m.Groups[1].Value.Trim());
                    else if (sources.Count < 64 && (line == "电源按钮" || line == "Power Button" || line == "Sleep Button" || line == "睡眠按钮"))
                        sources.Add(line);
                }
                if (count < 0 || groups != count || ((sourceCount ?? 0) == 0 && sources.Count > 0)) return Invalid<WakeHistory>();
                return OperationResult<WakeHistory>.Ok(new WakeHistory { Count = count, SourceCount = count == 0 ? 0 : sourceCount,
                    Sources = sources.Distinct().ToArray() });
            }
            catch (Exception) { return Invalid<WakeHistory>(); }
        }

        public OperationResult<string[]> ParseDevices(TextReader output)
        {
            try
            {
                string[] rows = PowerConfigText.Lines(output, true).Take(4097).ToArray();
                if (rows.Length == 1 && Empty(rows[0])) return OperationResult<string[]>.Ok(new string[0]);
                if (rows.Length == 0 || rows.Length > 4096 ||
                    rows.Any(s => Empty(s) || s.Length > 512 || Failure(s)))
                    return Invalid<string[]>();
                // Preserve duplicates. A name with more than one match must not be writable.
                return OperationResult<string[]>.Ok(rows);
            }
            catch (Exception) { return Invalid<string[]>(); }
        }

        private static OperationResult<T> Invalid<T>()
        {
            return OperationResult<T>.Fail(ErrorCode.InvalidInput, "电源查询结果不完整或格式未知");
        }
    }
}
