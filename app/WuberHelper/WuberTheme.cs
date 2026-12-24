using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;

namespace WuberHelper;

internal static class WuberTheme
{
    /// <summary>
    /// Takes every child off and frees their window and drawing handles: a cleared control keeps its handles until it is
    /// disposed, and the Helper redraws its rows for days. They are disposed after the current message, because the click
    /// that asked for the redraw can belong to one of them.
    /// </summary>
    internal static void ClearAndDispose(Control parent)
    {
        if (parent.Controls.Count == 0) return;
        var removed = new Control[parent.Controls.Count];
        parent.Controls.CopyTo(removed, 0);
        parent.Controls.Clear();
        DisposeAfterMessage(parent, removed);
    }

    /// <summary>Frees controls already taken off <paramref name="parent"/>, after the current message when it can.</summary>
    internal static void DisposeAfterMessage(Control parent, IReadOnlyList<Control> removed)
    {
        if (removed.Count == 0) return;
        void DisposeRemoved() { foreach (Control c in removed) c.Dispose(); }
        if (parent.IsHandleCreated && !parent.IsDisposed)
        {
            try { parent.BeginInvoke(DisposeRemoved); return; }
            catch (InvalidOperationException) { }
        }
        DisposeRemoved();
    }

    public static readonly Color Night = ColorTranslator.FromHtml("#0B0B16");
    public static readonly Color HeaderBg = ColorTranslator.FromHtml("#0D0D19");
    public static readonly Color PanelBg = ColorTranslator.FromHtml("#14141F");
    public static readonly Color Panel2Bg = ColorTranslator.FromHtml("#191926");
    public static readonly Color MeterBg = ColorTranslator.FromHtml("#0F0F19");
    public static readonly Color InputBg = ColorTranslator.FromHtml("#0E0E18");
    public static readonly Color Iron = ColorTranslator.FromHtml("#2A2A3A");
    public static readonly Color IronHi = ColorTranslator.FromHtml("#3B3B4F");
    public static readonly Color Brass = ColorTranslator.FromHtml("#5C4B22");
    public static readonly Color WindowBorderGold = ColorTranslator.FromHtml("#D6AA50");
    internal const int WindowBorderGoldColorRef = 0x0050AAD6;
    public static readonly Color Gold = ColorTranslator.FromHtml("#F9C53E");
    public static readonly Color GoldHover = ColorTranslator.FromHtml("#FFD257");
    public static readonly Color GoldLip = ColorTranslator.FromHtml("#7A5A0A");
    public static readonly Color GoldInk = ColorTranslator.FromHtml("#17120A");
    public static readonly Color Text = ColorTranslator.FromHtml("#ECEBF3");
    public static readonly Color Muted = ColorTranslator.FromHtml("#A7A4BA");
    public static readonly Color Dim = ColorTranslator.FromHtml("#9E9BB2");

    public static readonly Font UiFont = new("Segoe UI", 9.5f, FontStyle.Regular);
    public static readonly Font UiBold = new("Segoe UI", 9.5f, FontStyle.Bold);
    public static readonly Font HeadingFont = new("Segoe UI", 13.5f, FontStyle.Bold);
    public static readonly Font EyebrowFont = new("Consolas", 8f, FontStyle.Bold);
    public static readonly Font MonoFont = new("Consolas", 8.5f, FontStyle.Regular);

    private static readonly Dictionary<string, Image> ImageCache = new(StringComparer.Ordinal);
    private static Icon? _appIcon;

    [DllImport("dwmapi.dll")]
    internal static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    internal static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    internal static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    internal static int LogicalToDevicePx(int logicalPx, int dpi) =>
        Math.Max(1, (int)MathF.Round(logicalPx * (Math.Max(96, dpi) / 96f)));

    public static void ApplyDarkChrome(Form form)
    {
        form.BackColor = Night;
        form.ForeColor = Text;
        form.Font = UiFont;
        _appIcon ??= LoadIcon("WuberHelper.Resources.wuber.ico");
        if (_appIcon is not null) form.Icon = _appIcon;
        form.HandleCreated += (_, _) =>
        {
            try { int dark = 1; _ = DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int)); }
            catch { }
        };
    }

    public static Image? LoadImage(string resourceName)
    {
        if (ImageCache.TryGetValue(resourceName, out Image? cached)) return cached;
        using Stream? s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
        if (s is null) return null;
        Image img = Image.FromStream(s);
        ImageCache[resourceName] = img;
        return img;
    }

    private static Icon? LoadIcon(string resourceName)
    {
        using Stream? s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
        return s is not null ? new Icon(s) : null;
    }

    public static void StyleGoldButton(Button b, int height = 34)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.BackColor = Gold;
        b.ForeColor = GoldInk;
        b.Font = UiBold;
        b.Cursor = Cursors.Hand;
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.BorderColor = GoldLip;
        b.FlatAppearance.MouseOverBackColor = GoldHover;
        b.FontChanged += (_, _) => SizeButton(b, height);
        b.TextChanged += (_, _) => SizeButton(b, height);
        SizeButton(b, height);
    }

    public static void StyleGhostButton(Button b, int height = 34)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.BackColor = PanelBg;
        b.ForeColor = Text;
        b.Font = UiBold;
        b.Cursor = Cursors.Hand;
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.BorderColor = IronHi;
        b.FlatAppearance.MouseOverBackColor = Panel2Bg;
        b.FontChanged += (_, _) => SizeButton(b, height);
        b.TextChanged += (_, _) => SizeButton(b, height);
        SizeButton(b, height);
    }

    public static void SizeButton(Button b, int height = 34)
    {
        b.AutoSize = false;
        Size sz = TextRenderer.MeasureText(b.Text, b.Font);
        b.Size = new Size(sz.Width + 28, Math.Max(height, sz.Height + 12));
    }

    public static TagLabel CreateTag(string text, Color bg, Color fg, Color border) => new(text, bg, fg, border);

    public static Label Eyebrow(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        AutoSize = true,
        Font = EyebrowFont,
        ForeColor = Gold,
        Margin = new Padding(0, 0, 0, 6)
    };
}

internal sealed class DarkCheckBox : CheckBox
{
    private const int BoxSize = 15;
    private const int Gap = 8;

    public DarkCheckBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        AutoSize = true;
        Cursor = Cursors.Hand;
    }

    private string? _measuredText;
    private Font? _measuredFont;
    private Size _measuredSize;

    public override Size GetPreferredSize(Size proposedSize)
    {
        // Layout asks often; the text is measured again only when it or the font changed.
        if (!ReferenceEquals(_measuredText, Text) || !ReferenceEquals(_measuredFont, Font))
        {
            _measuredText = Text;
            _measuredFont = Font;
            _measuredSize = string.IsNullOrEmpty(Text) ? Size.Empty : TextRenderer.MeasureText(Text, Font);
        }
        Size textSz = _measuredSize;
        int w = BoxSize + (string.IsNullOrEmpty(Text) ? 0 : Gap + textSz.Width) + 4;
        int h = Math.Max(BoxSize + 4, textSz.Height + 4);
        return new Size(w, h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color bg = Parent?.BackColor ?? WuberTheme.PanelBg;
        g.Clear(bg);

        int y = (Height - BoxSize) / 2;
        var rect = new Rectangle(1, y, BoxSize - 1, BoxSize - 1);

        Color fill = !Enabled ? ColorTranslator.FromHtml("#12121D") : (Checked ? WuberTheme.Gold : WuberTheme.InputBg);
        Color border = !Enabled ? WuberTheme.Iron : (Checked ? WuberTheme.Gold : WuberTheme.IronHi);
        using (var br = new SolidBrush(fill)) g.FillRectangle(br, rect);
        using (var pen = new Pen(border, 1f)) g.DrawRectangle(pen, rect);

        if (Checked)
        {
            using var ck = new Pen(Enabled ? WuberTheme.GoldInk : WuberTheme.Dim, 2f);
            g.DrawLines(ck, [new Point(4, y + 7), new Point(7, y + 10), new Point(12, y + 4)]);
        }

        if (!string.IsNullOrEmpty(Text))
        {
            Rectangle tr = new(BoxSize + Gap, 0, Math.Max(1, Width - BoxSize - Gap), Height);
            TextRenderer.DrawText(g, Text, Font, tr, Enabled ? WuberTheme.Text : WuberTheme.Dim,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        }
    }
}

internal sealed class DarkComboBox : ComboBox
{
    private int _minWidth = 96;

    public DarkComboBox()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        BackColor = WuberTheme.InputBg;
        ForeColor = WuberTheme.Text;
        ItemHeight = 20;
        // Windows shows 8 choices and hides the rest below; every realm type should be in view at once.
        MaxDropDownItems = 12;
    }

    public void SizeToItems(int minWidth = 96)
    {
        _minWidth = minWidth;
        int maxW = 0;
        foreach (object? item in Items)
        {
            int w = TextRenderer.MeasureText(item?.ToString() ?? string.Empty, Font).Width;
            if (w > maxW) maxW = w;
        }
        int textH = TextRenderer.MeasureText("Ag", Font).Height;
        ItemHeight = Math.Max(20, textH + 4);
        // The height is ours to state: a table lays the box out by the size set here, not by the height Windows gives it later.
        Size = new Size(Math.Max(minWidth, maxW + 34), ItemHeight + 6);
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        SizeToItems(_minWidth);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        bool isEdit = (e.State & DrawItemState.ComboBoxEdit) != 0;
        bool selected = !isEdit && (e.State & DrawItemState.Selected) != 0;
        Color bg = !Enabled ? ColorTranslator.FromHtml("#12121D") : (selected ? WuberTheme.Panel2Bg : WuberTheme.InputBg);
        Color fg = !Enabled ? WuberTheme.Dim : (selected ? WuberTheme.Gold : WuberTheme.Text);
        using var br = new SolidBrush(bg);
        e.Graphics.FillRectangle(br, e.Bounds);
        if (e.Index < 0 || e.Index >= Items.Count) return;
        TextRenderer.DrawText(e.Graphics, Items[e.Index]?.ToString() ?? string.Empty, Font, e.Bounds, fg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
    }

    internal void InvokeWndProcForTest(ref Message m) => WndProc(ref m);

    internal void InvokeMouseWheelForTest(MouseEventArgs e) => OnMouseWheel(e);

    // In a list that scrolls, the wheel moves the list. Left to Windows, it would change the pick in a closed box that
    // still has the focus.
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        ScrollList? list = null;
        for (Control? p = Parent; p is not null && list is null; p = p.Parent) list = p as ScrollList;
        if (!DroppedDown && list is { Scrolls: true })
        {
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
            list.ScrollByWheel(e.Delta);
            return;
        }
        base.OnMouseWheel(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x000F && m.WParam != IntPtr.Zero)
        {
            m.WParam = IntPtr.Zero;
        }
        base.WndProc(ref m);
        if (m.Msg is not (0x000F or 0x0317 or 0x0318)) return; // WM_PAINT, WM_PRINT, WM_PRINTCLIENT
        if (!IsHandleCreated || Width <= 0 || Height <= 0) return;

        try
        {
            using Graphics g = m.Msg == 0x000F
                ? Graphics.FromHwnd(Handle)
                : (m.WParam != IntPtr.Zero ? Graphics.FromHdc(m.WParam) : Graphics.FromHwnd(Handle));

            Color bg = Enabled ? WuberTheme.InputBg : ColorTranslator.FromHtml("#12121D");
            Color border = Focused ? WuberTheme.Gold : (Enabled ? WuberTheme.IronHi : WuberTheme.Iron);
            Color fg = Enabled ? WuberTheme.Text : WuberTheme.Dim;

            using (var br = new SolidBrush(bg)) g.FillRectangle(br, new Rectangle(0, 0, Width, Height));
            string text = SelectedIndex >= 0 && SelectedIndex < Items.Count ? (Items[SelectedIndex]?.ToString() ?? string.Empty) : Text;
            if (!string.IsNullOrEmpty(text))
            {
                Rectangle textRect = new(6, 1, Math.Max(0, Width - 24), Math.Max(0, Height - 2));
                TextRenderer.DrawText(g, text, Font, textRect, fg,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            using (var pen = new Pen(border, 1f)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            int ax = Width - 12, ay = Height / 2 - 2;
            using var chev = new Pen(Enabled ? WuberTheme.Muted : WuberTheme.Dim, 1.5f);
            g.DrawLines(chev, [new Point(ax, ay), new Point(ax + 3, ay + 3), new Point(ax + 6, ay)]);
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or InvalidOperationException)
        {
        }
    }
}

internal sealed class TagLabel : Label
{
    private Color _border;

    public TagLabel(string text, Color bg, Color fg, Color border)
    {
        _border = border;
        Text = text;
        BackColor = bg;
        ForeColor = fg;
        Font = WuberTheme.EyebrowFont;
        AutoSize = true;
        TextAlign = ContentAlignment.MiddleCenter;
        UseMnemonic = false;
        Padding = new Padding(6, 3, 6, 3);
        Margin = new Padding(0, 2, 0, 2);
    }

    /// <summary>Changes the text and colours, touching only what differs.</summary>
    /// <returns>True when the text changed (and with it, maybe, the size); colours only repaint.</returns>
    public bool SetLook(string text, Color bg, Color fg, Color border)
    {
        bool textChanged = false;
        if (Text != text) { Text = text; textChanged = true; }
        if (BackColor != bg) BackColor = bg;
        if (ForeColor != fg) ForeColor = fg;
        if (_border != border)
        {
            _border = border;
            Invalidate();
        }
        return textChanged;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(_border, 1f);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}

internal sealed class CardPanel : Panel
{
    private readonly Color _topAccent;

    public CardPanel(Color bg, Color topAccent)
    {
        _topAccent = topAccent;
        BackColor = bg;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16, 14, 16, 14);
        Dock = DockStyle.Fill;
        DoubleBuffered = true;
        Resize += (_, _) => Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var borderPen = new Pen(WuberTheme.Iron, 1f);
        e.Graphics.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
        using var topBrush = new SolidBrush(_topAccent);
        e.Graphics.FillRectangle(topBrush, 1, 1, Math.Max(0, Width - 2), 2);
    }
}

internal sealed class LampBadge : Control
{
    private bool _paused;

    public LampBadge()
    {
        DoubleBuffered = true;
        Size sz = TextRenderer.MeasureText("CONNECTED", WuberTheme.EyebrowFont);
        Size = new Size(Math.Max(106, sz.Width + 30), Math.Max(24, sz.Height + 10));
    }

    internal void SetPaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Color bg = _paused ? ColorTranslator.FromHtml("#242230") : WuberTheme.Gold;
        Color border = _paused ? WuberTheme.IronHi : ColorTranslator.FromHtml("#8A6A10");
        Color fg = _paused ? WuberTheme.Muted : WuberTheme.GoldInk;

        using var bgBrush = new SolidBrush(bg);
        using var pen = new Pen(border, 1f);
        e.Graphics.FillRectangle(bgBrush, 0, 0, Width - 1, Height - 1);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);

        if (_paused)
        {
            using var dotPen = new Pen(WuberTheme.Dim, 1.5f);
            e.Graphics.DrawEllipse(dotPen, 9, 8, 7, 7);
        }
        else
        {
            using var dotBrush = new SolidBrush(fg);
            e.Graphics.FillEllipse(dotBrush, 9, 8, 7, 7);
        }

        TextRenderer.DrawText(
            e.Graphics,
            _paused ? "PAUSED" : "CONNECTED",
            WuberTheme.EyebrowFont,
            new Rectangle(20, 0, Width - 22, Height),
            fg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
    }
}

internal sealed class PortalControl : Control
{
    internal const int CountLogicalPx = 96;
    internal const int CrestLogicalPx = 112;
    private readonly bool _crestMode;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly Image? _portalImg;
    private readonly Image? _crestImg;
    private float _phase;
    private int _count;
    private bool _paused;
    private Form? _form;
    // Drawing objects kept between frames: the portal turns 30 times a second.
    private readonly GraphicsPath _glowPath = new();
    private PathGradientBrush? _glowBrush;
    private Size _glowSize;
    private readonly SolidBrush _greenMote = new(Color.FromArgb(190, 164, 232, 92));
    private readonly SolidBrush _purpleMote = new(Color.FromArgb(200, 205, 125, 245));
    private readonly GraphicsPath _crestClip = new();
    private readonly SolidBrush _coreBrush = new(Color.FromArgb(242, 14, 12, 26));
    private readonly Pen _goldPen = new(Color.FromArgb(185, 249, 197, 62), 1.5f);
    private (Size Size, string Text, BadgeLayout Layout, Font Number, Font Label)? _badge;

    public PortalControl(bool crestMode)
    {
        _crestMode = crestMode;
        DoubleBuffered = true;
        SetStyle(ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        ApplyDpiScale(96);
        _portalImg = WuberTheme.LoadImage("WuberHelper.Resources.portal-256.png");
        _crestImg = crestMode ? WuberTheme.LoadImage("WuberHelper.Resources.logo-96.png") : null;
        _timer = new System.Windows.Forms.Timer { Interval = 33 };
        _timer.Tick += (_, _) =>
        {
            if (!ShouldAnimate()) { _timer.Stop(); return; }
            _phase += 0.033f;
            Invalidate();
        };
        UpdateAnimation();
    }

    /// <summary>True while the portal turns: not paused, and its window is on screen (not hidden in the tray, not minimised).</summary>
    internal bool Animating => _timer.Enabled;

    private bool ShouldAnimate() =>
        !_paused && !IsDisposed && Visible && (_form ?? FindForm()) is { } form && form.Visible && form.WindowState != FormWindowState.Minimized;

    // The window hides to the tray and is shown again many times; the portal only turns while it can be seen.
    private void UpdateAnimation()
    {
        if (ShouldAnimate()) { if (!_timer.Enabled) _timer.Start(); }
        else if (_timer.Enabled) _timer.Stop();
    }

    private void WatchForm()
    {
        Form? form = FindForm();
        if (ReferenceEquals(form, _form)) return;
        if (_form is not null) { _form.VisibleChanged -= OnFormChanged; _form.Resize -= OnFormChanged; }
        _form = form;
        if (_form is not null) { _form.VisibleChanged += OnFormChanged; _form.Resize += OnFormChanged; }
    }

    private void OnFormChanged(object? sender, EventArgs e) => UpdateAnimation();

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        WatchForm();
        UpdateAnimation();
    }

    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);
        WatchForm();
        UpdateAnimation();
    }

    internal void ApplyDpiScale(int dpi)
    {
        int px = WuberTheme.LogicalToDevicePx(_crestMode ? CrestLogicalPx : CountLogicalPx, dpi);
        if (Width != px || Height != px) Size = new Size(px, px);
        Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDpiScale(DeviceDpi);
        WatchForm();
        UpdateAnimation();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        ApplyDpiScale(DeviceDpi);
    }

    internal readonly record struct BadgeLayout(RectangleF Plate, Rectangle NumberRect, Rectangle LabelRect, float NumberFontSize, float LabelFontSize);

    internal static string FormatBadgeCount(int count) =>
        count > 999 ? $"{count / 1000.0:0.0}k" : count.ToString();

    internal static BadgeLayout ComputeBadgeLayout(int width, int height, string countText, FontFamily family)
    {
        float cx = width / 2f;
        float cy = height / 2f;
        float core = Math.Min(width, height) * 0.68f;
        float radius = core / 2f;
        float safeRadius = Math.Max(4f, radius - 3f);
        RectangleF plate = new(cx - radius, cy - radius, core, core);

        float labelFontSize = Math.Max(9f, width * 0.115f);
        float numberFontSize = Math.Max(13f, width * 0.27f);
        Size numSize = Size.Empty;
        Size lblSize = Size.Empty;

        const int gap = 2;
        while (labelFontSize >= 7f)
        {
            using var lblFont = new Font(family, labelFontSize, FontStyle.Regular, GraphicsUnit.Pixel);
            lblSize = TextRenderer.MeasureText("names", lblFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            float testNum = numberFontSize;
            bool fits = false;
            while (testNum >= 9f)
            {
                using var numFont = new Font(family, testNum, FontStyle.Bold, GraphicsUnit.Pixel);
                numSize = TextRenderer.MeasureText(countText, numFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
                int totalH = numSize.Height + gap + lblSize.Height;
                float topY = cy - totalH / 2f;
                float lblTopY = topY + numSize.Height + gap;

                bool fitsNum = BoxFitsCircle(cx, cy, safeRadius, cx - numSize.Width / 2f, topY, numSize.Width, numSize.Height);
                bool fitsLbl = BoxFitsCircle(cx, cy, safeRadius, cx - lblSize.Width / 2f, lblTopY, lblSize.Width, lblSize.Height);
                if (fitsNum && fitsLbl)
                {
                    numberFontSize = testNum;
                    fits = true;
                    break;
                }
                testNum -= 0.5f;
            }
            if (fits) break;
            labelFontSize -= 0.5f;
        }

        int finalH = numSize.Height + gap + lblSize.Height;
        int startY = (int)MathF.Round(cy - finalH / 2f);
        Rectangle numberRect = new((int)MathF.Round(cx - numSize.Width / 2f), startY, numSize.Width, numSize.Height);
        Rectangle labelRect = new((int)MathF.Round(cx - lblSize.Width / 2f), startY + numSize.Height + gap, lblSize.Width, lblSize.Height);
        return new BadgeLayout(plate, numberRect, labelRect, numberFontSize, labelFontSize);
    }

    private static bool BoxFitsCircle(float cx, float cy, float r, float x, float y, float w, float h)
    {
        float r2 = r * r;
        float dx1 = x - cx, dx2 = x + w - cx;
        float dy1 = y - cy, dy2 = y + h - cy;
        return dx1 * dx1 + dy1 * dy1 <= r2
            && dx2 * dx2 + dy1 * dy1 <= r2
            && dx1 * dx1 + dy2 * dy2 <= r2
            && dx2 * dx2 + dy2 * dy2 <= r2;
    }

    internal void SetState(int count, bool paused)
    {
        _count = count;
        _paused = paused;
        UpdateAnimation();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        float cx = Width / 2f, cy = Height / 2f;
        float pulse = _paused ? 0.55f : 0.78f + 0.22f * MathF.Sin(_phase * 1.4f);

        if (Width > 4 && Height > 4)
        {
            if (_glowBrush is null || _glowSize != Size)
            {
                _glowBrush?.Dispose();
                _glowPath.Reset();
                _glowPath.AddEllipse(2, 2, Width - 4, Height - 4);
                _glowBrush = new PathGradientBrush(_glowPath) { SurroundColors = [Color.FromArgb(0, 93, 242, 138)] };
                _glowSize = Size;
            }
            _glowBrush.CenterColor = Color.FromArgb((int)(120 * pulse), 136, 63, 218);
            g.FillEllipse(_glowBrush, 2, 2, Width - 4, Height - 4);
        }

        if (_portalImg is not null)
        {
            float angle = -(_phase * 45f) % 360f;
            GraphicsState st = g.Save();
            g.TranslateTransform(cx, cy);
            g.RotateTransform(angle);
            float s = Width * 0.88f;
            g.DrawImage(_portalImg, -s / 2f, -s / 2f, s, s);
            g.Restore(st);
        }

        if (_crestMode)
        {
            for (int i = 0; i < 8; i++)
            {
                float a = -_phase * 0.9f + i * (MathF.PI * 2f / 8f);
                float r = Width * 0.34f + 4f * MathF.Sin(_phase * 2f + i);
                float mx = cx + MathF.Cos(a) * r, my = cy + MathF.Sin(a) * r;
                g.FillEllipse(i % 3 == 0 ? _greenMote : _purpleMote, mx - 1.5f, my - 1.5f, 3f, 3f);
            }
            if (_crestImg is not null)
            {
                float bob = _paused ? 0f : MathF.Sin(_phase * 1.1f) * 2.5f;
                float cs = Width * 0.44f;
                _crestClip.Reset();
                _crestClip.AddEllipse(cx - cs / 2f, cy - cs / 2f + bob, cs, cs);
                g.SetClip(_crestClip);
                g.DrawImage(_crestImg, cx - cs / 2f, cy - cs / 2f + bob, cs, cs);
                g.ResetClip();
            }
        }
        else
        {
            string countText = FormatBadgeCount(_count);
            // The layout measures text in many fonts: worked out again only when the size or the count changes.
            if (_badge is not { } b || b.Size != Size || b.Text != countText)
            {
                if (_badge is { } old) { old.Number.Dispose(); old.Label.Dispose(); }
                BadgeLayout fitted = ComputeBadgeLayout(Width, Height, countText, WuberTheme.HeadingFont.FontFamily);
                _badge = (Size, countText, fitted,
                    new Font(WuberTheme.HeadingFont.FontFamily, fitted.NumberFontSize, FontStyle.Bold, GraphicsUnit.Pixel),
                    new Font(WuberTheme.UiFont.FontFamily, fitted.LabelFontSize, FontStyle.Regular, GraphicsUnit.Pixel));
            }
            (_, _, BadgeLayout layout, Font numFont, Font lblFont) = _badge.Value;
            g.FillEllipse(_coreBrush, layout.Plate);
            g.DrawEllipse(_goldPen, layout.Plate);

            TextRenderer.DrawText(g, countText, numFont, layout.NumberRect, WuberTheme.Gold,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "names", lblFont, layout.LabelRect, WuberTheme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Stop();
            _timer.Dispose();
            if (_form is not null) { _form.VisibleChanged -= OnFormChanged; _form.Resize -= OnFormChanged; _form = null; }
            _glowBrush?.Dispose();
            _glowPath.Dispose();
            _crestClip.Dispose();
            _greenMote.Dispose();
            _purpleMote.Dispose();
            _coreBrush.Dispose();
            _goldPen.Dispose();
            if (_badge is { } badge) { badge.Number.Dispose(); badge.Label.Dispose(); _badge = null; }
        }
        base.Dispose(disposing);
    }
}

public class ThemedForm : Form
{
    internal delegate int DwmAttributeSetter(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private const int CS_DROPSHADOW = 0x00020000;
    private const int WS_MINIMIZEBOX = 0x00020000;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int WM_NCLBUTTONDBLCLK = 0x00A3;
    private const int WM_GETMINMAXINFO = 0x0024;
    private const int HTCAPTION = 0x0002;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;
    private const int DWMWA_BORDER_COLOR = 34;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    private readonly TableLayoutPanel _shell;
    private readonly TableLayoutPanel _titleGrid;
    private readonly PictureBox _titleCrest;
    private readonly Label _titleLabel;
    private DwmAttributeSetter _setDwmAttribute = WuberTheme.DwmSetWindowAttribute;
    private bool _useManagedDragForTest;
    private bool _managedDragging;
    private Point _managedDragStart;

    public bool PaintsSquareBorder { get; private set; } = true;

    // A window with a list of characters names it here: the list is what gives way when the screen is not tall enough.
    private protected ScrollList? CharacterList;
    private Rectangle? _workingAreaForTest;
    private bool _fittingScreen;

    /// <summary>The part of the screen the window has to fit in (the screen less the taskbar).</summary>
    private Rectangle WorkingArea => _workingAreaForTest ?? Screen.FromControl(this).WorkingArea;

    internal void SetWorkingAreaForTest(Rectangle area)
    {
        _workingAreaForTest = area;
        FitToScreen(keepOnScreen: true);
    }

    /// <summary>
    /// Limits the character list so that the whole window, buttons included, fits the screen; then, if the window's
    /// bottom edge is below the screen, moves it up.
    /// </summary>
    private void FitToScreen(bool keepOnScreen)
    {
        if (_fittingScreen || CharacterList is null || !IsHandleCreated || WindowState != FormWindowState.Normal) return;
        _fittingScreen = true;
        try
        {
            Rectangle area = WorkingArea;
            // Twice: a shorter list gets a scroll bar, which can change how the lines around it wrap.
            for (int pass = 0; pass < 2; pass++)
            {
                int aroundTheList = _shell.Height + Padding.Vertical - CharacterList.Height;
                int room = area.Height - aroundTheList;
                CharacterList.MaxViewHeight = Math.Max(WuberTheme.LogicalToDevicePx(96, DeviceDpi), room);
            }
            int height = _shell.Height + Padding.Vertical;
            int width = _shell.Width + Padding.Horizontal;
            ClientSize = new Size(width, height);
            if (keepOnScreen && Bounds.Right > area.Left && Bounds.Left < area.Right && Bounds.Bottom > area.Bottom)
                Top = Math.Max(area.Top, area.Bottom - Height);
        }
        finally { _fittingScreen = false; }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        FitToScreen(keepOnScreen: false);
    }

    // Back from the tray or the taskbar: the screen may have changed while it was away.
    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        FitToScreen(keepOnScreen: false);
    }

    // After a drag: it may be on another screen now, taller or shorter than the last.
    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        FitToScreen(keepOnScreen: false);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        FitToScreen(keepOnScreen: false);
    }

    internal void EnableManagedDragForTest(bool enabled) => _useManagedDragForTest = enabled;
    internal void SetDwmAttributeSetterForTest(DwmAttributeSetter setter) => _setDwmAttribute = setter;

    public Panel TitleBar { get; }
    public TableLayoutPanel ContentHost { get; }
    public Button minimiseButton { get; }
    public Button closeButton { get; }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ClassStyle |= CS_DROPSHADOW;
            cp.Style |= WS_MINIMIZEBOX;
            return cp;
        }
    }

    protected ThemedForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = true;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(2);
        DoubleBuffered = true;
        WuberTheme.ApplyDarkChrome(this);
        Text = "Wuber Helper";

        TitleBar = new Panel
        {
            Name = "titleBar",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(0, 34),
            Dock = DockStyle.Fill,
            BackColor = WuberTheme.HeaderBg,
            Margin = new Padding(0)
        };
        TitleBar.Paint += (_, e) =>
        {
            using var pen = new Pen(WuberTheme.Iron, 1f);
            e.Graphics.DrawLine(pen, 0, TitleBar.Height - 1, TitleBar.Width - 1, TitleBar.Height - 1);
        };

        _titleCrest = new PictureBox
        {
            Image = WuberTheme.LoadImage("WuberHelper.Resources.logo-96.png"),
            SizeMode = PictureBoxSizeMode.Zoom,
            Size = new Size(16, 16),
            Margin = new Padding(12, 9, 8, 8)
        };
        _titleLabel = new Label
        {
            Text = "Wuber Helper",
            AutoSize = true,
            Font = WuberTheme.UiBold,
            ForeColor = WuberTheme.Text,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 8, 1)
        };

        minimiseButton = new Button
        {
            Name = "minimiseButton",
            AccessibleName = "Minimise",
            Text = "\u2013",
            TabStop = true,
            FlatStyle = FlatStyle.Flat,
            BackColor = WuberTheme.HeaderBg,
            ForeColor = WuberTheme.Muted,
            Size = new Size(36, 33),
            Cursor = Cursors.Hand,
            Margin = new Padding(0)
        };
        minimiseButton.FlatAppearance.BorderSize = 0;
        minimiseButton.FlatAppearance.MouseOverBackColor = WuberTheme.Panel2Bg;
        minimiseButton.FontChanged += (_, _) => SizeCaptionButton(minimiseButton);
        minimiseButton.Click += (_, _) => WindowState = FormWindowState.Minimized;

        closeButton = new Button
        {
            Name = "closeButton",
            AccessibleName = "Close",
            Text = "\u00D7",
            TabStop = true,
            FlatStyle = FlatStyle.Flat,
            BackColor = WuberTheme.HeaderBg,
            ForeColor = WuberTheme.Muted,
            Size = new Size(36, 33),
            Cursor = Cursors.Hand,
            DialogResult = DialogResult.None,
            Margin = new Padding(0)
        };
        closeButton.FlatAppearance.BorderSize = 0;
        closeButton.FlatAppearance.MouseOverBackColor = ColorTranslator.FromHtml("#6E1E2A");
        closeButton.FontChanged += (_, _) => SizeCaptionButton(closeButton);
        closeButton.Click += (_, _) => Close();
        CancelButton = closeButton;

        _titleGrid = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = WuberTheme.HeaderBg,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        _titleGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _titleGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _titleGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _titleGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _titleGrid.Controls.Add(_titleCrest, 0, 0);
        _titleGrid.Controls.Add(_titleLabel, 1, 0);
        _titleGrid.Controls.Add(minimiseButton, 2, 0);
        _titleGrid.Controls.Add(closeButton, 3, 0);
        TitleBar.Controls.Add(_titleGrid);

        WireDrag(TitleBar);
        WireDrag(_titleGrid);
        WireDrag(_titleCrest);
        WireDrag(_titleLabel);

        ContentHost = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 1,
            Dock = DockStyle.Fill,
            Padding = new Padding(20),
            Margin = new Padding(0),
            BackColor = WuberTheme.Night
        };
        ContentHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _shell = new TableLayoutPanel
        {
            Name = "windowShell",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Location = new Point(2, 2),
            Margin = new Padding(0),
            BackColor = WuberTheme.Night
        };
        _shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _shell.Controls.Add(TitleBar, 0, 0);
        _shell.Controls.Add(ContentHost, 0, 1);
        _shell.SizeChanged += (_, _) =>
        {
            if (_fittingScreen) return;
            EnsureClientFitsShell();
            FitToScreen(keepOnScreen: true);
        };
        Controls.Add(_shell);
    }

    private static void SizeCaptionButton(Button b)
    {
        Size sz = TextRenderer.MeasureText(b.Text, b.Font);
        b.Size = new Size(Math.Max(36, sz.Width + 20), Math.Max(33, sz.Height + 12));
    }

    private void EnsureClientFitsShell()
    {
        int needW = _shell.Width + Padding.Horizontal;
        int needH = _shell.Height + Padding.Vertical;
        if (ClientSize.Width < needW || ClientSize.Height < needH)
            ClientSize = new Size(Math.Max(ClientSize.Width, needW), Math.Max(ClientSize.Height, needH));
    }

    protected void SetContent(Control content)
    {
        content.Dock = DockStyle.Fill;
        content.Margin = new Padding(0);
        ContentHost.Controls.Add(content, 0, 0);
    }

    private void WireDrag(Control c)
    {
        c.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || e.Clicks != 1) return;
            if (_useManagedDragForTest)
            {
                _managedDragging = true;
                _managedDragStart = e.Location;
                return;
            }
            WuberTheme.ReleaseCapture();
            WuberTheme.SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        };
        c.MouseMove += (_, e) =>
        {
            if (!_managedDragging) return;
            Location = new Point(Location.X + (e.X - _managedDragStart.X), Location.Y + (e.Y - _managedDragStart.Y));
        };
        c.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) _managedDragging = false;
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int roundHr = -1;
        int borderHr = -1;
        try { int round = DWMWCP_ROUND; roundHr = _setDwmAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int)); }
        catch { }
        try { int border = WuberTheme.WindowBorderGoldColorRef; borderHr = _setDwmAttribute(Handle, DWMWA_BORDER_COLOR, ref border, sizeof(int)); }
        catch { }

        bool dwmHandlesBorder = roundHr == 0 && borderHr == 0;
        PaintsSquareBorder = !dwmHandlesBorder;
        Padding = dwmHandlesBorder ? new Padding(0) : new Padding(2);
        _shell.Location = dwmHandlesBorder ? new Point(0, 0) : new Point(2, 2);
        EnsureClientFitsShell();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!PaintsSquareBorder) return;
        using var pen = new Pen(WuberTheme.WindowBorderGold, 1f);
        e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        if (ClientSize.Width > 3 && ClientSize.Height > 3)
            e.Graphics.DrawRectangle(pen, 1, 1, ClientSize.Width - 3, ClientSize.Height - 3);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        EnsureClientFitsShell();
        FitToScreen(keepOnScreen: true);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCLBUTTONDBLCLK) return;
        if (m.Msg == WM_GETMINMAXINFO && m.LParam != IntPtr.Zero)
        {
            base.WndProc(ref m);
            MINMAXINFO mmi = Marshal.PtrToStructure<MINMAXINFO>(m.LParam);
            if (mmi.ptMaxTrackSize.X < 4096) mmi.ptMaxTrackSize.X = 4096;
            if (mmi.ptMaxTrackSize.Y < 4096) mmi.ptMaxTrackSize.Y = 4096;
            Marshal.StructureToPtr(mmi, m.LParam, false);
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }
}

public sealed class ClickerConfirmDialog : ThemedForm
{
    public bool Confirmed { get; private set; }
    public Button listAsClickerButton { get; } = new() { Name = "listAsClickerButton", Text = "List as clicker", Margin = new Padding(0, 0, 8, 0) };
    public Button cancelButton { get; } = new() { Name = "cancelButton", Text = "Cancel", Margin = new Padding(0) };

    public ClickerConfirmDialog(string characterName)
    {
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        WuberTheme.StyleGoldButton(listAsClickerButton, 34);
        WuberTheme.StyleGhostButton(cancelButton, 34);

        listAsClickerButton.Click += (_, _) => { Confirmed = true; DialogResult = DialogResult.OK; Close(); };
        cancelButton.Click += (_, _) => { Confirmed = false; DialogResult = DialogResult.Cancel; Close(); };
        AcceptButton = listAsClickerButton;
        CancelButton = cancelButton;

        var msg = new Label
        {
            Name = "confirmMessageLabel",
            Text = $"List {characterName} as a clicker? Other players' Warlocks will be able to ask them to help summon.",
            AutoSize = true,
            MaximumSize = new Size(440, 0),
            ForeColor = WuberTheme.Text,
            Margin = new Padding(0, 0, 0, 16)
        };

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0)
        };
        buttons.Controls.AddRange([listAsClickerButton, cancelButton]);

        var root = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = new Padding(0) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(msg, 0, 0);
        root.Controls.Add(buttons, 0, 1);
        SetContent(root);
    }
}
