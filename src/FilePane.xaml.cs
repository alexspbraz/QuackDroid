using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace QuackDroid;

class SortCommand(Action<string> sort) : ICommand
{
    public event EventHandler CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object parameter) => true;
    public void Execute(object parameter) => sort((string)parameter);
}

class Command(Func<Task> run, Func<bool> can) : ICommand
{
    public event EventHandler CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object parameter) => can();
    public async void Execute(object parameter) => await run();
}

/// <summary>One line of the file list. A class: selection must not change identity when a picture arrives.</summary>
class Row(Entry entry, Func<Task<ImageSource>> load) : System.ComponentModel.INotifyPropertyChanged
{
    public Entry Entry => entry;
    /// <summary>What the folder holds, in plain words; empty for most.</summary>
    public string Hint { get; init; } = "";
    ImageSource picture;
    bool asked;

    public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

    /// <summary>Asked for by the list only for lines on screen, which is when loading starts.</summary>
    public ImageSource Picture
    {
        get
        {
            if (!asked && load != null) { asked = true; Fetch(); }
            return picture;
        }
    }

    async void Fetch()
    {
        // A preview that cannot be made is just an icon.
        try { picture = await load(); }
        catch (Exception) { return; }
        PropertyChanged?.Invoke(this, new(nameof(Picture)));
    }

    static readonly Dictionary<string, string> Glyphs = new(
        from g in new[]
        {
            ("\uEB9F", "jpg jpeg png gif webp bmp heic heif avif svg dng raw"),
            ("\uE714", "mp4 mkv webm avi mov 3gp m4v ts"),
            ("\uE8D6", "mp3 flac ogg opus m4a wav aac mid"),
            ("\uE7B8", "zip 7z rar tar gz xz zst iso chd"),
            ("\uE71D", "apk apks xapk apkm aab"),
            ("\uEA90", "pdf"),
            ("\uE8A5", "txt md log doc docx odt rtf epub csv xls xlsx ini cfg json xml yaml yml"),
        }
        from x in g.Item2.Split(' ')
        select KeyValuePair.Create("." + x, g.Item1), StringComparer.OrdinalIgnoreCase);

    // Only the drives of the PC have no date.
    public bool Drive => Entry.Modified == default;
    public string Name => Entry.Name;
    public string Glyph => Drive ? "\uEDA2" : Entry.IsDir ? "\uE8D5" : Glyphs.GetValueOrDefault(Path.GetExtension(Name), "\uE7C3");
    public string Size => Drive ? Entry.Size < 0 ? "" : L.T("{0} free", Format.Size(Entry.Size)) : Entry.IsDir && !Entry.Sized ? "" : Format.Size(Entry.Size);
    public string Modified => Drive ? "" : Entry.Modified.ToString("g");
    /// <summary>What a screen reader says, and the tooltip.</summary>
    public override string ToString() => (Hint.Length > 0 ? $"{Name}, {Hint.Trim()}" : Name) + (Entry.IsDir && !Drive ? ", " + L.T("folder") : "");
}

record Crumb(string Label, string Path, bool HasParent) { public override string ToString() => Label; }

record Shortcut(string Label, string Path, bool Current)
{
    public string Tip => Path.Length > 0 ? Path : L.T("All drives");
    public string Spoken => Current ? L.T("{0}, open now", Label) : Label;
    public override string ToString() => Label;

    /// <summary>One button per folder: a pinned one may be among the common ones already.</summary>
    public static List<Shortcut> For(IEnumerable<(string Label, string Path)> folders, string dir) =>
        [.. folders.DistinctBy(x => x.Path, StringComparer.OrdinalIgnoreCase).Select(x => new Shortcut(x.Label, x.Path, x.Path.Equals(dir, StringComparison.OrdinalIgnoreCase)))];
}

/// <summary>Its children in one line. Those that do not fit are left out whole, and disabled so that the keyboard passes them by.</summary>
public class OneLine : Panel
{
    protected override Size MeasureOverride(Size room)
    {
        var tall = 0.0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(double.PositiveInfinity, room.Height));
            tall = Math.Max(tall, child.DesiredSize.Height);
        }
        return new Size(double.IsInfinity(room.Width) ? 0 : room.Width, tall);
    }

    protected override Size ArrangeOverride(Size room)
    {
        var x = 0.0;
        var full = false;
        foreach (UIElement child in InternalChildren)
        {
            full |= x + child.DesiredSize.Width > room.Width;
            child.IsEnabled = !full;
            child.Opacity = full ? 0 : 1;
            child.Arrange(full ? new Rect() : new Rect(x, 0, child.DesiredSize.Width, room.Height));
            if (!full) x += child.DesiredSize.Width;
        }
        return room;
    }
}

/// <summary>A file list with its path, history and filter. What it lists is up to the functions it is given.</summary>
public partial class FilePane : UserControl
{
    readonly Stack<string> back = new(), forward = new();
    string sortBy = "Name";
    bool sortDown;

    internal Func<string, Task<List<Entry>>> List;
    internal Func<string, string> Clean, ParentOf;
    internal Func<string, string, string> Join;
    internal Func<string, List<(string Label, string Path)>> CrumbsOf;
    /// <summary>Runs one operation at a time and shows what goes wrong.</summary>
    internal Func<Func<Task>, Task> Run;
    internal Func<bool> Idle;
    /// <summary>What opening a file does; null for nothing.</summary>
    internal Func<Task> OpenFile;
    internal Func<Task> Refreshing = () => Task.CompletedTask;
    internal Action<List<Entry>> Drag;
    /// <summary>The hint for something dragged over the list, or null when it cannot go here.</summary>
    internal Func<IDataObject, string> Accepts;
    /// <summary>Reads what was dropped and returns the copy to start.</summary>
    internal Func<IDataObject, Func<Task>> Take;
    internal string EmptyHint = "";
    internal Func<string, Entry, string> Describe;
    /// <summary>The preview of a file, or null when it gets none.</summary>
    internal Func<Entry, string, CancellationToken, Func<Task<ImageSource>>> Picture;
    CancellationTokenSource pictures = new();

    internal string Dir { get; private set; } = "";
    internal List<Entry> Chosen => [.. Files.SelectedItems.Cast<Row>().Select(x => x.Entry)];
    internal string[] ChosenPaths => [.. Chosen.Select(x => Join(Dir, x.Name))];
    internal bool ListFocused => Files.IsKeyboardFocusWithin;

    /// <summary>Buttons under the list.</summary>
    public object Tools { get => ToolSlot.Content; set => ToolSlot.Content = value; }

    public ICommand Back { get; }
    public ICommand Forward { get; }
    public ICommand Up { get; }
    public ICommand Refresh { get; }
    public ICommand EditPath { get; }
    public ICommand Find { get; }
    public ICommand Open { get; }
    public ICommand CopyPath { get; }
    public ICommand Sort { get; }
    public ICommand Unfinished { get; }

    /// <summary>What a crash or a pulled cable left behind. Under an hour old it may still be growing.</summary>
    IEnumerable<Row> Leftovers => Files.Items.Cast<Row>().Where(x => x.Name.StartsWith(".quackadb-", StringComparison.Ordinal)
        && x.Name.EndsWith(".part", StringComparison.Ordinal) && x.Entry.Modified < DateTime.Now.AddHours(-1));
    /// <summary>Enter in the filter box when nothing here matches: looks in the folders inside too.</summary>
    internal Action<string> SearchFor;

    public FilePane()
    {
        Command Do(Func<Task> run, Func<bool> can) => new(() => Run(run), () => Idle?.Invoke() == true && can());
        Command Ui(Action run) => new(() => { run(); return Task.CompletedTask; }, () => Idle?.Invoke() == true);

        Back = Do(() => Travel(back, forward), () => back.Count > 0);
        Forward = Do(() => Travel(forward, back), () => forward.Count > 0);
        Up = Do(() => Go(ParentOf(Dir)), () => ParentOf(Dir) != Dir);
        Refresh = Do(async () => { await Refreshing(); await Go(Dir); }, () => true);
        EditPath = Ui(ShowPathBox);
        Find = Ui(() => { Filter.Focus(); Filter.SelectAll(); });
        Open = Do(() => Chosen is [{ IsDir: true } x] ? Go(Join(Dir, x.Name)) : OpenFile(),
            () => Files.SelectedItems.Count == 1 && (OpenFile != null || Chosen[0].IsDir));
        CopyPath = Do(() =>
        {
            Clipboard.SetText(Files.SelectedItems.Count == 0 ? Dir : string.Join(Environment.NewLine, ChosenPaths));
            return Task.CompletedTask;
        }, () => Dir.Length > 0 || Files.SelectedItems.Count > 0);

        Sort = new SortCommand(column => { sortDown = sortBy == column && !sortDown; sortBy = column; ShowSort(); });
        Unfinished = Ui(() =>
        {
            var found = Leftovers.ToList();
            Files.UnselectAll();
            found.ForEach(x => Files.SelectedItems.Add(x));
            FocusList();
        });

        InitializeComponent();
        DataContext = this;
        foreach (var column in ((GridView)Files.View).Columns)
            ((System.ComponentModel.INotifyPropertyChanged)column).PropertyChanged += ColumnResized;
        // The side buttons of a mouse.
        PreviewMouseUp += (_, e) =>
        {
            var c = e.ChangedButton switch { MouseButton.XButton1 => Back, MouseButton.XButton2 => Forward, _ => null };
            if (c?.CanExecute(null) == true) c.Execute(null);
        };
    }

    internal void Setup(string name, ContextMenu menu, params KeyBinding[] keys)
    {
        System.Windows.Automation.AutomationProperties.SetName(Files, name);
        DropArea.ContextMenu = menu;
        Files.InputBindings.AddRange(keys);
    }

    /// <summary>Previews still on their way are not wanted any more.</summary>
    internal void StopPictures()
    {
        pictures.Cancel();
        pictures = new();
    }

    /// <summary>Takes folders that are no more out of Back and Forward.</summary>
    internal void Forget(Func<string, bool> gone)
    {
        foreach (var stack in new[] { back, forward })
        {
            var keep = Kept(stack, Dir, gone);
            stack.Clear();
            keep.ForEach(stack.Push);
        }
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>What stays of a history, oldest first. Without the steps that would lead from a folder to itself now.</summary>
    internal static List<string> Kept(IEnumerable<string> newestFirst, string here, Func<string, bool> gone)
    {
        List<string> keep = [];
        foreach (var x in newestFirst.Reverse())
            if (!gone(x) && x != keep.LastOrDefault()) keep.Add(x);
        if (keep.LastOrDefault() == here) keep.RemoveAt(keep.Count - 1);
        return keep;
    }

    /// <summary>Forgets everything and waits at a folder.</summary>
    internal void Reset(string dir)
    {
        StopPictures();
        Dir = dir;
        back.Clear();
        forward.Clear();
        Files.ItemsSource = null;
        Crumbs.ItemsSource = null;
        Quick.ItemsSource = null;
        Filter.Text = "";
        FitColumns(null, null);
        ShowCounts(null, null);
    }

    internal async Task Go(string target, bool remember = true, string select = null)
    {
        target = Clean(target);
        var entries = await List(target);
        var old = Dir;
        // Reloading keeps the selection; coming up out of a folder leaves that folder selected.
        var keep = select != null ? [select] : old == target ? Chosen.Select(x => x.Name).ToHashSet()
            : entries.Where(x => x.IsDir && Join(target, x.Name) == old).Select(x => x.Name).ToHashSet();
        if (old != target)
        {
            if (remember) { back.Push(old); forward.Clear(); }
            Filter.Text = "";
        }
        Dir = target;
        // A drag that has not started yet would look for its items in this folder.
        pressed = null;
        ShowCrumbs();
        ShowShortcuts();
        StopPictures();
        var view = new ListCollectionView(entries.Select(x => new Row(x, x.IsDir ? null : Picture?.Invoke(x, Join(target, x.Name), pictures.Token))
            { Hint = Describe?.Invoke(target, x) is { Length: > 0 } hint ? "   " + hint : "" }).ToList());
        Files.ItemsSource = view;
        FitColumns(null, null);
        ApplyFilter();
        ShowSort();
        SelectAgain(keep);
        if (Files.SelectedItem == null && Files.Items.Count > 0) Files.ScrollIntoView(Files.Items[0]);
        else if (Files.SelectedItem != null) Files.ScrollIntoView(Files.SelectedItem);
    }

    /// <summary>Fills in the sizes of folders that were added up.</summary>
    internal void ShowSizes(IReadOnlyDictionary<string, long> sizes)
    {
        if (Files.ItemsSource is not ListCollectionView view) return;
        var keep = Chosen.Select(x => x.Name).ToHashSet();
        var rows = view.SourceCollection.Cast<Row>().Select(r => sizes.TryGetValue(r.Name, out var size)
            ? new Row(r.Entry with { Size = size, Sized = true }, null) { Hint = r.Hint } : r).ToList();
        Files.ItemsSource = new ListCollectionView(rows);
        ApplyFilter();
        ShowSort();
        SelectAgain(keep);
    }

    bool selecting;

    /// <summary>One by one is slow for thousands: each step would count the whole selection again.</summary>
    void SelectAgain(HashSet<string> names)
    {
        var rows = Files.Items.Cast<Row>().Where(x => names.Contains(x.Name)).ToList();
        selecting = true;
        try
        {
            if (rows.Count == Files.Items.Count) Files.SelectAll();
            else rows.ForEach(x => Files.SelectedItems.Add(x));
        }
        finally { selecting = false; }
        ShowCounts(null, null);
    }

    /// <summary>Selects the item of that name, if it is in the list.</summary>
    internal void Select(string name)
    {
        Filter.Text = "";
        Files.UnselectAll();
        if (Files.Items.Cast<Row>().FirstOrDefault(x => x.Name == name) is { } row) Files.SelectedItem = row;
        FocusList();
    }

    /// <summary>Opens the list of pinned folders at the given button.</summary>
    internal Action<UIElement> Pins;

    void PinsClicked(object sender, RoutedEventArgs e) => Pins?.Invoke((UIElement)sender);

    /// <param name="accent">Marks the side that is not this computer.</param>
    internal void Heading(string glyph, string title, string detail, bool accent)
    {
        HeadIcon.Text = glyph;
        HeadTitle.Text = title;
        HeadDetail.Text = detail;
        if (!accent) return;
        Head.SetResourceReference(Border.BackgroundProperty, "Selected");
        Head.SetResourceReference(Border.BorderBrushProperty, "Accent");
    }

    /// <summary>A storage button in the header was pressed.</summary>
    internal Action<string> PickStore;
    /// <summary>Two storages switch with a click. One needs no button, and more would push the device's name out: the drive list has them.</summary>
    internal void ShowStores(List<PlaceCard> stores) => Stores.ItemsSource = stores?.Count == 2 ? stores : null;

    void StoreClicked(object sender, RoutedEventArgs e) => PickStore?.Invoke(((PlaceCard)((Button)sender).DataContext).Place.Path);

    /// <summary>The folders offered as one-click buttons.</summary>
    internal Func<IEnumerable<(string Label, string Path)>> Shortcuts;

    internal void ShowShortcuts() => Quick.ItemsSource = Shortcut.For(Shortcuts(), Dir);

    /// <summary>The folder buttons there is no room for.</summary>
    internal List<Shortcut> Overflow => [.. Quick.Items.Cast<Shortcut>().Where(x => Quick.ItemContainerGenerator.ContainerFromItem(x) is UIElement { IsEnabled: false })];

    /// <summary>What takes the button for this path away: unpinning it, or hiding a built-in one.</summary>
    internal Func<string, (string Header, Action Do)> Takeaway;

    void QuickMenu(object sender, ContextMenuEventArgs e)
    {
        var button = (Button)sender;
        if (Takeaway?.Invoke(((Shortcut)button.DataContext).Path) is not var (header, take)) return;
        e.Handled = true;
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => take();
        new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, Items = { item } }.IsOpen = true;
    }

    async void QuickClicked(object sender, RoutedEventArgs e)
    {
        var path = ((Shortcut)((Button)sender).DataContext).Path;
        await Run(() => Go(path));
    }

    internal void ShowCrumbs()
    {
        Crumbs.ItemsSource = CrumbsOf(Dir).Select((x, i) => new Crumb(x.Label, x.Path, i > 0)).ToList();
        CrumbScroll.ScrollToRightEnd();
    }

    internal void FocusList()
    {
        Files.UpdateLayout();
        if (Files.SelectedItem is { } x)
        {
            Files.ScrollIntoView(x);
            if (Files.ItemContainerGenerator.ContainerFromItem(x) is ListViewItem line) { line.Focus(); return; }
        }
        Files.Focus();
    }

    async Task Travel(Stack<string> from, Stack<string> to)
    {
        var here = Dir;
        await Go(from.Peek(), remember: false);
        from.Pop();
        to.Push(here);
    }

    void FileDoubleClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && LineAt(e) != null && Open.CanExecute(null)) Open.Execute(null);
    }

    ListViewItem LineAt(RoutedEventArgs e) => ItemsControl.ContainerFromElement(Files, (DependencyObject)e.OriginalSource) as ListViewItem;

    // ---- Path and filter ----

    async void CrumbClicked(object sender, RoutedEventArgs e)
    {
        var path = ((Crumb)((Button)sender).DataContext).Path;
        await Run(() => Go(path));
    }

    void CrumbBarClicked(object sender, MouseButtonEventArgs e) { if (EditPath.CanExecute(null)) ShowPathBox(); }

    void ShowPathBox()
    {
        PathBox.Text = Dir;
        PathBox.Visibility = Visibility.Visible;
        CrumbBar.Visibility = Visibility.Hidden;
        PathBox.Focus();
        PathBox.SelectAll();
    }

    void PathLeft(object sender, RoutedEventArgs e)
    {
        PathBox.Visibility = Visibility.Collapsed;
        CrumbBar.Visibility = Visibility.Visible;
    }

    async void PathKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        var typed = PathBox.Text.Trim();
        FocusList();
        if (e.Key == Key.Enter && typed.Length > 0) await Run(() => Go(typed));
    }

    void FilterKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Filter.Text = "";
        else if (e.Key is not (Key.Enter or Key.Down)) return;
        e.Handled = true;
        if (e.Key == Key.Enter && Files.Items.Count == 0 && Filter.Text.Trim() is { Length: > 0 } text) { SearchFor?.Invoke(text); return; }
        if (Files.SelectedItem == null && Files.Items.Count > 0) Files.SelectedIndex = 0;
        FocusList();
    }

    void FilterChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    void ApplyFilter()
    {
        FilterHint.Visibility = Filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (Files.ItemsSource is not ListCollectionView view) return;
        var text = Filter.Text.Trim();
        view.Filter = text.Length == 0 ? null : x => ((Row)x).Name.Contains(text, StringComparison.CurrentCultureIgnoreCase);
        ShowCounts(null, null);
    }

    void ShowCounts(object sender, SelectionChangedEventArgs e)
    {
        if (selecting) return;
        var chosen = Chosen;
        var size = chosen.Where(x => !x.IsDir).Sum(x => x.Size);
        Counts.Text = Files.ItemsSource == null ? "" : chosen.Count == 0 ? Items(Files.Items.Count)
            : L.T("{0} of {1} selected", chosen.Count, Files.Items.Count) + (size > 0 ? ", " + Format.Size(size) : "");
        EmptyText.Visibility = Files.Items.Count == 0 && Files.ItemsSource != null ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = Filter.Text.Trim().Length > 0 ? L.T("No name here contains “{0}”", Filter.Text.Trim()) + "\n" + L.T("Press Enter to search the folders inside.") : L.T("This folder is empty") + "\n" + EmptyHint;
    }

    internal static string Items(int n) => L.N(n, "1 item", "{0} items");

    void SortClicked(object sender, RoutedEventArgs e)
    {
        // The parameter, not the text shown, says which column it is.
        if (e.OriginalSource is not GridViewColumnHeader { CommandParameter: string column }) return;
        sortDown = sortBy == column && !sortDown;
        sortBy = column;
        ShowSort();
    }

    void ShowSort()
    {
        if (Files.ItemsSource is ListCollectionView view) view.CustomSort = new EntryOrder(sortBy, sortDown);
        foreach (var c in ((GridView)Files.View).Columns)
            if (c.Header is GridViewColumnHeader h) h.Tag = (string)h.CommandParameter != sortBy ? "" : sortDown ? "\uE70D" : "\uE70E";
    }

    /// <summary>Widths the user chose, by dragging or double-clicking the edge of a header. The list of drives has its own: it has other columns.</summary>
    internal Dictionary<string, double> Widths = [];
    string WidthKey(GridViewColumn c) => (drives ? "Drive" : "") + ((GridViewColumnHeader)c.Header).CommandParameter;
    double WidthOf(GridViewColumn c, double usual) => Widths.GetValueOrDefault(WidthKey(c), usual);
    bool drives, fitting;

    void ColumnResized(object sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (fitting || e.PropertyName != nameof(GridViewColumn.Width)) return;
        var column = (GridViewColumn)sender;
        // A double-click asks for NaN, which fits the rows on screen now: the number is what to keep.
        if (double.IsNaN(column.Width)) { Files.UpdateLayout(); column.Width = column.ActualWidth; return; }
        // Names stop filling from here on. A header edge that stays put under the mouse makes its column run away.
        Widths.TryAdd(WidthKey(NameColumn), NameColumn.ActualWidth);
        // Narrower than this, the edge is hard to get hold of again.
        Widths[WidthKey(column)] = column.Width < 60 ? 60 : column.Width;
        FitColumns(null, null);
    }

    // A narrow pane gives the date's room to the names. The names take what is left, until the user sizes a column.
    void FitColumns(object sender, SizeChangedEventArgs e)
    {
        // Drives have no date, and "931.5 GB free" is longer than any size.
        drives = Files.ItemsSource is ListCollectionView view && view.SourceCollection.Cast<Row>().FirstOrDefault()?.Drive == true;
        fitting = true;
        SizeColumn.Width = WidthOf(SizeColumn, drives ? 140 : 96);
        ModifiedColumn.Width = drives || Files.ActualWidth < 440 ? 0 : WidthOf(ModifiedColumn, 140);
        NameColumn.Width = Widths.TryGetValue(WidthKey(NameColumn), out var name) ? name
            : Math.Max(120, Files.ActualWidth - SizeColumn.Width - ModifiedColumn.Width - SystemParameters.VerticalScrollBarWidth - 8);
        fitting = false;
    }

    // ---- Dragging ----

    Point pressedAt;
    List<Entry> pressed;
    Row pressedRow;

    void ListPressed(object sender, MouseButtonEventArgs e)
    {
        pressed = null;
        pressedRow = null;
        if (Keyboard.Modifiers != ModifierKeys.None || LineAt(e) is not { Content: Row row } line) return;
        pressedAt = e.GetPosition(Files);
        // Taken now: moving over other lines before the drag starts would change the selection.
        pressed = line.IsSelected ? Chosen : [row.Entry];
        if (!line.IsSelected || Files.SelectedItems.Count < 2 || e.ClickCount > 1) return;
        // Pressing one of several selected files may start a drag, so the others stay selected until the button is released.
        pressedRow = row;
        line.Focus();
        e.Handled = true;
    }

    void ListMoved(object sender, MouseEventArgs e)
    {
        if (pressed == null || e.LeftButton != MouseButtonState.Pressed) return;
        var way = e.GetPosition(Files) - pressedAt;
        if (Math.Abs(way.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(way.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var items = pressed;
        pressed = null;
        pressedRow = null;
        if (Idle()) Drag(items);
    }

    void ListReleased(object sender, MouseButtonEventArgs e)
    {
        pressed = null;
        if (pressedRow == null) return;
        Files.UnselectAll();
        Files.SelectedItem = pressedRow;
        pressedRow = null;
    }

    void DragOverList(object sender, DragEventArgs e)
    {
        var hint = Accepts(e.Data);
        e.Effects = hint != null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        DropText.Text = hint;
        DropHint.Visibility = hint != null ? Visibility.Visible : Visibility.Collapsed;
    }

    void DragLeft(object sender, DragEventArgs e) => DropHint.Visibility = Visibility.Collapsed;

    async void Dropped(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        e.Handled = true;
        e.Effects = DragDropEffects.Copy;
        if (Accepts(e.Data) == null || Take(e.Data) is not { } copy) return;
        // Lets the program the files came from go before any question is asked.
        await Dispatcher.Yield(DispatcherPriority.Background);
        await Run(copy);
    }
}
