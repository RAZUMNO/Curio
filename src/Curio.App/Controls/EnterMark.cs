using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Curio.App.Controls;

/// <summary>
/// Puts the class <c>enter</c> on the one button that Enter would press in a window: the focused button, else the default
/// button. No button has it while Enter does nothing, or while the focused control takes Enter for itself (a check box, a
/// toggle, a drop-down, a row of a list, a text box of several lines).
/// </summary>
public static class EnterMark
{
    private const string Marked = "enter";
    private const string Marking = "enterMarked";

    /// <summary>
    /// Set on a window that hands Enter to its default button before its check boxes, toggles and lists get it.
    /// </summary>
    public static readonly AttachedProperty<bool> PassesEnterProperty =
        AvaloniaProperty.RegisterAttached<Window, bool>("PassesEnter", typeof(EnterMark));

    private static readonly AttachedProperty<State?> StateProperty =
        AvaloniaProperty.RegisterAttached<Window, State?>("State", typeof(EnterMark));

    static EnterMark()
    {
        // Neither needs a layout pass, so LayoutUpdated does not tell of them.
        Button.IsDefaultProperty.Changed.AddClassHandler<Button>((button, _) => Changed(button));
        InputElement.IsEffectivelyEnabledProperty.Changed.AddClassHandler<Button>((button, _) => Changed(button));
    }

    /// <summary>
    /// Marks the buttons of <paramref name="window"/> from now on. <paramref name="enterWorks"/> says whether Enter does
    /// anything while no button has the focus; call <see cref="Refresh"/> when its answer changes.
    /// </summary>
    public static void Attach(Window window, Func<bool>? enterWorks = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        var state = new State(enterWorks);
        window.SetValue(StateProperty, state);
        window.Classes.Add(Marking);
        window.AddHandler(InputElement.GotFocusEvent, (_, _) => Refresh(window), RoutingStrategies.Bubble, handledEventsToo: true);
        // The focus is not yet where it goes when it is lost.
        window.AddHandler(InputElement.LostFocusEvent, (_, _) => Dispatcher.UIThread.Post(() => Refresh(window)),
            RoutingStrategies.Bubble, handledEventsToo: true);
        window.LayoutUpdated += (_, _) => Refresh(window);
        window.Opened += (_, _) => Refresh(window);
    }

    /// <summary>Looks again, after something this class cannot see has changed.</summary>
    public static void Refresh(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (window.GetValue(StateProperty) is not { } state) return;
        var target = Target(window, state);
        if (state.Button != target) state.Button?.Classes.Remove(Marked);
        state.Button = target;
        if (target is not null && !target.Classes.Contains(Marked)) target.Classes.Add(Marked);
    }

    public static bool GetPassesEnter(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        return window.GetValue(PassesEnterProperty);
    }

    public static void SetPassesEnter(Window window, bool value)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.SetValue(PassesEnterProperty, value);
    }

    private static void Changed(Button button)
    {
        if (TopLevel.GetTopLevel(button) is Window window) Refresh(window);
    }

    private static Button? Target(Window window, State state)
    {
        var focused = window.FocusManager?.GetFocusedElement() as Control;
        if (focused is { IsEffectivelyEnabled: true })
        {
            // A toggle is a button to Avalonia, and takes Enter to flip; it has its own look for that.
            if (focused is ToggleButton or ComboBox or ListBoxItem or MenuItem or TextBox { AcceptsReturn: true })
            {
                if (!GetPassesEnter(window)) return null;
            }
            else if (focused is Button button)
            {
                return button;
            }
        }

        if (state.EnterWorks?.Invoke() == false) return null;
        // Of several default buttons the first takes Enter and keeps it from the others.
        return window.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b is { IsDefault: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true });
    }

    private sealed class State(Func<bool>? enterWorks)
    {
        public Func<bool>? EnterWorks { get; } = enterWorks;

        public Button? Button { get; set; }
    }
}
