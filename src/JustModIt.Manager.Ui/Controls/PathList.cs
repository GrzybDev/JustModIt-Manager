using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using JustModIt.Manager.Ui.Theme;

namespace JustModIt.Manager.Ui.Controls;

/// <summary>
/// Game files in a frame, one a line in a fixed-width face with the folder dimmed and the name bright, each optionally
/// followed by a dimmed note; a long path wraps inside the frame rather than widening the page.
/// </summary>
public sealed class PathList : Border
{
    /// <summary>The game-relative paths, with forward slashes.</summary>
    public static readonly StyledProperty<IReadOnlyList<string>?> PathsProperty =
        AvaloniaProperty.Register<PathList, IReadOnlyList<string>?>(nameof(Paths));

    /// <summary>A note for each of <see cref="Paths"/>, in the same order, such as why the file is listed; none for no notes.</summary>
    public static readonly StyledProperty<IReadOnlyList<string>?> NotesProperty =
        AvaloniaProperty.Register<PathList, IReadOnlyList<string>?>(nameof(Notes));

    private readonly StackPanel _lines = new() { Spacing = 2 };

    /// <summary>Creates an empty list.</summary>
    public PathList() => Child = _lines;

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
            Rebuild();
        }
    }

    protected override void OnAttachedToLogicalTree(Avalonia.LogicalTree.LogicalTreeAttachmentEventArgs e)
    {
        base.OnAttachedToLogicalTree(e);
        Rebuild();
    }

    private void Rebuild()
    {
        _lines.Children.Clear();
        var secondary = StatusLine.ThemeBrush(this, "TextSecondaryBrush");
        var bright = StatusLine.ThemeBrush(this, "TextBrush");
        var mono = this.FindResource(ActualThemeVariant, "MonoFont") as FontFamily ?? FontFamily.Default;
        var paths = Paths ?? [];
        var notes = Notes is { } given && given.Count == paths.Count ? given : null;
        for (var index = 0; index < paths.Count; index++)
        {
            var path = paths[index];
            var cut = path.LastIndexOf('/') + 1;
            var text = new TextBlock { FontFamily = mono, FontSize = 13, LineHeight = 20, TextWrapping = TextWrapping.Wrap };
            text.Inlines = [new Run(path[..cut]) { Foreground = secondary }, new Run(path[cut..]) { Foreground = bright }];
            var icon = new Icon
            {
                Data = Icons.File,
                Width = 14,
                Height = 14,
                Margin = new Thickness(0, 3, 0, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Foreground = secondary,
            };
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8 };
            Grid.SetColumn(text, 1);
            line.Children.Add(icon);
            line.Children.Add(text);
            if (notes is not null)
            {
                var note = new TextBlock { Text = notes[index], FontSize = 13, LineHeight = 20, Margin = new Thickness(16, 0, 0, 0), Foreground = secondary };
                Grid.SetColumn(note, 2);
                line.Children.Add(note);
            }

            _lines.Children.Add(line);
        }
    }
}
