namespace WincoreServer.Protocol;

/// <summary>
/// The element exists but cannot receive a pointer click: it is off-screen and could not
/// be scrolled into view, or it has neither a clickable point nor a non-empty bounding
/// rectangle. Maps to <see cref="ErrorCodes.ElementNotInteractable"/> and the W3C
/// "element not interactable" error.
/// </summary>
public sealed class ElementNotInteractableException : Exception
{
    public ElementNotInteractableException(string message) : base(message) { }
}
