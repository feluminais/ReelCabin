using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The values some of the listed titles have of a tag, for its filter.</summary>
public sealed record TagOptions(TitleFields Field, string Label, IReadOnlyList<string> Values)
{
    /// <summary>The tags the titles have, in the order of <see cref="TitleTags.Fields"/>. One that no title has is left out.</summary>
    public static IReadOnlyList<TagOptions> From(IReadOnlyCollection<FilterSubject> subjects)
    {
        var options = new List<TagOptions>();
        foreach (var field in TitleTags.Fields)
        {
            var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var kinds = new HashSet<TitleKind>();
            foreach (var subject in subjects)
            {
                var before = values.Count;
                var any = false;
                foreach (var value in TitleTags.Of(subject.Facts, field))
                {
                    values.Add(value);
                    any = true;
                }

                if (any) kinds.Add(subject.Kind);
            }

            if (values.Count == 0) continue;

            var label = string.Join(" or ", kinds.Order().Select(kind => FieldLabels.One(field, kind)).Distinct()
                .Select((name, i) => i == 0 ? name : name.ToLowerInvariant()));
            options.Add(new TagOptions(field, label, field == TitleFields.AgeRating
                ? values.OrderBy(AgeRatings.Rank).ThenBy(v => v, StringComparer.OrdinalIgnoreCase).ToList()
                : values.Order(StringComparer.CurrentCultureIgnoreCase).ToList()));
        }

        return options;
    }
}

/// <summary>
/// One of the filters under "More filters". A tag with few values is a list to pick from, and one with many is a name to
/// type, which filters nothing until it is a name some title has.
/// </summary>
public sealed partial class TagFilter(TitleFields field, Action changed) : ObservableObject
{
    private static readonly FilterChoice Any = new("Any", null);

    private bool _quiet;

    public TitleFields Field { get; } = field;

    public bool IsList { get; } = field is TitleFields.AgeRating or TitleFields.Countries or TitleFields.Status;

    [ObservableProperty]
    public partial string Label { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOffered))]
    public partial IReadOnlyList<string> Names { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<FilterChoice> Choices { get; private set; } = [Any];

    /// <summary>The name typed.</summary>
    [ObservableProperty]
    public partial string? Text { get; set; } = "";

    /// <summary>The entry picked. The list pushes null while its entries are replaced.</summary>
    [ObservableProperty]
    public partial FilterChoice? Selected { get; set; } = Any;

    /// <summary>Some title has a value to pick.</summary>
    public bool IsOffered => Names.Count > 0;

    /// <summary>The value the titles have to have. Null filters nothing.</summary>
    public string? Picked
    {
        get => IsList ? Selected?.Value as string : FilterBarViewModel.Known(Names, Text);
        internal set => Show(Label, Names, value, value);
    }

    /// <summary>
    /// Takes the values of the titles now listed. Null when none has any. What is picked stays, listed or not, and so does
    /// a name half typed.
    /// </summary>
    internal void Offer(TagOptions? options) => Show(options?.Label ?? Label, options?.Values ?? [], Picked, Text);

    private void Show(string label, IReadOnlyList<string> names, string? picked, string? typed)
    {
        _quiet = true;
        Label = label;
        if (picked is not null && !names.Contains(picked, StringComparer.OrdinalIgnoreCase)) names = [.. names, picked];
        if (!Names.SequenceEqual(names))
        {
            Names = names;
            if (IsList) Choices = [Any, .. names.Select(name => new FilterChoice(name, name))];
        }

        if (IsList) Selected = Choices.FirstOrDefault(c => Equals(c.Value, picked)) ?? Any;
        else Text = typed ?? "";
        _quiet = false;
    }

    partial void OnTextChanged(string? value) => Raise();

    partial void OnSelectedChanged(FilterChoice? value) => Raise();

    private void Raise()
    {
        if (!_quiet) changed();
    }
}
