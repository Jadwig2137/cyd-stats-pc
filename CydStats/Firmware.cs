using System.Diagnostics;

namespace CydStats;

public static class Firmware
{
    static string Literal(string value)
    {
        if (value == null || value.Contains('\0')) throw new InvalidDataException("Invalid firmware string.");
        var literal = new StringBuilder("\"");
        foreach (byte b in Encoding.UTF8.GetBytes(value))
        {
            if (b is >= 32 and < 127 && b != '"' && b != '\\' && b != '?') literal.Append((char)b);
            else literal.Append('\\').Append(Convert.ToString(b, 8).PadLeft(3, '0'));
        }
        return literal.Append('"').ToString();
    }

    public static string Header(Settings s)
    {
        s.Validate();
        return $$"""
            #pragma once
            const char *ssid = {{Literal(s.Wifi.Ssid)}};
            const char *password = {{Literal(s.Wifi.Password)}};
            const char *ntpServer = {{Literal(s.Time.NtpServer)}};
            #define CYD_TIMEZONE_RULE {{Literal(s.Time.Timezone)}}
            const long gmtOffset_sec = {{s.Time.GmtOffsetSec}};
            const int daylightOffset_sec = {{s.Time.DaylightOffsetSec}};
            const int telemetryProtocolVersion = 2;
            const uint32_t telemetryStaleAfterMs = {{s.Protocol.StaleAfterMs}};
            const char *telemetryToken = {{Literal(s.Security.TelemetryToken)}};
            const char *mediaControlToken = {{Literal(s.Security.MediaControlToken)}};
            #define CYD_DEFAULT_TRANSPORT_MODE {{Literal(s.Connection.Mode)}}
            """;
    }

    public static string Stage(Settings s, string repo, string target)
    {
        var header = Header(s);
        var src = Directory.CreateDirectory(Path.Combine(target, "src")).FullName;
        foreach (var name in new[] { "main.ino", "display.h", "canvas.h", "critical_level.h", "font.h", "look_big_type.h", "look_gauges.h", "look_levels.h", "looks.h", "motion.h", "render_scheduler.h", "tile_painter.h", "ui_state.h", "touch_gate.h", "alert_banner.h", "lyrics_window.h", "playback_clock.h", "plugin_page.h", "plugin_http.h", "spectrum_bars.h", "music_follow.h", "music_stage.h", "lyric_pictures.h", "lyric_http.h", "text_fit.h", "ui_fonts.h" })
            File.Copy(Path.Combine(repo, "src", name), Path.Combine(src, name), true);
        File.Copy(Path.Combine(repo, "platformio.ini"), Path.Combine(target, "platformio.ini"), true);
        Directory.CreateDirectory(Path.Combine(target, "tools"));
        File.Copy(Path.Combine(repo, "tools", "trim_ir_library.py"), Path.Combine(target, "tools", "trim_ir_library.py"), true);
        var config = Path.Combine(src, "config.local.h");
        File.WriteAllText(config, header);
        return config;
    }

    public static async Task Run(Settings s, string repo, string action, Action<string> log, CancellationToken ct)
    {
        if (action is not ("build" or "usb" or "ota")) throw new ArgumentException("Unknown build action");
        if (action != "build")
        {
            if (s.Security.TelemetryToken.Length < 16 || s.Security.MediaControlToken.Length < 16 ||
                s.Security.TelemetryToken == s.Security.MediaControlToken)
                throw new InvalidDataException("Flashing needs two distinct tokens of at least 16 characters.");
            if (s.Connection.Mode != "usb_only" && (string.IsNullOrWhiteSpace(s.Wifi.Ssid) || string.IsNullOrEmpty(s.Wifi.Password)))
                throw new InvalidDataException("Enter Wi-Fi credentials before flashing this connection mode.");
        }
        if (action == "usb" && s.Connection.SerialPort == "auto")
            throw new InvalidDataException("Select the target COM port before flashing.");
        var target = Path.Combine(Store.Folder, "firmware");
        var python = Path.Combine(repo, ".venv", "Scripts", "platformio.exe");
        if (!File.Exists(python))
            python = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CydStatsDev", "platformio", "Scripts", "platformio.exe");
        var start = new ProcessStartInfo(File.Exists(python) ? python : "platformio.exe")
        {
            WorkingDirectory = target, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        // Keep the toolchain path short. Long absolute include paths can exceed
        // the Windows command line limit when GCC starts its C++ frontend.
        start.Environment["PLATFORMIO_CORE_DIR"] = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".pio-cyd3");
        foreach (var arg in new[] { "run", "-e", action == "ota" ? "cyd-2432s028-ota" : "cyd-2432s028" })
            start.ArgumentList.Add(arg);
        if (action != "build")
            foreach (var arg in new[] { "-t", "upload", "--upload-port", action == "ota" ? s.Esp32.Ip : s.Connection.SerialPort })
                start.ArgumentList.Add(arg);
        if (action == "ota") start.Environment["PLATFORMIO_UPLOAD_FLAGS"] = "--auth=" + s.Security.TelemetryToken;
        var config = Stage(s, repo, target);
        try
        {
            using var process = new Process { StartInfo = start };
            void Output(object sender, DataReceivedEventArgs e)
            {
                if (e.Data is not { } line) return;
                foreach (var secret in new[] { s.Wifi.Password, s.Security.TelemetryToken, s.Security.MediaControlToken })
                    if (!string.IsNullOrEmpty(secret)) line = line.Replace(secret, "***");
                log(line);
            }
            process.OutputDataReceived += Output;
            process.ErrorDataReceived += Output;
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            using var registration = ct.Register(() => { if (!process.HasExited) process.Kill(true); });
            await process.WaitForExitAsync();
            ct.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new IOException("PlatformIO failed. Check the activity log.");
            log("Firmware ready in " + Path.Combine(target, ".pio", "build"));
        }
        finally { File.Delete(config); }
    }
}
