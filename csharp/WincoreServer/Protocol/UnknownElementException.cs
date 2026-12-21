namespace WincoreServer.Protocol;

/// <summary>
/// The element id is not in the element table, usually because it was evicted. Maps to the W3C
/// "stale element reference" error, so clients find the element again.
/// </summary>
public sealed class UnknownElementException : KeyNotFoundException
{
    public UnknownElementException(string message) : base(message) { }
}
