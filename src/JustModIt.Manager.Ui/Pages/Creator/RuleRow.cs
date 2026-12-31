using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Projects;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Ui.Controls;
using JustModIt.Manager.Ui.Pages.Game;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>What a hosting rule says about the package, with what the author can do about it.</summary>
public enum RuleKind
{
    /// <summary>No package goes out with it: a file the site does not take has to go, or a changed game file to be put back.</summary>
    Error,

    /// <summary>A warning the author may accept.</summary>
    Accept,

    /// <summary>A third-party tool, which needs its licence and source.</summary>
    Tool,

    /// <summary>A library the package adds, which is the author's own code or, when the author says so, a tool.</summary>
    Library,

    /// <summary>A module of the author's that a custom step runs, which needs its licence and source.</summary>
    Module,

    /// <summary>Worth knowing: it holds nothing back, and the author may leave its files out or put them in.</summary>
    Information,

    /// <summary>Files of the author's that no step takes, to put into the package or to leave out; it holds nothing back.</summary>
    Outside,
}

/// <summary>A finding of the hosting rules in the rules' card.</summary>
/// <param name="key">What the row stands for.</param>
public sealed partial class RuleRow(string key) : ObservableObject, IReviewRow
{
    public string Key { get; } = key;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsError), nameof(IsAccept), nameof(IsOutside), nameof(OffersAccept), nameof(OffersSkip), nameof(AcceptText), nameof(AcceptedText), nameof(IsTool), nameof(IsLibrary), nameof(IsLibraryGroup), nameof(NeedsNotice), nameof(IsNamed),
        nameof(OffersNotice), nameof(CanRemoveNotice), nameof(HasActions), nameof(CanAnswerEach), nameof(IncludeText))]
    public partial RuleKind Kind { get; set; }

    public bool IsError => Kind == RuleKind.Error;

    /// <summary>The author may accept the row as it is, and take that back.</summary>
    public bool IsAccept => Kind is RuleKind.Accept or RuleKind.Outside;

    public bool IsOutside => Kind == RuleKind.Outside;

    public bool OffersAccept => IsAccept && !IsOutside && !IsAccepted;

    public bool OffersSkip => IsOutside && !IsAccepted;

    public bool IsTool => Kind == RuleKind.Tool;

    public bool IsLibrary => Kind == RuleKind.Library;

    /// <summary>The author said the library is another author's tool.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemoveNotice))]
    public partial bool IsThirdParty { get; set; }

    /// <summary>The project holds the library's licence and source, as far as the author gave them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsNotice), nameof(OffersNotice), nameof(CanRemoveNotice))]
    public partial bool HasNotice { get; set; }

    /// <summary>The row asks for the licence and source of a tool, a module or a library.</summary>
    public bool NeedsNotice => IsTool || Kind == RuleKind.Module || (IsLibrary && HasNotice);

    /// <summary>The author's own library, which may carry a licence and source once the author adds them.</summary>
    public bool OffersNotice => IsLibrary && !HasNotice && !IsGroup;

    /// <summary>The files that share the row's answer, such as the libraries of one folder; empty for a row of one file.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGroup), nameof(IsLibraryGroup), nameof(OffersNotice), nameof(IsSingleLibrary), nameof(AcceptText), nameof(ExcludeText),
        nameof(IncludeText), nameof(CanAnswerEach))]
    public partial IReadOnlyList<string> Members { get; set; } = [];

    /// <summary>What each of <see cref="Members"/> is: whose code a library is, or a file's size.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> MemberNotes { get; set; } = [];

    public bool IsGroup => Members.Count > 1;

    public bool IsLibraryGroup => IsLibrary && IsGroup;

    /// <summary><see cref="Members"/> folded with their sizes, for files other than libraries; null for none.</summary>
    [ObservableProperty]
    public partial FileListView? Files { get; set; }

    public string AcceptText => (IsOutside, IsGroup) switch
    {
        (true, true) => Strings.Creator_SkipAll,
        (true, false) => Strings.Creator_Skip,
        (false, true) => Strings.Creator_AcceptAll,
        _ => Strings.Creator_Accept,
    };

    public string AcceptedText => IsOutside ? Strings.Creator_Skipped : Strings.Creator_Accepted;

    public string ExcludeText => IsGroup ? Strings.Creator_ExcludeAll : Strings.Creator_Exclude;

    // A file in error is in the package already, as a patch that a whole copy replaces.
    public string IncludeText => IsError ? Strings.Creator_IncludeWhole : IsGroup ? Strings.Creator_IncludeAll : Strings.Creator_Include;

    /// <summary>A library of its own row, which the author may give to a tool.</summary>
    public bool IsSingleLibrary => IsLibrary && !IsGroup;

    /// <summary>The tool's files beside its own folders, which the author may give to another tool or to none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLooseFiles))]
    public partial IReadOnlyList<ToolFile> LooseFiles { get; set; } = [];

    public bool HasLooseFiles => LooseFiles.Count > 0;

    public bool CanRemoveNotice => IsLibrary && HasNotice && !IsThirdParty;

    [ObservableProperty]
    public partial string Title { get; set; } = "";

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    [ObservableProperty]
    public partial Tone Tone { get; set; }

    [ObservableProperty]
    public partial Geometry Icon { get; set; } = Theme.Icons.CircleX;

    /// <summary>The findings behind the row: one, or one for each operation the rule finds the same file in.</summary>
    public IReadOnlyList<PlanFinding> Findings { get; set; } = [];

    /// <summary>The row can leave the file out, as the findings' operations offer it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActions), nameof(CanAnswerEach))]
    public partial bool CanExclude { get; set; }

    /// <summary>The row can put its files into the package whole: those it leaves out, or those a patch cannot be made for.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActions), nameof(CanAnswerEach))]
    public partial bool CanInclude { get; set; }

    /// <summary>The store's check of the files puts the row's files back.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActions))]
    public partial bool OffersStoreCheck { get; set; }

    /// <summary>The custom step whose page changes what the rule forbids; null for any other finding.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActions))]
    public partial int? Step { get; set; }

    public bool HasActions => CanExclude || CanInclude || IsAccept || OffersStoreCheck || Step is not null;

    public bool CanAnswerEach => IsGroup && (CanExclude || CanInclude || IsAccept);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersAccept), nameof(OffersSkip))]
    public partial bool IsAccepted { get; set; }

    /// <summary>The tool's id, for a tool's row.</summary>
    public string ToolId { get; set; } = "";

    /// <summary>The tool's licence and source are its preset's, since the author gave none of their own.</summary>
    [ObservableProperty]
    public partial bool IsPreset { get; set; }

    /// <summary>How many of the package's files are the tool's and which, e.g. "163 files: the MelonLoader folder and winhttp.dll".</summary>
    [ObservableProperty]
    public partial string ToolFiles { get; set; } = "";

    /// <summary>The heading over what the tool's preset declares; empty when it declares nothing.</summary>
    [ObservableProperty]
    public partial string WritesTitle { get; set; } = "";

    /// <summary>The paths the tool's preset declares, files first.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Writes { get; set; } = [];

    /// <summary>What each of <see cref="Writes"/> is.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> WriteNotes { get; set; } = [];

    /// <summary>The library's game path, or a module's path in the author's folder, for their rows.</summary>
    public string Path { get; set; } = "";

    /// <summary>The library's or module's file name as its notice takes it, which names the notice until the author names the tool.</summary>
    public string FileName => LibraryNotice.NameAfterFile(Path);

    /// <summary>The package's description calls it what the author likes, unlike a tool the rules know.</summary>
    public bool IsNamed => !IsTool;

    /// <summary>What the package's description calls the library or the module.</summary>
    [ObservableProperty]
    public partial string LibraryName { get; set; } = "";

    [ObservableProperty]
    public partial string License { get; set; } = "";

    [ObservableProperty]
    public partial string Source { get; set; } = "";

    [ObservableProperty]
    public partial bool IsComplete { get; set; }

    /// <summary>What another project of the library gives for it, offered while the row's own is incomplete; null for none.</summary>
    public KnownNotice? KnownNotice { get; set; }

    /// <summary>The words of the link that takes <see cref="KnownNotice"/>; empty while there is none.</summary>
    [ObservableProperty]
    public partial string UseNoticeText { get; set; } = "";

    /// <summary>Called when the author typed the tool's licence or source, or the library's name.</summary>
    public Action<RuleRow>? Edited { get; set; }

    // Only on the author's click, since filling it in unasked would clear a block the author never looked at; one edit for all three.
    [RelayCommand]
    private void UseNotice()
    {
        if (KnownNotice is not { } known || Edited is not { } edited)
        {
            return;
        }

        Edited = null;
        (License, Source, LibraryName) = (known.License, known.SourceUrl, known.Name.Length > 0 ? known.Name : LibraryName);
        Edited = edited;
        edited(this);
    }

    partial void OnLibraryNameChanged(string value) => Edited?.Invoke(this);

    partial void OnLicenseChanged(string value) => Edited?.Invoke(this);

    partial void OnSourceChanged(string value) => Edited?.Invoke(this);
}

/// <summary>A tool's file beside its folders, with the sentence that says whose it is.</summary>
/// <param name="Path">The file's game path.</param>
/// <param name="Text">E.g. "winhttp.dll belongs to MelonLoader".</param>
public sealed record ToolFile(string Path, string Text)
{
    /// <summary>The screen-reader name of the button that changes whose the file is.</summary>
    public string ChangeName => Localization.Text.Format(Strings.Creator_ChangeToolName, ("file", Path));
}
