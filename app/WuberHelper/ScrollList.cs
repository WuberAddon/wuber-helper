using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WuberHelper;

/// <summary>
/// The character table inside its card. It is as tall as its rows until the window would no longer fit the screen
/// (ThemedForm sets the limit); past that the rows scroll, and everything around them stays where it is.
/// </summary>
internal sealed class ScrollList : Panel
{
    private readonly TableLayoutPanel _table;
    private int _maxViewHeight = int.MaxValue;
    private int _rebuilding;
    private bool _fitting;

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);

    public ScrollList(TableLayoutPanel table)
    {
        _table = table;
        // The list sizes the table itself: at least as wide as the card, as tall as its rows.
        table.AutoSize = false;
        table.Dock = DockStyle.None;
        table.Location = Point.Empty;
        AutoScroll = true;
        Dock = DockStyle.Fill;
        Margin = new Padding(0);
        Controls.Add(table);
        table.Layout += (_, _) => Fit();
    }

    /// <summary>The tallest the list may be, in pixels.</summary>
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int MaxViewHeight
    {
        get => _maxViewHeight;
        set
        {
            if (_maxViewHeight == value) return;
            _maxViewHeight = value;
            Fit();
        }
    }

    internal bool Scrolls => _table.Height > Height;

    /// <summary>Call before the rows are cleared and filled again; dispose when they are all back.</summary>
    internal Rebuilding Rebuild() => new(this);

    internal sealed class Rebuilding : IDisposable
    {
        private readonly ScrollList _list;
        private readonly int _scrolledTo;

        public Rebuilding(ScrollList list)
        {
            _list = list;
            _scrolledTo = -list.AutoScrollPosition.Y;
            list._rebuilding++;
        }

        /// <summary>False when nothing in the list changed: then the list is not fitted and laid out again.</summary>
        public bool Changed { get; set; } = true;

        // The window redraws itself while it is being read: the player stays where they had scrolled to.
        public void Dispose()
        {
            _list._rebuilding--;
            if (!Changed) return;
            _list.Fit();
            _list.AutoScrollPosition = new Point(0, _scrolledTo);
        }
    }

    internal void ScrollByWheel(int delta)
    {
        int lines = SystemInformation.MouseWheelScrollLines;
        int step = (lines > 0 ? lines : 3) * Font.Height;
        AutoScrollPosition = new Point(0, Math.Max(0, -AutoScrollPosition.Y - delta * step / SystemInformation.MouseWheelScrollDelta));
    }

    private void Fit()
    {
        if (_fitting || _rebuilding > 0) return;
        _fitting = true;
        try
        {
            Size rows = _table.GetPreferredSize(Size.Empty);
            bool scrolls = rows.Height > _maxViewHeight;
            int barWidth = scrolls ? SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi) : 0;
            Size = new Size(rows.Width + barWidth, Math.Min(rows.Height, _maxViewHeight));
        }
        finally { _fitting = false; }
        PerformLayout();
    }

    // The table is sized here, on every layout and before the scroll bars are worked out, so it always matches the
    // width the card has given the list. Worked out from our own size: ClientSize still counts an old scroll bar.
    protected override void OnLayout(LayoutEventArgs levent)
    {
        if (_table is not null && _rebuilding == 0)
        {
            Size rows = _table.GetPreferredSize(Size.Empty);
            int bar = rows.Height > Height ? SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi) : 0;
            var size = new Size(Math.Max(Width - bar, rows.Width), rows.Height);
            if (_table.Size != size)
            {
                bool fitting = _fitting;
                _fitting = true;
                try { _table.Size = size; }
                finally { _fitting = fitting; }
            }
        }
        base.OnLayout(levent);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { _ = SetWindowTheme(Handle, "DarkMode_Explorer", null); } // a dark scroll bar
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }
}
