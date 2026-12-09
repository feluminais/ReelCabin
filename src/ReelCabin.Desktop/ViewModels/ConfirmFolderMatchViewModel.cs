using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>A file that would be matched; the viewer can leave it out.</summary>
public sealed partial class FolderMatchRow(FolderMatchFile file) : ObservableObject
{
    public FolderMatchFile File { get; } = file;

    public string Path => File.RelPath;

    public string Note => File.Label ?? "No episode";

    [ObservableProperty]
    public partial bool Include { get; set; } = true;
}

/// <summary>A file that stays in review, and why.</summary>
public sealed record FolderMatchLeft(string Path, string Note);

/// <summary>What the folder match confirmation says: the show, the files that would be matched, and those left in review.</summary>
public sealed partial class ConfirmFolderMatchViewModel : ObservableObject
{
    private readonly FolderMatchProposal _proposal;
    private readonly FolderMatchFile _own;

    public ConfirmFolderMatchViewModel(FolderMatchProposal proposal)
    {
        _proposal = proposal;
        _own = proposal.Matches.Single(m => m.FileId == proposal.FileId);
        Matches = [.. proposal.Matches.Where(m => m.FileId != proposal.FileId).Select(m => new FolderMatchRow(m))];
        Skipped = [.. proposal.Skipped.Select(s => new FolderMatchLeft(s.RelPath, s.Reason))];
        foreach (var row in Matches)
        {
            row.PropertyChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(ApplyText));
                OnPropertyChanged(nameof(RuleNote));
            };
        }

        var show = proposal.Year is { } year ? $"{proposal.ShowName} ({year.ToString(CultureInfo.InvariantCulture)})" : proposal.ShowName;
        Heading = $"Match to {show}?";
        Intro = proposal.Folder.Length == 0
            ? "Files are matched by the season and episode number in their names."
            : $"Files waiting in \"{proposal.Folder}\" are matched by the season and episode number in their names.";
        OwnPath = _own.RelPath;
        OwnNote = _own.Label ?? "No episode";
    }

    public string Heading { get; }

    public string Intro { get; }

    public string OwnPath { get; }

    public string OwnNote { get; }

    public IReadOnlyList<FolderMatchRow> Matches { get; }

    public IReadOnlyList<FolderMatchLeft> Skipped { get; }

    public bool HasMatches => Matches.Count > 0;

    public bool HasSkipped => Skipped.Count > 0;

    public string MatchesTitle => $"Also matched ({Matches.Count})";

    public string SkippedTitle => $"Stay in Needs review ({Skipped.Count})";

    /// <summary>Said once a row is unticked: only a whole folder keeps the rule for files added later.</summary>
    public string? RuleNote => Matches.All(r => r.Include) ? null : "Files added to this folder later won't be matched.";

    /// <summary>The button that applies the ticked files.</summary>
    public string ApplyText => $"Match {Plural.Of(1 + Matches.Count(r => r.Include), "file")}";

    /// <summary>The chosen file and the ticked ones. Leaving one out also drops the folder rule.</summary>
    public FolderMatchProposal Ticked() => _proposal with
    {
        Matches = [_own, .. Matches.Where(r => r.Include).Select(r => r.File)],
        Remember = Matches.All(r => r.Include),
    };

    /// <summary>The chosen file only, with no folder rule.</summary>
    public FolderMatchProposal OwnOnly() => _proposal with { Matches = [_own], Remember = false };
}
