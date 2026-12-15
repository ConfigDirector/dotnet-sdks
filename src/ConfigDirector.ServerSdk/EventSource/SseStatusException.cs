namespace ConfigDirector.EventSource;

internal sealed class SseStatusException : Exception
{
    internal SseStatusException(int status)
        : base($"The event stream request failed with status {status}.") => Status = status;

    internal int Status { get; }
}
