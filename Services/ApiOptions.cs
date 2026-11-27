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
}
