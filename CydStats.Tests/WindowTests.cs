using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Reflection;

namespace CydStats.Tests;

public class WindowTests
{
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
