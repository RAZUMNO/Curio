using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Curio.App.Controls;

/// <summary>
/// Puts the class <c>enter</c> on the one button that Enter would press in a window, or in a page of it: the focused button, else the default
/// button. No button has it while Enter does nothing, or while the focused control takes Enter for itself (a check box, a
/// toggle, a drop-down, a row of a list, a text box of several lines). While the window is not active the mark stays where
/// it was: a window over it (a picker, a dialog, another program) takes the focus away for a time.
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

    /// <summary>
    /// Set on a button that the window's own key handling presses on Enter, though it is not the default button.
    /// </summary>
    public static readonly AttachedProperty<bool> IsEnterTargetProperty =
        AvaloniaProperty.RegisterAttached<Button, bool>("IsEnterTarget", typeof(EnterMark));

    private static readonly AttachedProperty<State?> StateProperty =
        AvaloniaProperty.RegisterAttached<Control, State?>("State", typeof(EnterMark));

    static EnterMark()
    {
        // Neither needs a layout pass, so LayoutUpdated does not tell of them.
        Button.IsDefaultProperty.Changed.AddClassHandler<Button>((button, _) => Changed(button));
        InputElement.IsEffectivelyEnabledProperty.Changed.AddClassHandler<Button>((button, _) => Changed(button));
    }

    /// <summary>
    /// Marks the buttons of <paramref name="scope"/>, a window or a page, from now on. <paramref name="enterWorks"/> says
    /// whether Enter does anything while no button has the focus; call <see cref="Refresh"/> when its answer changes.
    /// </summary>
    public static void Attach(ContentControl scope, Func<bool>? enterWorks = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var state = new State(enterWorks);
        scope.SetValue(StateProperty, state);
        scope.Classes.Add(Marking);
        scope.AddHandler(InputElement.GotFocusEvent, (_, _) => Refresh(scope), RoutingStrategies.Bubble, handledEventsToo: true);
        // The focus is not yet where it goes when it is lost.
        scope.AddHandler(InputElement.LostFocusEvent, (_, _) => Later(scope),
            RoutingStrategies.Bubble, handledEventsToo: true);
        scope.LayoutUpdated += (_, _) => Refresh(scope);
        if (scope is Window window)
        {
            window.Opened += (_, _) => Refresh(window);
            window.Activated += (_, _) => Later(window);
        }
        else
        {
            Follow(scope);
        }
    }

    /// <summary>Looks again, after something this class cannot see has changed.</summary>
    public static void Refresh(ContentControl scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.GetValue(StateProperty) is not { } state) return;
        var target = Target(scope, state);
        if (state.Button != target && state.Button is { } old)
        {
            old.Classes.Remove(Marked);
            Raise(old, 0);
        }

        state.Button = target;
        if (target is null) return;
        if (!target.Classes.Contains(Marked)) target.Classes.Add(Marked);
        Raise(target, 1);
    }

    // The mark's outline lies outside the button, on top of what stands close by; in a list of buttons each has a
    // presenter around it, and those are the neighbours.
    private static void Raise(Button button, int to)
    {
        button.ZIndex = to;
        if (button.GetVisualParent() is ContentPresenter item) item.ZIndex = to;
    }

    public static bool GetIsEnterTarget(Button button)
    {
        ArgumentNullException.ThrowIfNull(button);
        return button.GetValue(IsEnterTargetProperty);
    }

    public static void SetIsEnterTarget(Button button, bool value)
    {
        ArgumentNullException.ThrowIfNull(button);
        button.SetValue(IsEnterTargetProperty, value);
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

    // A page learns from its window when that is active again, and lets go of it when it leaves it.
    private static void Follow(ContentControl page)
    {
        WindowBase? window = null;
        void Activated(object? sender, EventArgs e) => Later(page);
        void Join()
        {
            window = TopLevel.GetTopLevel(page) as WindowBase;
            if (window is not null) window.Activated += Activated;
        }

        page.AttachedToVisualTree += (_, _) => Join();
        page.DetachedFromVisualTree += (_, _) =>
        {
            if (window is not null) window.Activated -= Activated;
            window = null;
        };
        if (TopLevel.GetTopLevel(page) is not null) Join();
    }

    // The focus comes back after the window says it is active.
    private static void Later(ContentControl scope) => Dispatcher.UIThread.Post(() => Refresh(scope));

    private static void Changed(Button button)
    {
        foreach (var scope in button.GetVisualAncestors().OfType<ContentControl>()) Refresh(scope);
    }

    private static Button? Target(ContentControl scope, State state)
    {
        if (TopLevel.GetTopLevel(scope) is WindowBase { IsActive: false }
            && state.Button is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } kept && Holds(scope, kept))
        {
            return kept;
        }

        // The focus manager knows one focus for all windows, so it may be anywhere: in the owner of a window that closes.
        var focused = TopLevel.GetTopLevel(scope)?.FocusManager?.GetFocusedElement() as Control;
        if (focused is Button && !Holds(scope, focused)) return null;   // Enter goes there, and it is not ours to mark
        if (focused is { IsEffectivelyEnabled: true })
        {
            // A toggle is a button to Avalonia, and takes Enter to flip; it has its own look for that.
            if (focused is ToggleButton or ComboBox or ListBoxItem or MenuItem or TextBox { AcceptsReturn: true })
            {
                if (scope is not Window window || !GetPassesEnter(window)) return null;
            }
            else if (focused is Button button)
            {
                return button;
            }
        }

        if (state.EnterWorks?.Invoke() == false) return null;
        // Of several default buttons the first takes Enter and keeps it from the others.
        return scope.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => (b.IsDefault || GetIsEnterTarget(b)) && b is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true });
    }

    // By the logical parent first: a flyout's content is its opener's, though it is drawn elsewhere.
    private static bool Holds(Control scope, Control control)
    {
        for (StyledElement? at = control; at is not null;)
        {
            if (ReferenceEquals(at, scope)) return true;
            // A window is the end: what draws above it hands the walk back down to it.
            at = at.Parent ?? (at is Window ? null : (at as Visual)?.GetVisualParent() as StyledElement);
        }

        return false;
    }

    private sealed class State(Func<bool>? enterWorks)
    {
        public Func<bool>? EnterWorks { get; } = enterWorks;

        public Button? Button { get; set; }
    }
}
