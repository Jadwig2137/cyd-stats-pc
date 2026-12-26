using System.Globalization;
using CydStats.Plugins;

namespace CydStats;

// A question with a yes and a cancel button. Warnings stay in view while the sections scroll.
internal sealed record PluginPrompt(string Title, string Yes, IReadOnlyList<PluginPromptSection> Sections,
    IReadOnlyList<string> Warnings);
internal sealed record PluginPromptSection(string Heading, IReadOnlyList<string> Lines);

// What the app says about a plugin, in plain words.
internal static class PluginText
{
    // Invisible and direction characters could make a name read as something else.
    static string Plain(string text)
    {
        var visible = text.Where(c => char.GetUnicodeCategory(c) is not (UnicodeCategory.Format or UnicodeCategory.Control
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator));
        return string.Concat(visible).Trim();
    }
    public static string Name(PluginManifest manifest) => Plain(manifest.Name) is { Length: > 0 } name ? name : manifest.Id;
    public static string Label(PluginSettingField field) => Plain(field.Label) is { Length: > 0 } label ? label : field.Key;
    static string Author(PluginManifest manifest) => Plain(manifest.Author) is { Length: > 0 } author ? author : "unknown";

    public static string Origin(PluginManifest manifest) => manifest.IsBuiltIn
        ? $"Included with CYD Stats   /   version {manifest.Version}"
        : $"By {Author(manifest)}   /   version {manifest.Version}";

    public static string State(PluginState state) => state switch
    {
        PluginState.Running => "On",
        PluginState.Off => "Off",
        PluginState.Retrying => "Paused after an error",
        PluginState.Failed => "Turned off after errors",
        _ => "Damaged"
    };

    // A built-in one cannot be removed, but the app replaces its damaged files when it starts.
    public static string Error(PluginStatus plugin) => plugin.State == PluginState.Broken && plugin.Manifest.IsBuiltIn
        ? "The files of this plugin are damaged. Restart CYD Stats to repair it." : plugin.Error;

    static List<string> Data(PluginPermissions grants)
    {
        var lines = new List<string>();
        if (grants.Readings) lines.Add("PC readings: CPU, GPU and memory use, GPU temperature and your alert limits");
        if (grants.Programs) lines.Add("Running programs: their names and how much CPU, GPU and memory they use");
        if (grants.Agents) lines.Add("Coding agents: project folder names and whether an agent works, waits for you or is done");
        if (grants.Track) lines.Add("Music: title, artist, album and whether it is playing");
        return lines;
    }

    static string[] Hosts(PluginPermissions grants) => [.. grants.Hosts.Order(StringComparer.Ordinal)];

    public static IReadOnlyList<PluginPromptSection> Access(PluginManifest manifest)
    {
        var grants = manifest.Permissions;
        var data = Data(grants);
        if (data.Count == 0) data.Add("No data from this PC");
        if (manifest.Settings.Any(field => field.Type != PluginSettingType.Secret))
            data.Add("What you enter in its own settings");
        return
        [
            new("It can read", data),
            new("It can use these websites", grants.Hosts.Count == 0 ? ["None"] : Hosts(grants)),
            new("Screen", [grants.Wake || manifest.IsBuiltIn
                ? "It may wake the display during scheduled sleep"
                : "It cannot wake the display during scheduled sleep"])
        ];
    }

    static List<string> Risks(PluginManifest manifest)
    {
        var grants = manifest.Permissions;
        var warnings = new List<string>();
        bool text = manifest.Settings.Any(field => field.Type == PluginSettingType.Text);
        if (grants.Hosts.Count > 0 && (text || Data(grants).Count > 0))
            warnings.Add("This plugin can both read data and use the web. It could send everything it reads" +
                (text ? ", including what you enter in its settings," : "") + " to the websites listed here.");
        if (manifest.Settings.Any(field => field.Type == PluginSettingType.Secret))
            warnings.Add("It has a setting for a private key. Every website listed here could receive a key you save and " +
                "could reveal it, also to the plugin.");
        return warnings;
    }

    public static PluginPrompt Install(PluginInstallPlan plan)
    {
        var manifest = plan.Manifest;
        bool update = plan.CurrentVersion != null;
        var sections = new List<PluginPromptSection>
        {
            new("About", [$"Made by {Author(manifest)}. This name comes from the package and has not been checked.",
                $"Version {manifest.Version}" + (update ? $", replaces version {plan.CurrentVersion}" : ""),
                "Plugin ID " + manifest.Id])
        };
        var warnings = Risks(manifest);
        if (update)
        {
            var added = plan.AddedPermissions;
            List<string> news = [.. Data(added), .. Hosts(added).Select(host => "Website: " + host)];
            if (added.Wake) news.Add("Waking the display during scheduled sleep");
            sections.Add(news.Count == 0 ? new("New permissions", ["This update asks for nothing new"])
                : new("This update asks for more", news));
            if (added.Hosts.Count > 0)
                warnings.Add("The data this plugin has stored is deleted, because the plugin can use new websites.");
            if (added.Hosts.Count > 0 && manifest.Settings.Any(field => field.Type == PluginSettingType.Secret))
                warnings.Add("Saved keys are deleted, because the plugin can use new websites. Enter them again after the update.");
        }
        sections.AddRange(Access(manifest));
        return new((update ? "Update " : "Install ") + Name(manifest) + "?", update ? "Allow and update" : "Allow and install",
            sections, warnings);
    }

    public static PluginPrompt Remove(PluginManifest manifest) => new($"Remove {Name(manifest)}?", "Remove",
        [new("This deletes", ["The plugin and its settings", "Its saved keys and stored data"])], []);

    public static PluginPrompt Secret(PluginManifest manifest, PluginSettingField field) => new(
        $"Save {Label(field)} for {Name(manifest)}?", "Save key",
        [new("Websites that could receive this key", Hosts(manifest.Permissions))],
        ["Save it only if you trust every website listed here. The plugin decides which of them gets the key. " +
            "That website could reveal the key, also to the plugin."]);
}
