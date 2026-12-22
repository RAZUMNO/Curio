using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Curio.App.Views;

/// <summary>
/// Keeps an Enter that was pressed before a dialog opened (on the file picker, on the button that opened the dialog) from
/// accepting it unread: Enter and the default button do nothing until the key went up once, another key or the mouse was
/// used in the dialog, or Enter stayed silent for longer than a held key takes to repeat. A key press does not say whether
/// it is a repeat, so these are the ways to tell. Cancel is never held back.
/// </summary>
internal sealed class EnterGuard
{
    private const long RepeatsWithinMs = 1_200;   // Windows starts repeating a held key after 1 s at the latest

    private long _openedAt;
    private bool _armed;
    private bool _held;

    /// <summary>The clock, in milliseconds (tests).</summary>
    internal Func<long> Now { get; set; } = () => Environment.TickCount64;

    /// <summary>
    /// <paramref name="keyDown"/> is the dialog's own tunnelling key handler: it gets every key except a held back Enter.
    /// (Registered here, not beside the guard: the order of two handlers on one element is not to be relied on.)
    /// </summary>
    internal void Attach(Window dialog, Control cancel, Action<KeyEventArgs>? keyDown = null)
    {
        dialog.Opened += (_, _) => Opened();
        dialog.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter)
            {
                _armed = true;
            }
            else
            {
                if (!_held && Now() - _openedAt > RepeatsWithinMs) _armed = true;
                if (!_armed && !ReferenceEquals(e.Source, cancel))
                {
                    _held = true;
                    e.Handled = true;
                    return;
                }
            }

            keyDown?.Invoke(e);
        }, RoutingStrategies.Tunnel);
        dialog.AddHandler(InputElement.KeyUpEvent, (_, e) =>
        {
            if (e.Key == Key.Enter) _armed = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        dialog.AddHandler(InputElement.PointerPressedEvent, (_, _) => _armed = true, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    internal void Opened()
    {
        _openedAt = Now();
        _armed = false;
        _held = false;
    }
}
