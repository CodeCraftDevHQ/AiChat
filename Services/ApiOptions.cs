namespace AiChat.Services;

/// <summary>Pure helpers for the chat's "API settings" panel (connector inputs changed per chat).</summary>
public static class ApiOptions
{
    /// <summary>The API's own values with the chat's changes on top.</summary>
    public static Dictionary<string, string> Merge(IReadOnlyDictionary<string, string> baseValues, IReadOnlyDictionary<string, string>? overrides)
    {
        var r = new Dictionary<string, string>(baseValues);
        if (overrides != null)
            foreach (var (k, v) in overrides) r[k] = v;
        return r;
    }

    /// <summary>
    /// Splits the visible inputs into "quick" (top of the panel) and "more" (collapsed).
    /// "quick": true / false in the JSON decides; when no input says anything, the mode and the first three inputs are quick.
    /// "hidden": true inputs are only in the API settings.
    /// </summary>
    public static (List<ConnInput> Quick, List<ConnInput> More) Split(IEnumerable<ConnInput> inputs)
    {
        var visible = inputs.Where(i => !i.Hidden).ToList();
        var explicitQuick = visible.Any(i => i.Id != "mode" && i.Quick != null);
        var quick = new List<ConnInput>();
        var more = new List<ConnInput>();
        var autoLeft = 3;
        foreach (var i in visible)
        {
            bool q;
            if (i.Id == "mode") q = i.Quick != false;
            else if (explicitQuick) q = i.Quick == true;
            else q = i.Quick ?? autoLeft-- > 0;
            (q ? quick : more).Add(i);
        }
        return (quick, more);
    }

    /// <summary>The value of every input of the current mode (the user's value, else the default); "seed" can be left out.</summary>
    public static Dictionary<string, string> Snapshot(IEnumerable<ConnInput> inputs, IReadOnlyDictionary<string, string> values, bool includeSeed = true)
    {
        var r = new Dictionary<string, string>();
        foreach (var i in inputs)
        {
            if (!includeSeed && i.Id == "seed") continue;
            r[i.Id] = values.TryGetValue(i.Id, out var v) ? v : i.Default;
        }
        return r;
    }

    /// <summary>A short label such as "Image · 16:9 · 2K": the mode, then the short select / number values and switched-on options.</summary>
    public static string Summary(IEnumerable<ConnInput> inputs, IReadOnlyDictionary<string, string> values, int maxParts = 4)
    {
        var parts = new List<string>();
        foreach (var i in inputs)
        {
            if (i.Hidden || i.Id == "seed" || parts.Count >= maxParts) continue;
            var v = values.TryGetValue(i.Id, out var x) ? x : i.Default;
            if (string.IsNullOrWhiteSpace(v)) continue;
            if (i.Type == "bool") { if (v.Equals("true", StringComparison.OrdinalIgnoreCase)) parts.Add(i.Label); }
            else if (i.Type is "select" or "number" or "slider" || i.Id == "mode") { if (v.Length <= 24) parts.Add(v); }
        }
        return string.Join(" · ", parts);
    }
}
