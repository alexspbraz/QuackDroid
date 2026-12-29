using System.Windows;

namespace QuackDroid;

enum Replace { All, Changed, None }

public partial class Dialog : Window
{
    Replace choice = Replace.All;

    Dialog(Window owner, string title, string body, string yes)
    {
        InitializeComponent();
        Owner = owner;
        Title = Heading.Text = title;
        Body.Text = body;
        Body.Visibility = body.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Yes.Content = yes;
        // Only a text that scrolls is a Tab stop: the arrow keys then move it.
        Loaded += (_, _) => Scroll.Focusable = Scroll.ScrollableHeight > 0;
        // Read out with the button that has the keyboard: a screen reader may otherwise say only the title, not what will be lost.
        foreach (var button in new[] { Yes, No }) System.Windows.Automation.AutomationProperties.SetHelpText(button, body);
    }

    /// <summary>A question where Enter and Esc both mean no.</summary>
    /// <param name="loses">Yes can cost data or work, so its button is red.</param>
    public static bool Confirm(Window owner, string title, string body, string yes, bool loses = true)
    {
        #if DEBUG
        if (UiTest.Running) { UiTest.Asked.Add(title); return true; }
#endif
        var d = Warning(owner, title, body, yes);
        if (!loses) d.Yes.Style = (Style)d.FindResource("Primary");
        return d.ShowDialog() == true;
    }

    /// <summary>What to do with files that exist; null to copy nothing.</summary>
    internal static Replace? AskReplace(Window owner, string title, string body)
    {
        #if DEBUG
        if (UiTest.Running) { UiTest.Asked.Add(title); return UiTest.Replacing; }
#endif
        var d = Warning(owner, title, body, L.T("Replace all"));
        d.Skip.Visibility = d.Newer.Visibility = Visibility.Visible;
        return d.ShowDialog() == true ? d.choice : null;
    }

    /// <summary>Something to know, with nothing to decide.</summary>
    public static void Tell(Window owner, string title, string body)
    {
        var d = new Dialog(owner, title, body, L.T("OK"));
        d.Yes.IsDefault = d.Yes.IsCancel = true;
        d.No.Visibility = Visibility.Collapsed;
        d.Loaded += (_, _) => d.Yes.Focus();
        d.ShowDialog();
    }

    static Dialog Warning(Window owner, string title, string body, string yes)
    {
        var d = new Dialog(owner, title, body, yes);
        d.Yes.Style = (Style)d.FindResource("Danger");
        d.No.IsDefault = true;
        d.Loaded += (_, _) => d.No.Focus();
        return d;
    }

    /// <summary>Asks for a file or folder name; null when cancelled.</summary>
    public static string AskName(Window owner, string title, string value, string yes)
    {
        #if DEBUG
        if (UiTest.Running) { UiTest.Asked.Add(title); return UiTest.Name; }
#endif
        var d = new Dialog(owner, title, "", yes);
        d.Input.Visibility = Visibility.Visible;
        System.Windows.Automation.AutomationProperties.SetName(d.Input, L.T("Name"));
        d.Input.Text = value;
        d.Yes.IsDefault = true;
        d.Yes.IsEnabled = value.Length > 0;
        d.Loaded += (_, _) =>
        {
            d.Input.Focus();
            var dot = value.LastIndexOf('.');
            d.Input.Select(0, dot > 0 ? dot : value.Length);
        };
        return d.ShowDialog() == true ? d.Input.Text : null;
    }

    void InputChanged(object sender, RoutedEventArgs e)
    {
        Yes.IsEnabled = Adb.ValidName(Input.Text);
        Problem.Text = L.T("A name cannot contain “/” or be “.” or “..”.");
        Problem.Visibility = Input.Text.Length > 0 && !Yes.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    void SkipClicked(object sender, RoutedEventArgs e) => Choose(Replace.None);
    void NewerClicked(object sender, RoutedEventArgs e) => Choose(Replace.Changed);

    void Choose(Replace picked)
    {
        choice = picked;
        DialogResult = true;
    }

    void YesClicked(object sender, RoutedEventArgs e) => DialogResult = true;
}
