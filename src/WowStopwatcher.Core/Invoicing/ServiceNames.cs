namespace WowStopwatcher.Core.Invoicing;

/// <summary>The resolved names of a company's services and its default service name (see <see cref="ServiceNameResolver"/>).</summary>
/// <param name="Services">The services with their names resolved (static kind); the raw text stays as the name when its script failed.</param>
/// <param name="DefaultName">The resolved default service name (trimmed; empty when none); the raw text when its script failed.</param>
/// <param name="ByService">The outcome per service id; an error when its script failed.</param>
/// <param name="Default">The outcome of the default name.</param>
public sealed record ServiceNames(
    IReadOnlyList<CompanyService> Services,
    string DefaultName,
    IReadOnlyDictionary<string, PlaceholderResult> ByService,
    PlaceholderResult Default);
