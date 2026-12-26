param(
    [string]$Dotnet = "$env:LOCALAPPDATA/CydStatsDev/dotnet/dotnet.exe",
    [string]$ArtifactsPath = "$env:LOCALAPPDATA/Temp/opencode/claude-hooks"
)

$ErrorActionPreference = 'Stop'
$directory = Join-Path $ArtifactsPath ("hook-tests-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $directory -Force | Out-Null
try {
    Copy-Item (Join-Path $PSScriptRoot 'ClaudeHooks.cs'), (Join-Path $PSScriptRoot 'LinkedPath.cs') $directory
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="ClaudeHooks.cs;LinkedPath.cs;Program.cs" />
  </ItemGroup>
</Project>
'@ | Set-Content (Join-Path $directory 'ClaudeHooksTests.csproj') -Encoding UTF8
    @'
using System.Text;
using System.Text.Json.Nodes;
using CydStats;

const string address = "http://127.0.0.1:8766/agent";
var token = new string('a', 64);
var events = new[]
{
    "PermissionRequest", "Notification", "UserPromptSubmit", "Stop", "StopFailure",
    "PostToolUse", "PostToolUseFailure", "Interrupt", "SessionEnd"
};
var path = Path.Combine(args[0], "settings.json");
var initial = """
    {"env":{"TEST_SETTING":"keep"},"hooks":{
        "Stop":[{"hooks":[{"type":"http","url":"http://127.0.0.1:8766/agent","timeout":8,
            "headers":{"X_Example-Token":"Bearer ${TEST_TOKEN}","Example":"first\tsecond"},
            "allowedEnvVars":["TEST_TOKEN"]}]}],
        "PostToolUse":[{"matcher":"Bash","hooks":[{"type":"command","command":"example"}]}],
        "SessionStart":[{"hooks":[{"type":"command","command":"example","args":[""]},
            {"type":"mcp_tool","server":"example","tool":"test","input":{"key":9}}]}],
        "PreToolUse":[{"hooks":[{"type":"prompt","prompt":"example","continueOnBlock":false},
            {"type":"agent","prompt":"example"}]}]}}
    """;
File.WriteAllText(path, initial, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
var before = File.ReadAllBytes(path);
var first = ClaudeHooks.PreviewConnect(path, address, token, events.Append("Stop"));
Check(first.HasChanges && first.Summary.Contains(address) && first.Summary.Contains("PermissionRequest") &&
    !first.Summary.Contains(token), "preview describes the edit without displaying the token");
Check(before.SequenceEqual(File.ReadAllBytes(path)) && !Directory.GetFiles(args[0], "*.bak").Any(),
    "preview does not write");

var firstBackup = first.Apply()!;
Check(before.SequenceEqual(File.ReadAllBytes(firstBackup)), "connect backs up exact bytes, including BOM");
var settings = Load();
var original = JsonNode.Parse(initial)!;
Check(JsonNode.DeepEquals(original["env"], settings["env"]) &&
    JsonNode.DeepEquals(original["hooks"]!["SessionStart"], settings["hooks"]!["SessionStart"]) &&
    JsonNode.DeepEquals(original["hooks"]!["PreToolUse"], settings["hooks"]!["PreToolUse"]),
    "unrelated settings and events are preserved");
foreach (var name in events)
{
    var groups = settings["hooks"]![name]!.AsArray();
    var hook = groups.Last()!["hooks"]![0]!;
    Check(hook["type"]!.GetValue<string>() == "http" && hook["url"]!.GetValue<string>() == address &&
        hook["headers"]!["Authorization"]!.GetValue<string>() == $"Bearer {token}" &&
        hook["timeout"]!.GetValue<int>() == 2 && hook["onFailure"]!.GetValue<string>() == "continue" &&
        groups.Last()!["matcher"]?.GetValue<string>() == (name == "Notification"
            ? "permission_prompt|elicitation_dialog|elicitation_url_dialog|agent_needs_input" : null), $"valid fail-open HTTP hook for {name}");
}
Check(!ClaudeHooks.PreviewConnect(path, address, token, events).HasChanges, "connect is idempotent");

ChangeMarkerCase();
var reconnect = ClaudeHooks.PreviewConnect(path, address, token, ["Stop"]);
reconnect.Apply();
Check(Load()["hooks"]!["Stop"]!.AsArray().Count == 2, "reconnect does not duplicate a case-edited hook");

var freshToken = new string('b', 64);
var rotate = ClaudeHooks.PreviewConnect(path, address, freshToken, events);
Check(rotate.Apply() != firstBackup && File.Exists(firstBackup), "rotation keeps the earlier backup");
settings = Load();
var stop = settings["hooks"]!["Stop"]!.AsArray();
Check(stop.Count == 2 && stop[1]!["hooks"]![0]!["headers"]!["Authorization"]!.GetValue<string>()
    == $"Bearer {freshToken}", "new token replaces the owned hook only");
ChangeMarkerCase();
settings = Load();
stop = settings["hooks"]!["Stop"]!.AsArray();
var stale = ClaudeHooks.PreviewDisconnect(path, events);
stop[1]!["hooks"]!.AsArray().Add(JsonNode.Parse("""{"type":"command","command":"example new"}"""));
settings["keep"] = true;
File.WriteAllText(path, settings.ToJsonString());
before = File.ReadAllBytes(path);
Reject<IOException>(() => stale.Apply());
Check(before.SequenceEqual(File.ReadAllBytes(path)) && !Directory.GetFiles(args[0], "*.tmp").Any(),
    "stale preview cannot overwrite later edits or leave temporary files");

var disconnect = ClaudeHooks.PreviewDisconnect(path, events);
var disconnectBackup = disconnect.Apply()!;
settings = Load();
stop = settings["hooks"]!["Stop"]!.AsArray();
Check(before.SequenceEqual(File.ReadAllBytes(disconnectBackup)) && settings["keep"]!.GetValue<bool>() &&
    stop.Count == 2 && JsonNode.DeepEquals(stop[0], original["hooks"]!["Stop"]![0]) &&
    stop[1]!["hooks"]!.AsArray().Count == 1 && stop[1]!["hooks"]![0]!["command"]!.GetValue<string>() == "example new" &&
    JsonNode.DeepEquals(settings["hooks"]!["PostToolUse"], original["hooks"]!["PostToolUse"]),
    "disconnect backs up and preserves unrelated hooks, even in a mixed group");
Check(ClaudeHooks.PreviewDisconnect(path, events).Apply() is null, "disconnect is idempotent");

var recovery = ClaudeHooks.PreviewConnect(path, address, token, events);
before = File.ReadAllBytes(path);
if (OperatingSystem.IsWindows())
{
    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        Reject<IOException>(() => recovery.Apply());
    Check(before.SequenceEqual(File.ReadAllBytes(path)) && !Directory.GetFiles(args[0], "*.tmp").Any(),
        "an OS-denied replacement keeps the original and cleans staging");
}
var abandoned = path + $".cydstats-{Guid.NewGuid():N}.tmp";
var unrelated = path + ".cydstats-unrelated.tmp";
var otherSettings = Path.Combine(args[0], $"other.json.cydstats-{Guid.NewGuid():N}.tmp");
File.WriteAllText(abandoned, token);
File.WriteAllText(unrelated, "keep");
File.WriteAllText(otherSettings, "keep");
var recovered = recovery.Apply()!;
Check(before.SequenceEqual(File.ReadAllBytes(recovered)) && !File.Exists(abandoned) &&
    File.ReadAllText(unrelated) == "keep" && File.ReadAllText(otherSettings) == "keep",
    "retry removes interrupted staging for this file and backs up the original");

var odd = JsonNode.Parse("""
    {"before":true,"hooks":{
        "Stop":[
            {"matcher":{"future":"selector"},"hooks":[
                {"type":"future","option":{"z":1,"a":2}}, {},
                {"type":"prompt","prompt":"","continueOnBlock":"false"},
                {"type":"agent","prompt":""},
                {"type":"http","headers":{"Bad Header":"first\nsecond"},"allowedEnvVars":[""]},
                {"type":"command","command":"example","shell":"future-shell"}
            ],"extra":null},
            {"hooks":[],"after":["keep",7]}
        ],
        "Notification":null,"FutureEvent":{"opaque":[null,0]}},
        "after":{"z":1,"a":2}}
    """)!.AsObject();
File.WriteAllText(path, odd.ToJsonString());
before = File.ReadAllBytes(path);
var oddConnect = ClaudeHooks.PreviewConnect(path, address, token, ["Stop"]).Apply()!;
Check(before.SequenceEqual(File.ReadAllBytes(oddConnect)), "connect backs up opaque hook data");
var connected = Load();
var groupsWithOwned = connected["hooks"]!["Stop"]!.AsArray();
var owned = groupsWithOwned[2]!["hooks"]![0]!.DeepClone();
groupsWithOwned.RemoveAt(2);
Check(connected.ToJsonString() == odd.ToJsonString(), "connect preserves opaque data and its order");
groupsWithOwned[0]!["hooks"]!.AsArray().Insert(1, owned);
File.WriteAllText(path, connected.ToJsonString());
before = File.ReadAllBytes(path);
var oddDisconnect = ClaudeHooks.PreviewDisconnect(path, ["Stop"]).Apply()!;
Check(before.SequenceEqual(File.ReadAllBytes(oddDisconnect)) && Load().ToJsonString() == odd.ToJsonString(),
    "disconnect removes only the owned hook from an opaque group and preserves order");

var backups = Directory.GetFiles(args[0], "*.bak").Length;
foreach (var malformed in new[]
{
    "", "{", "[]", """{"hooks":null}""", """{"hooks":[]}""",
    """{"hooks":{"Stop":null}}""", """{"hooks":{"Stop":{}}}""",
    """{"hooks":{"Stop":[null]}}""", """{"hooks":{"Stop":[{}]}}""",
    """{"hooks":{"Stop":[{"hooks":{}}]}}""", """{"hooks":{"Stop":[{"hooks":[0]}]}}""",
    """{"env":{"DUP":"a","DUP":"b"}}""", """{"hooks":{"FutureEvent":{"DUP":1,"DUP":2}}}"""
})
{
    RejectMalformed(Encoding.UTF8.GetBytes(malformed));
}
RejectMalformed([.. "{\"env\":{\"VALUE\":\""u8, 0xff, .. "\"}}"u8]);

void RejectMalformed(byte[] malformed)
{
    File.WriteAllBytes(path, malformed);
    Reject<InvalidDataException>(() => ClaudeHooks.PreviewConnect(path, address, token, events));
    Reject<InvalidDataException>(() => ClaudeHooks.PreviewDisconnect(path, events));
    Check(File.ReadAllBytes(path).SequenceEqual(malformed) && Directory.GetFiles(args[0], "*.bak").Length == backups,
        "malformed settings are untouched");
}

path = Path.Combine(args[0], "new", "settings.json");
Reject<ArgumentException>(() => ClaudeHooks.PreviewConnect(path, "http://example.test/agent", token, events));
Reject<ArgumentException>(() => ClaudeHooks.PreviewConnect(path, address + "?token=bad", token, events));
Reject<ArgumentException>(() => ClaudeHooks.PreviewConnect(path, address, "short", events));
Reject<ArgumentException>(() => ClaudeHooks.PreviewConnect(path, address, token, ["SessionStart"]));
first = ClaudeHooks.PreviewConnect(path, address, token, events);
Check(!Directory.Exists(Path.GetDirectoryName(path)), "preview does not create missing settings directory");
Check(File.ReadAllText(first.Apply()!).Trim() == "{}" && Load()["hooks"]!["Stop"] is not null,
    "connect creates new settings and leaves a backup with default settings");
Console.WriteLine("Claude Code hook behavior checks passed.");

JsonObject Load() => JsonNode.Parse(File.ReadAllText(path))!.AsObject();
void ChangeMarkerCase()
{
    var config = Load();
    var headers = config["hooks"]!["Stop"]![1]!["hooks"]![0]!["headers"]!.AsObject();
    var marker = headers["X-CYD-Stats-Hook"]!.GetValue<string>();
    headers.Remove("X-CYD-Stats-Hook");
    headers["x-cyd-stats-hook"] = marker;
    File.WriteAllText(path, config.ToJsonString());
}
static void Check(bool success, string scenario)
{
    if (!success) throw new Exception(scenario);
}
static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}
'@ | Set-Content (Join-Path $directory 'Program.cs') -Encoding UTF8

    & $Dotnet run --project (Join-Path $directory 'ClaudeHooksTests.csproj') --artifacts-path $ArtifactsPath -- $directory
    if ($LASTEXITCODE -ne 0) { throw "Claude Code hook tests failed with exit code $LASTEXITCODE." }
} finally {
    Remove-Item -LiteralPath $directory -Recurse -Force
}
