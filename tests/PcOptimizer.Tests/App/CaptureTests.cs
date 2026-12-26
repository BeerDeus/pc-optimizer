using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PcOptimizer.Tests.App;

[Trait("Category", "Captures")]
public class CaptureTests
{
    [Fact]
    public void Fenetre_principale()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new PcOptimizer.App.MainWindow { ShowInTaskbar = false };
                window.Show();
                window.UpdateLayout();
                var content = (FrameworkElement)window.Content;
                var bitmap = new RenderTargetBitmap(1100, 720, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(content);
                var directory = Environment.GetEnvironmentVariable("PCOPT_CAPTURES") ?? Path.Combine(Path.GetTempPath(), "captures");
                Directory.CreateDirectory(directory);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(directory, "test.png"));
                encoder.Save(stream);
                window.Close();
            }
            catch (Exception e)
            {
                error = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }
}
