using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustModIt.Manager.Ui.Controls;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>The view of <see cref="ProjectPageViewModel"/>.</summary>
public sealed partial class ProjectPage : UserControl
{
    // Below this width the table and the bar keep too little room beside the panel, so the panel stands over them.
    private const double OverlayBelow = 1000;

    // Below this height a step's log above the bar would push the bar out of the window, so the failure scrolls.
    private const double ShortBelow = 700;

    private const string AnswerEach = "answerEach";

    // The buttons of a rule or a warning that go once they are pressed, each with the one that takes its press back.
    private static readonly Dictionary<string, string> Opposites = new(StringComparer.Ordinal)
    {
        ["accept"] = "undoAccept", ["undoAccept"] = "accept", ["include"] = "exclude", ["exclude"] = "include", [AnswerEach] = "",
    };

    private ProjectPageViewModel? _page;
    private CreatorSession? _session;
    private bool _isBuilding;
    private (Vector Offset, CustomStepViewModel Opened, NavigationMethod How)? _steps;
    private (string Opposite, object? Parameter, HashSet<string?> About, int Place, NavigationMethod How)? _pressed;

    /// <summary>Creates the view.</summary>
    public ProjectPage()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            Lay(e.NewSize.Width < OverlayBelow);
            Classes.Set("short", e.NewSize.Height < ShortBelow);
        };
        // A step's log that unfolds in a short window comes into sight.
        BuildProblem.SizeChanged += (_, e) =>
        {
            if (e.PreviousSize.Height > 0 && e.NewSize.Height > e.PreviousSize.Height)
            {
                ProblemScroll.ScrollToEnd();
            }
        };
        // A click on another cell picks it rather than closing the panel.
        LightDismiss.Connect(this, Aside, TabContent, () => _page is { IsPanelOpen: true, IsOverlay: true }, () => _page!.IsPanelOpen = false);
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(Button.ClickEvent, OnClicked);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _page = DataContext as ProjectPageViewModel;
        if (_page is not null)
        {
            _page.PropertyChanged += OnPageChanged;
            _page.Build.PropertyChanged += OnBuildChanged;
            _session = _page.Session;
            _session?.PropertyChanged += OnSessionChanged;
            Lay(Bounds.Width is > 0 and < OverlayBelow);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_page is not null)
        {
            _page.PropertyChanged -= OnPageChanged;
            _page.Build.PropertyChanged -= OnBuildChanged;
            _session?.PropertyChanged -= OnSessionChanged;
            (_page, _session) = (null, null);
        }
    }

    // The panel takes the focus when it opens and gives it back to its cell when it closes.
    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProjectPageViewModel.IsPanelOpen) && _page is { } page)
        {
            (page.IsPanelOpen ? ClosePanel : CellButton(page.Cell))?.Focus(NavigationMethod.Tab);
        }

        if (e.PropertyName == nameof(ProjectPageViewModel.StepPage) && _page is { } changed)
        {
            TurnTo(changed.StepPage);
        }
    }

    // A custom step's page starts at its top with the focus, and the steps come back as they were left, with the focus on the step.
    private void TurnTo(CustomStepViewModel? step)
    {
        if (step is not null)
        {
            var isKeyboard = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control { Classes: var classes } && classes.Contains(":focus-visible");
            _steps = (_steps?.Offset ?? TabScroll.Offset, step, isKeyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified);
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_page?.StepPage != step)
            {
                return;
            }

            TabScroll.Offset = step is null && _steps is { } left ? left.Offset : default;
            if (step is not null)
            {
                this.GetVisualDescendants().OfType<CustomStepView>().FirstOrDefault()?.Focus();
            }
            else if (_steps is { } back)
            {
                // A step that was removed leaves its place to the next one, else to the last, else to the card that adds one.
                var place = Math.Min(back.Opened.Index, (_page?.Session?.Part.Steps.Count ?? 0) - 1);
                this.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => place < 0 ? button.Name == "AddCustom"
                    : button.Classes.Contains("editStep") && button.DataContext is StepRow row && row.Index == place)?.Focus(back.How);
                _steps = null;
            }
        }, DispatcherPriority.Loaded);
    }

    // A long run scrolls its list, which keeps the package being built in sight, and the ready ones come into sight once it ends.
    private void OnBuildChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BuildViewModel.State) && _page is { Build: var build })
        {
            if (_isBuilding && build.IsBuilt)
            {
                Dispatcher.UIThread.Post(() => this.GetVisualDescendants().OfType<BuiltCard>().FirstOrDefault()?.BringIntoView(), DispatcherPriority.Loaded);
            }

            _isBuilding = build.IsBuilding;
        }

        if (e.PropertyName == nameof(BuildViewModel.CurrentRow) && _page?.Build.CurrentRow is { } row)
        {
            Dispatcher.UIThread.Post(() => RunRows.ContainerFromItem(row)?.BringIntoView(), DispatcherPriority.Loaded);
        }
    }

    // The pressed button's row goes with the next plan, so what it was is taken down now.
    private void OnClicked(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button button && Opposites.Keys.FirstOrDefault(button.Classes.Contains) is { } pressed)
        {
            var row = button.CommandParameter as RuleRow;
            _pressed = (Opposites[pressed], button.CommandParameter, row?.Findings.SelectMany(finding => new[] { finding.AcknowledgementKey, finding.Path }).ToHashSet() ?? [],
                row is null ? 0 : _page!.Review.OpenRules.IndexOf(row), button.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Unspecified);
            // Answering for each file only parts the row, with no plan to wait for.
            if (pressed == AnswerEach)
            {
                MoveFocusOnceLaidOut();
            }
        }
    }

    // A pressed button hides with the plan that holds its answer, and the keyboard's focus would go with it.
    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CreatorSession.Review))
        {
            MoveFocusOnceLaidOut();
        }
    }

    // The focus goes to the way back from what was pressed, else to the file's next answer, else to the row that took the place. The
    // rows' buttons change, and a row may move to another list, with the layout that follows the plan.
    private void MoveFocusOnceLaidOut()
    {
        if (_pressed is not var (opposite, parameter, about, place, how))
        {
            return;
        }

        _pressed = null;
        void MoveFocus(object? laidOut, EventArgs args)
        {
            LayoutUpdated -= MoveFocus;
            var buttons = this.GetVisualDescendants().OfType<Button>().Where(button => button is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }).ToList();
            Button? InRow(Func<RuleRow, bool> isMeant) => buttons.Find(button => button.CommandParameter is RuleRow row && isMeant(row));
            // An answered file may join a row that answers for several, or leave one.
            var next = buttons.Find(button => button.Classes.Contains(opposite) && (Equals(button.CommandParameter, parameter)
                || (button.CommandParameter is RuleRow row && row.Findings.Any(finding => about.Contains(finding.AcknowledgementKey ?? finding.Path)))));
            if (next is null && parameter is RuleRow)
            {
                next = InRow(row => row.Findings.Any(finding => about.Contains(finding.Path))) ?? InRow(row => _page?.Review.OpenRules.IndexOf(row) >= place)
                    ?? buttons.FindLast(button => button.CommandParameter is RuleRow) ?? buttons.Find(button => button.Name is "AllOperations" or "AddCustom");
            }

            next?.Focus(how);
        }

        LayoutUpdated += MoveFocus;
    }

    private void Lay(bool overlay)
    {
        Classes.Set("overlay", overlay);
        Grid.SetColumn(Aside, overlay ? 0 : 1);
        Grid.SetColumnSpan(Aside, overlay ? 2 : 1);
        if (_page is not null)
        {
            _page.IsOverlay = overlay;
        }
    }

    // The arrows move between the table's cells, row by row over the versions.
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_page is not { IsTable: true } page || e.Source is not Button { DataContext: CellViewModel cell } || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        var cells = page.Cells.ToList();
        var index = cells.IndexOf(cell) + e.Key switch
        {
            Key.Left => -1,
            Key.Right => 1,
            Key.Up => -page.Heads.Count,
            Key.Down => page.Heads.Count,
            _ => 0,
        };
        if (index != cells.IndexOf(cell) && index >= 0 && index < cells.Count && CellButton(cells[index]) is { } next)
        {
            next.Focus(NavigationMethod.Directional);
            e.Handled = true;
        }
    }

    private Button? CellButton(CellViewModel? cell) =>
        this.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Classes.Contains("cell") && button.DataContext == cell);
}
