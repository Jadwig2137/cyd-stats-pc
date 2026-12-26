using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using CydStats.Plugins;
using static CydStats.PluginPipe;

namespace CydStats;

public sealed record PluginPage(string Id, string Title, JsonElement Rows)
{
    public JsonElement Wire(int position, int count) =>
        JsonSerializer.SerializeToElement(new { id = Id, title = Title, position, count, rows = Rows }, PluginDisplay.Json);
}

// Plugin, Key and Since together identify one occurrence. Since is its first activation in UTC Unix ms.
public sealed record PluginAlert(string Plugin, string Key, string Level, string Title, string Detail, bool Wake, long Since)
{
    public JsonElement Wire(string id, int slot) =>
        JsonSerializer.SerializeToElement(new { id, slot, level = Level, title = Title, detail = Detail, wake = Wake },
            PluginDisplay.Json);
}

internal sealed record PluginDisplay(PluginPage? Page = null, PluginAlert? Alert = null)
{
    // Size limits count plain UTF-8, not \u escapes.
    internal static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public PluginDisplay Apply(PluginManifest manifest, PluginOutput update, long now)
    {
        var page = update.Page.ValueKind switch
        {
            JsonValueKind.Undefined => Page,
            JsonValueKind.Null => null,
            _ => ReadPage(manifest.Id, update.Page)
        };
        var alert = update.Alert.ValueKind switch
        {
            JsonValueKind.Undefined => Alert,
            JsonValueKind.Null => null,
            _ => ReadAlert(manifest, update.Alert, now)
        };
        return new(page, alert);
    }

    static string Visible(JsonElement value, int max, bool empty = false)
    {
        // Cleaning can shorten text, for example typographic quotes, so the limit applies afterwards.
        string text = Media.Text(Text(value, 3072, empty));
        Require((empty || text.Length > 0) && Encoding.UTF8.GetByteCount(text) <= max);
        return text;
    }

    PluginPage ReadPage(string id, JsonElement page)
    {
        Fields(page, "title", "rows");
        var rows = page.GetProperty("rows");
        Require(rows.GetArrayLength() is >= 1 and <= 8);
        var cleaned = new JsonArray();
        int height = 0;
        foreach (var row in rows.EnumerateArray())
        {
            var result = new JsonObject();
            height += ReadRow(row, result);
            Require(height <= 152);
            cleaned.Add(result);
        }
        var value = new PluginPage(id, Visible(page.GetProperty("title"), 48), JsonSerializer.SerializeToElement(cleaned, Json));
        Require(Encoding.UTF8.GetByteCount(value.Wire(16, 16).GetRawText()) <= 3072);
        // Keep the same object while nothing changes, so an unchanged page is not sent again.
        return Page != null && Page.Title == value.Title && JsonElement.DeepEquals(Page.Rows, value.Rows) ? Page : value;
    }

    static int ReadRow(JsonElement row, JsonObject result)
    {
        string type = Text(row.GetProperty("type"), 24);
        result["type"] = type;
        if (row.TryGetProperty("color", out var color))
        {
            Require(color.GetString() is "primary" or "good" or "warning" or "danger" or "muted");
            result["color"] = color.GetString();
        }
        if (row.TryGetProperty("icon", out var icon))
        {
            Require(type != "divider" && icon.GetString() is "cpu" or "gpu" or "memory" or "agent" or
                "check" or "warning" or "clock" or "music");
            result["icon"] = icon.GetString();
        }
        int height;
        switch (type)
        {
            case "divider":
                height = 8;
                break;
            case "text":
                result["text"] = Visible(row.GetProperty("text"), 96);
                height = 20;
                break;
            case "number" or "pair" or "progress":
                result["label"] = Visible(row.GetProperty("label"), 40);
                var value = row.GetProperty("value");
                if (type == "progress") result["value"] = Percent(value);
                else result["value"] = Visible(value, type == "number" ? 20 : 56);
                height = type switch { "progress" => 28, "number" => 36, _ => 20 };
                break;
            case "chart":
                var values = row.GetProperty("values");
                Require(values.GetArrayLength() is >= 2 and <= 24);
                var samples = new JsonArray();
                foreach (var sample in values.EnumerateArray()) samples.Add(Percent(sample));
                result["values"] = samples;
                height = 40;
                break;
            default: throw new InvalidDataException();
        }
        Require(row.GetPropertyCount() == result.Count);
        return height;
    }

    static int Percent(JsonElement value)
    {
        int n = value.GetInt32();
        Require(n is >= 0 and <= 100);
        return n;
    }

    PluginAlert ReadAlert(PluginManifest manifest, JsonElement value, long now)
    {
        string key = Text(value.GetProperty("key"), 31);
        Require(Regex.IsMatch(key, @"\A[a-z0-9][a-z0-9_-]{0,30}\z"));
        string level = Text(value.GetProperty("level"), 9);
        Require(level is "needs_you" or "slow" or "finished");
        string title = Visible(value.GetProperty("title"), 48);
        bool hasDetail = value.TryGetProperty("detail", out var detail);
        bool hasWake = value.TryGetProperty("wake", out var wake);
        Require(value.GetPropertyCount() == 3 + (hasDetail ? 1 : 0) + (hasWake ? 1 : 0));
        bool mayWake = hasWake && wake.GetBoolean() && level != "finished" &&
            (manifest.IsBuiltIn || manifest.Permissions.Wake);
        var alert = new PluginAlert(manifest.Id, key, level, title, hasDetail ? Visible(detail, 96, true) : "",
            mayWake, Alert?.Key == key ? Alert.Since : now);
        Require(Encoding.UTF8.GetByteCount(alert.Wire(new string('0', 32), 79).GetRawText()) <= 768);
        return alert;
    }
}
