using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Ui.Pages.Game;
using JustModIt.Manager.Ui.Pages.Library;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>The patches of a run that carry most of their files, as one warning about its packages.</summary>
/// <param name="Title">How many there are, or the only one with its size.</param>
/// <param name="Text">What such a patch means for the site.</param>
/// <param name="Files">The files with the sizes of their patches, the largest first; null when the title names the only one.</param>
public sealed record LargePatchWarning(string Title, string Text, FileListView? Files)
{
    /// <summary>Words what a run found; versions and parts that patch the same file name it once, with its largest patch.</summary>
    /// <param name="findings">What the builds of the run found.</param>
    /// <returns>Null when no patch is that large.</returns>
    internal static LargePatchWarning? Of(IEnumerable<PlanFinding> findings)
    {
        List<(string Path, string Size)> patches =
        [
            .. findings.Where(finding => finding.Kind == FindingKind.LargePatch)
                .OrderByDescending(finding => finding.Size).ThenBy(finding => finding.Path, PackagePath.Comparer)
                .DistinctBy(finding => finding.Path, PackagePath.Comparer)
                .Select(finding => (finding.Path!, Formats.FileSize(finding.Size!.Value))),
        ];
        return patches.Count == 0 ? null : new LargePatchWarning(
            Localization.Text.Format(Strings.Creator_LargePatchesTitle, ("count", patches.Count),
                ("path", CreatorWording.Wrappable(patches[0].Path)), ("size", patches[0].Size)),
            Localization.Text.Format(Strings.Creator_LargePatchesText, ("count", patches.Count)),
            patches.Count == 1 ? null : GameWording.FoldedFiles([.. patches.Select(patch => patch.Path)], [.. patches.Select(patch => patch.Size)]));
    }
}
