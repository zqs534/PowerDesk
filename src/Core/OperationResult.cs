namespace PowerDesk.Core
{
    public enum ErrorCode
    {
        None, NotImplemented, Unavailable, InvalidInput, InvalidState, Integrity,
        Conflict, Storage, RecoveryRequired, Denied, Timeout, ProcessFailed, OutputLimit, Cancelled
    }

    public sealed class OperationResult<T>
    {
        public bool Success { get { return Error == ErrorCode.None; } }
        public ErrorCode Error { get; private set; }
        public string Message { get; private set; }
        public T Value { get; private set; }

        private OperationResult(T value, ErrorCode error, string message)
        {
            Value = value;
            Error = error;
            Message = message;
        }

        public static OperationResult<T> Ok(T value)
        {
            return new OperationResult<T>(value, ErrorCode.None, string.Empty);
        }

        public static OperationResult<T> Fail(ErrorCode error, string message)
        {
            if (error == ErrorCode.None) throw new System.ArgumentException("Missing error code.");
            return new OperationResult<T>(default(T), error, message);
        }
    }
}
