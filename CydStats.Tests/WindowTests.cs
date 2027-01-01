using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Reflection;

namespace CydStats.Tests;

[Collection("Window")] // WPF cannot load the same page on two threads at once.
public class WindowTests
{
    [Fact]
    public void SenderOfTheWindowKnowsTheLock()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var session = new SessionLock(() => true, _ => { }, _ => { });
                var window = new MainWindow(true, session: session);
                var sender = window.CreateSender(_ => { }); // Not started.
                Assert.Same(session, sender.Session);
                Assert.NotNull(sender.Plugins);
                ((IDisposable)window.FindName("Tray")).Dispose();
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        Assert.Null(error);
    }

    [Fact]
    public void SavingWithSyncedLyricsOffDeletesTheSavedLyrics()
    {
        Exception? error = null;
        var root = Directory.CreateTempSubdirectory("cyd-lyrics-").FullName;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new MainWindow(true, settingsFile: Path.Combine(root, "settings.json"));
                var store = window.CreateSender(_ => { }).LyricsStore!; // Not started.
                var track = new TrackQuery("Title", "Artist", "", 200);
                store.Write(track, new("[00:01.00]saved", null, false));
                Assert.True(Directory.Exists(Path.Combine(root, "lyrics")));
                window.Persist(new Settings { Music = { Lyrics = true } });
                Assert.NotNull(store.Read(track));
                window.Persist(new Settings { Music = { Lyrics = false } });
                Assert.False(Directory.Exists(Path.Combine(root, "lyrics")));
                ((IDisposable)window.FindName("Tray")).Dispose();
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        Directory.Delete(root, true);
        Assert.Null(error);
    }

    [Fact]
    public void RenderAllPagesAndReadDefaultsWithoutConnecting()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new MainWindow(true);
                var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var read = typeof(MainWindow).GetMethod("Read", flags)!;
                var model = (Settings)read.Invoke(window, [Array.Empty<string>()])!;
                Assert.Equal("wifi_only", model.Connection.Mode);
                Assert.Null(model.Display.TrendSeconds);
                Assert.Equal("23:00", model.Display.Sleep.Start);
                var fields = (Dictionary<string, System.Windows.Controls.Control>)typeof(MainWindow)
                    .GetField("fields", flags)!.GetValue(window)!;
                ((System.Windows.Controls.TextBox)fields["wifi.ssid"]).Text = "draft";
                ((System.Windows.Controls.ComboBox)fields["connection.serial_port"]).Text = "COM9";
                model.Display.Theme = "monochrome";
                typeof(MainWindow).GetMethod("Fill", flags)!.Invoke(window, [model, "display."]);
                var synced = (Settings)read.Invoke(window, [Array.Empty<string>()])!;
                Assert.Equal("COM9", synced.Connection.SerialPort);
                Assert.Equal("draft", synced.Wifi.Ssid);
                Assert.Equal("monochrome", synced.Display.Theme);
                Assert.Equal("Levels", ((System.Windows.Controls.ComboBox)fields["display.theme"]).SelectedItem);
                Assert.False(synced.Music.Lyrics);
                Assert.True(synced.Music.Spectrum);
                ((System.Windows.Controls.CheckBox)fields["music.lyrics"]).IsChecked = true;
                ((System.Windows.Controls.CheckBox)fields["music.spectrum"]).IsChecked = false;
                ((System.Windows.Controls.TextBox)fields["music.lyrics_offset_ms"]).Text = "-250";
                // Hebrew writes the minus sign with a direction mark, which must not reject a plain "-250".
                Thread.CurrentThread.CurrentCulture = new("he-IL");
                var music = ((Settings)read.Invoke(window, [Array.Empty<string>()])!).Music;
                Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
                Assert.All(fields.Values, f => Assert.NotEmpty(System.Windows.Automation.AutomationProperties.GetName(f)));
                Assert.True(music.Lyrics && !music.Spectrum);
                Assert.Equal(-250, music.LyricsOffsetMs);
                Assert.Equal("both", music.JapaneseLyrics);
                var script = (System.Windows.Controls.ComboBox)fields["music.japanese_lyrics"];
                Assert.Equal(["Original with romaji", "Original only", "Romaji only"], script.Items.Cast<string>());
                Assert.Equal("Original with romaji", script.SelectedItem);
                script.SelectedItem = "Original only";
                Assert.Equal("original", ((Settings)read.Invoke(window, [Array.Empty<string>()])!).Music.JapaneseLyrics);
                var clock = (System.Windows.Controls.CheckBox)fields["time.while_locked"];
                Assert.Equal("Clock while locked", System.Windows.Automation.AutomationProperties.GetName(clock));
                Assert.True(clock.IsChecked);
                clock.IsChecked = false;
                typeof(MainWindow).GetMethod("Fill", flags)!.Invoke(window, [new Settings(), "display."]); // Sync from CYD.
                Assert.False(((Settings)read.Invoke(window, [Array.Empty<string>()])!).Time.WhileLocked);
                Assert.True(((Settings)read.Invoke(window, [new[] { "display" }])!).Time.WhileLocked); // Apply to CYD.
                // The picker saves the id, shows the name and keeps an output that is not connected.
                Assert.Equal("", music.SpectrumDevice);
                var picker = (System.Windows.Controls.ComboBox)fields["music.spectrum_device"];
                var outputs = typeof(MainWindow).GetField("outputs", flags)!;
                var show = typeof(MainWindow).GetMethod("ShowOutputs", flags)!;
                outputs.SetValue(window, new SoundOutput[] { new("id-1", "Speakers"), new("id-2", "Headset", true) });
                show.Invoke(window, [picker, "id-2"]);
                Assert.Equal(["Automatic", "Speakers", "Headset  ·  playing now"], picker.Items.Cast<SoundOutput>().Select(x => x.ToString()));
                Assert.Equal("id-2", ((Settings)read.Invoke(window, [Array.Empty<string>()])!).Music.SpectrumDevice);
                outputs.SetValue(window, Array.Empty<SoundOutput>());
                show.Invoke(window, [picker, "id-2"]);
                Assert.Equal("Chosen output (not connected)", picker.SelectedItem.ToString());
                Assert.Equal("id-2", ((Settings)read.Invoke(window, [Array.Empty<string>()])!).Music.SpectrumDevice);
                var pages = (System.Windows.Controls.Grid)window.FindName("Pages");
                var root = (FrameworkElement)window.Content;
                for (int i = 0; i < pages.Children.Count; i++)
                {
                    typeof(MainWindow).GetMethod("Select", flags)!.Invoke(window, [i]);
                    root.Measure(new Size(1080, 700));
                    root.Arrange(new Rect(0,0,1080,700));
                    root.UpdateLayout();
                    Assert.True(pages.Children[i].RenderSize.Width > 500);
                    if (Environment.GetEnvironmentVariable("CYD_PREVIEW_DIR") is { } folder)
                    {
                        var bitmap = new RenderTargetBitmap(1080,700,96,96,PixelFormats.Pbgra32);
                        bitmap.Render(root);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var file = File.Create(Path.Combine(folder, $"page{i}.png"));
                        encoder.Save(file);
                    }
                }
                ((IDisposable)window.FindName("Tray")).Dispose();
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        Assert.Null(error);
    }
}
