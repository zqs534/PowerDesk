using System.Collections.ObjectModel;
using System.IO;
using PowerDesk.Core;

namespace PowerDesk.Parsers
{
    // The caller owns the reader. A missing parser must never imply a clean report.
    public interface IBatteryReportParser
    {
        OperationResult<BatteryReport> Parse(TextReader report);
    }

    public interface ISleepStudyParser
    {
        OperationResult<ReadOnlyCollection<SleepSession>> Parse(TextReader report);
    }

    public interface IPowerRequestsParser
    {
        OperationResult<ReadOnlyCollection<PowerRequest>> Parse(TextReader output);
    }

#if SELFTEST
    public sealed class ParserStub : IBatteryReportParser, ISleepStudyParser, IPowerRequestsParser
    {
        OperationResult<BatteryReport> IBatteryReportParser.Parse(TextReader report)
        {
            return OperationResult<BatteryReport>.Fail(ErrorCode.NotImplemented, "尚未接入电池报告");
        }

        OperationResult<ReadOnlyCollection<SleepSession>> ISleepStudyParser.Parse(TextReader report)
        {
            return OperationResult<ReadOnlyCollection<SleepSession>>.Fail(ErrorCode.NotImplemented, "尚未接入睡眠报告");
        }

        OperationResult<ReadOnlyCollection<PowerRequest>> IPowerRequestsParser.Parse(TextReader output)
        {
            return OperationResult<ReadOnlyCollection<PowerRequest>>.Fail(ErrorCode.NotImplemented, "尚未接入电源请求");
        }
    }
#endif
}
