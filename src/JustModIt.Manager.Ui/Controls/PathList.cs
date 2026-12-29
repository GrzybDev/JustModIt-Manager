using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using JustModIt.Manager.Ui.Theme;

namespace JustModIt.Manager.Ui.Controls;

/// <summary>
/// Game files in a frame, one a line in a fixed-width face with the folder dimmed and the name bright, each optionally
/// followed by a dimmed note; a long path wraps inside the frame rather than widening the page, and a long list scrolls inside
/// it rather than pushing the page's other parts away.
/// </summary>
public sealed class PathList : Border
{
    /// <summary>The game-relative paths, with forward slashes.</summary>
    public static readonly StyledProperty<IReadOnlyList<string>?> PathsProperty =
        AvaloniaProperty.Register<PathList, IReadOnlyList<string>?>(nameof(Paths));

    /// <summary>A note for each of <see cref="Paths"/>, in the same order, such as why the file is listed; none for no notes.</summary>
    public static readonly StyledProperty<IReadOnlyList<string>?> NotesProperty =
        AvaloniaProperty.Register<PathList, IReadOnlyList<string>?>(nameof(Notes));

    private const int LinesShown = 10;
    private const double LineHeight = 22;

    private readonly ItemsControl _lines;
    private readonly ScrollViewer _scroller;

    /// <summary>Creates an empty list.</summary>
    public PathList()
    {
        _lines = new ItemsControl
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            // A line scrolled out of sight is built once more without its data.
            ItemTemplate = new FuncDataTemplate<Line?>((line, _) => line is null ? null : Row(line)),
        };
        // The bar stands in the frame's own padding, and half a line at the end shows that the list goes on.
        Child = _scroller = new ScrollViewer
        {
            Content = _lines,
            MaxHeight = (LinesShown + 0.5) * LineHeight,
            Margin = new Thickness(0, 0, -12, 0),
            Padding = new Thickness(0, 0, 12, 0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    public IReadOnlyList<string>? Paths
    {
        get => GetValue(PathsProperty);
        set => SetValue(PathsProperty, value);
    }

    public IReadOnlyList<string>? Notes
    {
        get => GetValue(NotesProperty);
        set => SetValue(NotesProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PathsProperty || change.Property == NotesProperty)
        {
            var paths = Paths ?? [];
            var notes = Notes is { } given && given.Count == paths.Count ? given : null;
            _lines.ItemsSource = paths.Select((path, index) => new Line(path, notes?[index])).ToList();
            // Only the lines in sight are laid out, so a list as wide as they are would change its width as it scrolls.
            var scrolls = paths.Count > LinesShown;
            Classes.Set("long", scrolls);
            _scroller.Focusable = scrolls;
        }
    }

    private Grid Row(Line line)
    {
        var secondary = StatusLine.ThemeBrush(this, "TextSecondaryBrush");
        var cut = line.Path.LastIndexOf('/') + 1;
        var text = new TextBlock
        {
            FontFamily = this.FindResource(ActualThemeVariant, "MonoFont") as FontFamily ?? FontFamily.Default,
            FontSize = 13,
            LineHeight = 20,
            TextWrapping = TextWrapping.Wrap,
            Inlines = [new Run(line.Path[..cut]) { Foreground = secondary }, new Run(line.Path[cut..]) { Foreground = StatusLine.ThemeBrush(this, "TextBrush") }],
        };
        var icon = new Icon
        {
            Data = Icons.File,
            Width = 14,
            Height = 14,
            Margin = new Thickness(0, 3, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Foreground = secondary,
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8, Margin = new Thickness(0, 1) };
        Grid.SetColumn(text, 1);
        row.Children.Add(icon);
        row.Children.Add(text);
        if (line.Note is { Length: > 0 })
        {
            var note = new TextBlock { Text = line.Note, FontSize = 13, LineHeight = 20, Margin = new Thickness(16, 0, 0, 0), Foreground = secondary };
            Grid.SetColumn(note, 2);
            row.Children.Add(note);
        }

        return row;
    }

    private sealed record Line(string Path, string? Note);
}
