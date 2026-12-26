using System.Text.RegularExpressions;

namespace CydStats;

internal sealed class PluginPipe(Stream input, Stream output)
{
    const int MaxBytes = 524288;
    readonly byte[] buffer = new byte[MaxBytes + 1];

    public static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException();
    }

    public static JsonElement Parse(ReadOnlySpan<byte> bytes)
    {
        Require(bytes.Length is > 0 and <= MaxBytes && !bytes.Contains((byte)'\r'));
        var message = JsonElement.Parse(bytes, new() { AllowDuplicateProperties = false, MaxDepth = 10 });
        Require(message.ValueKind == JsonValueKind.Object);
        return message;
    }

    public JsonElement Read()
    {
        int buffered = 0;
        while (true)
        {
            int count = input.Read(buffer.AsSpan(buffered));
            if (count == 0) throw new EndOfStreamException();
            int end = Array.IndexOf(buffer, (byte)'\n', buffered, count);
            buffered += count;
            if (end >= 0)
            {
                // Every message requires a reply before the next one.
                Require(end == buffered - 1);
                return Parse(buffer.AsSpan(0, end));
            }
            Require(buffered <= MaxBytes);
        }
    }

    public void Send(object message)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
        Parse(bytes);
        output.Write(bytes);
        output.WriteByte((byte)'\n');
        output.Flush();
    }

    public static void Fields(JsonElement message, params string[] keys)
    {
        Require(message.GetPropertyCount() == keys.Length && keys.All(key => message.TryGetProperty(key, out _)));
    }

    public static string Text(JsonElement element, int max, bool empty = false)
    {
        string value = element.GetString() ?? throw new InvalidDataException();
        Require((empty || value.Length > 0) && Encoding.UTF8.GetByteCount(value) <= max &&
            !value.Any(c => c < 32 || c == 127));
        return value;
    }

    static void CheckKey(string key) => Require(key is not ("constructor" or "prototype") &&
        Regex.IsMatch(key, @"\A[a-z][a-z0-9_]{0,31}\z"));

    public static void CheckScript(string source, JsonElement settings)
    {
        Require(Encoding.UTF8.GetByteCount(source) is > 0 and <= 50000 && settings.GetPropertyCount() <= 16);
        foreach (var field in settings.EnumerateObject())
        {
            CheckKey(field.Name);
            switch (field.Value.ValueKind)
            {
                case JsonValueKind.String: Text(field.Value, 256, true); break;
                case JsonValueKind.Number: Require(field.Value.GetInt32() is >= -1000000 and <= 1000000); break;
                default: Require(field.Value.ValueKind is JsonValueKind.True or JsonValueKind.False); break;
            }
        }
    }

    public static string CheckCall(JsonElement call)
    {
        Fields(call, "op", "method", "args");
        Require(call.GetProperty("op").ValueEquals("call"));
        var method = Text(call.GetProperty("method"), 16);
        var args = call.GetProperty("args");
        int count = args.GetArrayLength();
        switch (method)
        {
            case "agents" or "readings" or "programs" or "track":
                Require(count == 0);
                break;
            case "storage.get" or "storage.set":
                Require(count == (method == "storage.get" ? 1 : 2));
                CheckKey(Text(args[0], 32));
                if (count == 2 && args[1].ValueKind != JsonValueKind.Null) Text(args[1], 1024, true);
                break;
            case "fetch":
                Require(count is 1 or 2);
                Text(args[0], 2048);
                if (count == 2) CheckKey(Text(args[1], 32));
                break;
            default: throw new InvalidDataException();
        }
        return method;
    }
}
