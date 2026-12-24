namespace QuackDroid;

static class Format
{
    public static string Size(long bytes)
    {
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return $"{v.ToString(v < 100 ? "0.#" : "0")} {u[i]}";
    }

    public static string Time(TimeSpan t) =>
        t.TotalHours >= 1 ? L.T("{0} h {1} min", (int)t.TotalHours, t.Minutes) : t.TotalMinutes >= 1 ? L.T("{0} min {1} s", t.Minutes, t.Seconds) : L.T("{0} s", Math.Max(1, t.Seconds));
}

/// <summary>Average speed over the last few seconds.</summary>
class SpeedMeter
{
    const double Window = 8;
    readonly Queue<(double At, long Bytes)> samples = new();
    (double At, long Bytes) last;

    public void Add(double seconds, long bytes)
    {
        samples.Enqueue(last = (seconds, bytes));
        while (samples.Count > 2 && seconds - samples.Peek().At > Window) samples.Dequeue();
    }

    /// <summary>Bytes per second; 0 while unknown or stalled.</summary>
    public double Speed
    {
        get
        {
            if (samples.Count < 2) return 0;
            var (at, bytes) = samples.Peek();
            return last.At - at < 0.5 ? 0 : Math.Max(0, (last.Bytes - bytes) / (last.At - at));
        }
    }
}

/// <summary>Order of the file list: folders first, then the chosen column, then the name.</summary>
class EntryOrder(string column, bool descending) : IComparer<Entry>, System.Collections.IComparer
{
    public int Compare(Entry a, Entry b)
    {
        if (a.IsDir != b.IsDir) return a.IsDir ? -1 : 1;
        var c = column switch
        {
            "Size" => a.Size.CompareTo(b.Size),
            "Modified" => a.Modified.CompareTo(b.Modified),
            _ => 0,
        };
        if (c == 0) c = StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
        return descending ? -c : c;
    }

    int System.Collections.IComparer.Compare(object a, object b) => Compare(((Row)a).Entry, ((Row)b).Entry);
}
