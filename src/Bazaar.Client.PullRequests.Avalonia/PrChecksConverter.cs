using Avalonia.Data.Converters;
using Bazaar.Contracts.GitHub;

namespace Bazaar.Client.PullRequests;

/// <summary>Turns a checks rollup into its words (<see cref="PrChecksWords"/>) for a XAML binding.</summary>
public static class PrChecksConverter
{
    /// <summary>The converter instance the list view binds through.</summary>
    public static FuncValueConverter<PrChecksRollup, string> Instance { get; } = new(PrChecksWords.Sentence);
}
