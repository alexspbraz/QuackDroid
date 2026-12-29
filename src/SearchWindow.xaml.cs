using System.Windows;
using System.Windows.Controls;

namespace QuackDroid;

record Found(string Name, string Path) { public override string ToString() => $"{Name}, {Path}"; }

public partial class SearchWindow : Window
{
    readonly Func<string, CancellationToken, Task<List<(Entry Entry, string Path)>>> search;
    CancellationTokenSource running;

    /// <summary>The full path of the result to show, when one was chosen.</summary>
    public string Picked { get; private set; }

    internal SearchWindow(Window owner, string where, Func<string, CancellationToken, Task<List<(Entry, string)>>> search, string typed = null)
    {
        InitializeComponent();
        Owner = owner;
        this.search = search;
        Title = Heading.Text = L.T("Search in {0} and the folders inside", where);
        Loaded += (_, _) =>
        {
            Term.Focus();
            if (typed == null) return;
            Term.Text = typed;
            SearchClicked(this, null);
        };
        // Enter on a result shows it, and does not search again.
        Results.IsKeyboardFocusWithinChanged += (_, _) => SearchButton.IsDefault = !(GoButton.IsDefault = Results.IsKeyboardFocusWithin);
        Closed += (_, _) => running?.Cancel();
    }

    async void SearchClicked(object sender, RoutedEventArgs e)
    {
        var text = Term.Text.Trim();
        if (text.Length == 0) return;
        // A newer search replaces the one under way.
        running?.Cancel();
        var mine = running = new CancellationTokenSource();
        Results.ItemsSource = null;
        Status.Text = L.T("Searching…");
        try
        {
            var found = await search(text, mine.Token);
            if (mine != running || mine.IsCancellationRequested) return;
            Results.ItemsSource = found.Select(x => new Found(x.Entry.Name, x.Path)).ToList();
            Status.Text = found.Count >= Extras.SearchLimit ? L.T("The first {0} matches", Extras.SearchLimit) : L.N(found.Count, "1 match", "{0} matches");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (mine == running) Status.Text = ex.Message; }
    }

    void SelectionChanged(object sender, SelectionChangedEventArgs e) => GoButton.IsEnabled = Results.SelectedItem != null;

    // Not on the scroll bar, where fast clicks are double clicks too.
    void ResultDoubleClicked(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Results, (DependencyObject)e.OriginalSource) != null) GoClicked(sender, e);
    }

    void GoClicked(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not Found f) return;
        Picked = f.Path;
        DialogResult = true;
    }
}
