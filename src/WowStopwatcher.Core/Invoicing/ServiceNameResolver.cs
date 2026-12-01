namespace WowStopwatcher.Core.Invoicing;

/// <summary>
/// Resolves service names like placeholders: static text has its <c>{{alias}}</c> markers replaced with the invoice values (unknown markers stay as typed),
/// a script runs with the same evaluator and context as placeholder scripts and can read the placeholders.
/// </summary>
public static class ServiceNameResolver
{
    /// <summary>Resolves every service name and the default one; a failing script gives an error result and its raw text stays as the name.</summary>
    /// <param name="services">The company's services, deleted ones included.</param>
    /// <param name="defaultName">The default service name (text or script), or null.</param>
    /// <param name="defaultKind">Whether <paramref name="defaultName"/> is static text or a script.</param>
    /// <param name="values">The invoice values for markers: built-ins that are not row markers and the resolved placeholders.</param>
    /// <param name="placeholders">The resolved placeholders scripts can read; <see cref="ScriptContext.Placeholder"/> of <paramref name="context"/> is ignored.</param>
    /// <param name="context">The script context.</param>
    /// <param name="evaluator">Runs scripts.</param>
    public static ServiceNames Resolve(
        IReadOnlyList<CompanyService> services,
        string? defaultName,
        PlaceholderKind defaultKind,
        IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, PlaceholderResult> placeholders,
        ScriptContext context,
        IScriptEvaluator evaluator)
    {
        var scriptContext = context with { Placeholder = alias => placeholders.TryGetValue(alias, out var p) && p.IsOk ? p.Value : null };

        PlaceholderResult One(string text, PlaceholderKind kind)
        {
            if (kind != PlaceholderKind.Script)
            {
                return new PlaceholderResult(TemplateMarkers.Replace(text, name => values.GetValueOrDefault(name)).Trim(), null);
            }

            try
            {
                return new PlaceholderResult(evaluator.Evaluate(text, scriptContext).Trim(), null);
            }
            catch (ScriptEvaluationException ex)
            {
                return new PlaceholderResult(null, ex.Message, ex.Code);
            }
        }

        var byService = new Dictionary<string, PlaceholderResult>(StringComparer.Ordinal);
        var resolved = new List<CompanyService>(services.Count);
        foreach (var service in services)
        {
            var result = One(service.Name, service.Kind);
            byService[service.Id] = result;
            resolved.Add(service with { Name = result.Value ?? service.Name, Kind = PlaceholderKind.Static });
        }

        var raw = defaultName ?? string.Empty;
        var defaultResult = One(raw, defaultKind);
        return new ServiceNames(resolved, defaultResult.Value ?? raw.Trim(), byService, defaultResult);
    }
}
