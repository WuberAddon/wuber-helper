using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;

namespace WuberHelper;

/// <summary>The colours of the Windows app (WuberTheme.cs) on the Mac's own fonts.</summary>
internal static class Look
{
    internal static readonly IBrush Night = Brush.Parse("#0B0B16"), PanelBg = Brush.Parse("#14141F"), Panel2Bg = Brush.Parse("#191926"),
        MeterBg = Brush.Parse("#0F0F19"), Iron = Brush.Parse("#2A2A3A"), IronHi = Brush.Parse("#3B3B4F"), Brass = Brush.Parse("#5C4B22"),
        Gold = Brush.Parse("#F9C53E"), GoldHover = Brush.Parse("#FFD257"), GoldInk = Brush.Parse("#17120A"), Text = Brush.Parse("#ECEBF3"), Muted = Brush.Parse("#A7A4BA"), Dim = Brush.Parse("#9E9BB2");
    internal static readonly FontFamily Mono = new("Menlo");

    internal static void AddTo(Application app)
    {
        var fluent = new FluentTheme();
        fluent.Palettes[Avalonia.Styling.ThemeVariant.Dark] = new ColorPaletteResources { Accent = Color.Parse("#F9C53E"), RegionColor = Color.Parse("#0B0B16") };
        app.Styles.Add(fluent);
        // The tick on a gold box: white on gold cannot be read.
        app.Resources["CheckBoxCheckGlyphForegroundChecked"] = GoldInk;
        app.Resources["CheckBoxCheckGlyphForegroundCheckedPointerOver"] = GoldInk;
        app.Resources["CheckBoxCheckGlyphForegroundCheckedPressed"] = GoldInk;
    }

    internal static Uri Resource(string name) => new($"avares://WuberHelper/Resources/{name}");

    internal static Image Picture(string name, double size) => new() { Source = new Bitmap(AssetLoader.Open(Resource(name))), Width = size, Height = size };

    internal static TextBlock Label(string text = "", IBrush? colour = null, double size = 13) =>
        new() { Text = text, Foreground = colour ?? Text, FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

    internal static TextBlock Heading(string text) { TextBlock t = Label(text, Text, 18); t.FontWeight = FontWeight.Bold; return t; }

    internal static TextBlock Eyebrow(string text, IBrush? colour = null)
    {
        TextBlock t = Label(text, colour ?? Gold, 11);
        t.FontFamily = Mono;
        t.FontWeight = FontWeight.Bold;
        t.TextWrapping = TextWrapping.NoWrap;
        return t;
    }

    internal static Button Button(string text, bool gold = false)
    {
        IBrush back = gold ? Gold : PanelBg, ink = gold ? GoldInk : Text;
        var b = new Button
        {
            Content = text, FontWeight = FontWeight.SemiBold, Padding = new Thickness(14, 7),
            Background = back, Foreground = ink, BorderBrush = gold ? Brass : IronHi, BorderThickness = new Thickness(1)
        };
        // The Fluent theme swaps these in under the pointer, over the colours set above.
        foreach (string state in new[] { "PointerOver", "Pressed" })
        {
            b.Resources["ButtonBackground" + state] = gold ? GoldHover : Panel2Bg;
            b.Resources["ButtonForeground" + state] = ink;
        }
        return b;
    }

    internal static Border Card(Control content, IBrush background, IBrush border) => new()
    {
        Child = content, Background = background, BorderBrush = border, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8), Padding = new Thickness(16)
    };

    internal static StackPanel Row(params Control[] children) => Stack(Orientation.Horizontal, 8, children);
    internal static StackPanel Column(double spacing, params Control[] children) => Stack(Orientation.Vertical, spacing, children);

    private static StackPanel Stack(Orientation o, double spacing, Control[] children)
    {
        var p = new StackPanel { Orientation = o, Spacing = spacing };
        p.Children.AddRange(children);
        return p;
    }

    /// <summary>A grid whose first column takes the room that is left.</summary>
    internal static Grid Table(int columns) => new() { ColumnDefinitions = new ColumnDefinitions("*" + string.Concat(Enumerable.Repeat(",Auto", columns - 1))), ColumnSpacing = 14, RowSpacing = 6 };

    internal static void AddRow(Grid g, params Control[] cells)
    {
        int row = g.RowDefinitions.Count;
        g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int c = 0; c < cells.Length; c++)
        {
            Grid.SetRow(cells[c], row);
            Grid.SetColumn(cells[c], c);
            g.Children.Add(cells[c]);
        }
    }

    internal static ComboBox Picker(string label, string who, IEnumerable<string> items, int selected)
    {
        var box = new ComboBox { ItemsSource = items.ToList(), SelectedIndex = selected, MinWidth = 104, FontSize = 13 };
        Avalonia.Automation.AutomationProperties.SetName(box, $"{label}, {who}");
        return box;
    }

    internal static void SetUp(Window w, Control content)
    {
        w.Title = "Wuber Helper";
        w.Background = Night;
        w.SizeToContent = SizeToContent.WidthAndHeight;
        w.CanResize = false;
        w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        w.Content = new Border { Padding = new Thickness(20), Child = content };
        // A menu bar app has no menu of its own, so Command-W has to be handled here.
        w.KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.W, KeyModifiers.Meta), Command = new CloseCommand(w) });
    }

    private sealed class CloseCommand(Window w) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => w.Close();
    }

    internal static async Task<bool> AskAsync(Window owner, string question, string yes)
    {
        var dlg = new Window();
        Button ok = Button(yes, gold: true), cancel = Button("Cancel");
        ok.IsDefault = true;
        cancel.IsCancel = true;
        ok.Click += (_, _) => dlg.Close(true);
        cancel.Click += (_, _) => dlg.Close(false);
        TextBlock text = Label(question);
        text.MaxWidth = 440;
        StackPanel buttons = Row(cancel, ok);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        SetUp(dlg, Column(16, text, buttons));
        dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        return await dlg.ShowDialog<bool>(owner);
    }

    internal static Task<bool> AskClickerAsync(Window owner, string shownName) =>
        AskAsync(owner, $"List {shownName} as a clicker? Other players' Warlocks will be able to ask them to help summon.", "List as clicker");
}
