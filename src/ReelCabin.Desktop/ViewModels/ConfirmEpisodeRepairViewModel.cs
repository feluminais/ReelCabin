using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>A file whose episodes would change. Only an automatic correction starts ticked.</summary>
public sealed partial class EpisodeRepairRow(EpisodeRepair repair) : ObservableObject
{
    public EpisodeRepair Repair { get; } = repair;

    public string Path => Repair.RelPath;

    /// <summary>"S04E01-E02 → S04E01 · Fun Run".</summary>
    public string Change => $"{Repair.CurrentLabel} \u2192 {Repair.ProposedLabel}";

    /// <summary>Why the episodes change, and whose match it replaces when it is not an automatic one.</summary>
    public string Note => Repair.Kind switch
    {
        RepairKind.Override => $"Your match. {Repair.Reason}",
        RepairKind.Move => $"Matched to a film. {Repair.Reason}",
        _ => Repair.Reason,
    };

    [ObservableProperty]
    public partial bool Include { get; set; } = repair.Kind == RepairKind.Correction;
}

/// <summary>A file left as it is, and why.</summary>
public sealed record EpisodeRepairLeft(string Path, string Note);

/// <summary>What "Check episodes" found for a show: the files whose episodes would change, and those left as they are.</summary>
public sealed partial class ConfirmEpisodeRepairViewModel : ObservableObject
{
    public ConfirmEpisodeRepairViewModel(EpisodeRepairProposal proposal)
    {
        Heading = $"Fix episodes of {proposal.ShowName}?";
        Changes = [.. proposal.Changes.Select(c => new EpisodeRepairRow(c))];
        Skipped = [.. proposal.Skipped.Select(s => new EpisodeRepairLeft(s.RelPath, s.Reason))];
        Intro = proposal.Unchanged == 0 ? null : $"No change needed for {Plural.Of(proposal.Unchanged, "other file")}.";
        foreach (var row in Changes)
        {
            row.PropertyChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(ApplyText));
                OnPropertyChanged(nameof(CanApply));
            };
        }
    }

    public string Heading { get; }

    /// <summary>How many files need no change. Null when there are none.</summary>
    public string? Intro { get; }

    public IReadOnlyList<EpisodeRepairRow> Changes { get; }

    public IReadOnlyList<EpisodeRepairLeft> Skipped { get; }

    public bool HasChanges => Changes.Count > 0;

    public bool HasSkipped => Skipped.Count > 0;

    public string ChangesTitle => $"Change ({Changes.Count})";

    public string SkippedTitle => $"Left as they are ({Skipped.Count})";

    /// <summary>Said when there are rows that start unticked: a match the viewer made changes only on purpose.</summary>
    public string? PickNote => Changes.Any(r => r.Repair.Kind != RepairKind.Correction)
        ? "Your own matches and films are unticked. Tick the ones to change."
        : null;

    public bool CanApply => Changes.Any(r => r.Include);

    public string ApplyText => $"Fix {Plural.Of(Changes.Count(r => r.Include), "file")}";

    /// <summary>The ticked files.</summary>
    public IReadOnlyList<int> Ticked() => [.. Changes.Where(r => r.Include).Select(r => r.Repair.FileId)];

    /// <summary>How many ticked rows replace a match the viewer made, or move a file off a film.</summary>
    public int TickedOverrides => Changes.Count(r => r.Include && r.Repair.Kind != RepairKind.Correction);
}
