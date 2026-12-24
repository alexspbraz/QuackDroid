using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;

namespace QuackDroid;

/// <summary>Has a screen reader say a text when it changes: WPF marks live regions but never sends their event. Bound to the element's own text.</summary>
public static class Announce
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(string), typeof(Announce), new(null, Changed));
    public static string GetText(DependencyObject on) => (string)on.GetValue(TextProperty);
    public static void SetText(DependencyObject on, string text) => on.SetValue(TextProperty, text);

    static void Changed(DependencyObject on, DependencyPropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty((string)e.NewValue) || !AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)) return;
        // Later: what holds the text is often shown only after the text is set.
        on.Dispatcher.InvokeAsync(() => UIElementAutomationPeer.CreatePeerForElement((UIElement)on)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged), DispatcherPriority.Background);
    }
}

/// <summary>A list of buttons that accessibility tools see as buttons. A plain ItemsControl wraps each in an item that records "empty" before the button exists, and never looks again.</summary>
public class ButtonRow : ItemsControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
}
