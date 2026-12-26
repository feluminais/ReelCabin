namespace ReelCabin.Core.Settings;

/// <summary>What is saved for one module.</summary>
public sealed record AddonSettings
{
    /// <summary>The SHA-256 of the package someone agreed to run. Another package under the same name asks again.</summary>
    public string? Allowed { get; init; }

    public bool Off { get; init; }

    /// <summary>The module's own values. It says which it knows. They are set in settings.json.</summary>
    public IReadOnlyDictionary<string, string>? Options { get; init; }
}
