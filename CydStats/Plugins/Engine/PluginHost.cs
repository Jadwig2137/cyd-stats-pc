using System.Text.RegularExpressions;
using static CydStats.PluginPipe;

namespace CydStats;

internal static class PluginHost
{
    public static int Run()
    {
        try
        {
            return Serve(Console.OpenStandardInput(), Console.OpenStandardOutput());
        }
        catch { return 1; }
    }

    static int Serve(Stream input, Stream output)
    {
        var pipe = new PluginPipe(input, output);
        Dictionary<string, PluginScriptEngine> engines = [];
        while (true)
        {
            var command = pipe.Read();
            string id = Text(command.GetProperty("id"), 32);
            Require(Regex.IsMatch(id, @"\A[a-z][a-z0-9-]*\z"));
            string op = Text(command.GetProperty("op"), 6);
            string source = "";
            JsonElement settings = default;
            long now = 0;
            switch (op)
            {
                case "load":
                    Fields(command, "op", "id", "source", "settings");
                    source = command.GetProperty("source").GetString() ?? throw new InvalidDataException();
                    settings = command.GetProperty("settings");
                    CheckScript(source, settings);
                    Require(engines.Count < 16);
                    engines.Add(id, new(pipe));
                    break;
                case "tick":
                    Fields(command, "op", "id", "now");
                    now = command.GetProperty("now").GetInt64();
                    Require(now is >= 0 and <= 9007199254740991);
                    break;
                case "unload":
                    Fields(command, "op", "id");
                    engines[id].Dispose();
                    engines.Remove(id);
                    pipe.Send(new { op = "done" });
                    continue;
                default: return 1;
            }
            var engine = engines[id];
            object reply;
            try
            {
                if (op == "load")
                {
                    engine.Load(source, settings);
                    reply = new { op = "done" };
                }
                else reply = engine.Tick(now);
            }
            catch (Exception ex) when (!engine.BrokenPipe)
            {
                engine.Dispose();
                engines.Remove(id);
                var code = ex switch
                {
                    TimeoutException or RegexMatchTimeoutException or Jint.Runtime.ExecutionCanceledException
                        or Jint.Runtime.MemoryLimitExceededException or Jint.Runtime.StatementsCountOverflowException
                        or Jint.Runtime.RecursionDepthOverflowException => "limit",
                    InvalidDataException or JsonException => "invalid",
                    _ => "script"
                };
                reply = new { op = "failed", code };
            }
            pipe.Send(reply);
        }
    }
}
