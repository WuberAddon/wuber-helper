using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace WuberHelper.Linux;

/// <summary>The pieces the windows are built from, in the look of the Windows Helper.</summary>
internal static class Ui
{
    public static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));

    public static Bitmap Image(string name) => new(AssetLoader.Open(new Uri($"avares://wuber-helper/Resources/{name}")));

    public static WindowIcon Icon() => new(AssetLoader.Open(new Uri("avares://wuber-helper/Resources/wuber.ico")));

    public static TextBlock Text(string text, string? classes = null, double maxWidth = double.PositiveInfinity)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = maxWidth, VerticalAlignment = VerticalAlignment.Center };
        if (classes is not null) t.Classes.AddRange(classes.Split(' '));
        return t;
    }

    public static TextBlock Eyebrow(string text) => Text(text.ToUpperInvariant(), "eyebrow");

    /// <summary>A panel with a thin border and a coloured line along its top.</summary>
    public static Border Card(string bg, string accent, Control content) => new()
    {
        Classes = { "card" },
        Background = Brush(bg),
        Child = new DockPanel
        {
            Children = { new Border { Height = 2, Background = Brush(accent), Margin = new Thickness(-15, -13, -15, 11), [DockPanel.DockProperty] = Dock.Top }, content }
        }
    };

    public static Border Tag(string text, string bg, string fg, string border) => new()
    {
        Classes = { "tag" },
        Background = Brush(bg),
        BorderBrush = Brush(border),
        Child = new TextBlock { Text = text, Foreground = Brush(fg) }
    };

    public static Button Button(string text, bool gold = false, Action? click = null)
    {
        var b = new Button { Content = text };
        if (gold) b.Classes.Add("gold");
        if (click is not null) b.Click += (_, _) => click();
        return b;
    }

    public static StackPanel Row(params Control[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        p.Children.AddRange(children);
        return p;
    }

    public static StackPanel Column(params Control[] children)
    {
        var p = new StackPanel();
        p.Children.AddRange(children);
        return p;
    }

    /// <summary>A small window with a message and two buttons; true when the first is pressed.</summary>
    public static async Task<bool> Ask(Window owner, string message, string yes, string no)
    {
        bool answer = false;
        var dlg = new Window
        {
            Title = "Wuber Helper", Icon = Icon(), SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        var buttons = Row(Button(yes, gold: true, () => { answer = true; dlg.Close(); }), Button(no, click: dlg.Close));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        dlg.Content = new StackPanel { Margin = new Thickness(18), Spacing = 16, Children = { Text(message, maxWidth: 440), buttons } };
        await dlg.ShowDialog(owner);
        return answer;
    }

    public static Task<bool> ConfirmClicker(Window owner, string characterName) => Ask(owner,
        $"List {characterName} as a clicker? Other players' Warlocks will be able to ask them to help summon.",
        "List as clicker", "Cancel");
}
