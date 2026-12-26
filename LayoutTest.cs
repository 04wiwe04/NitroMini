using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
namespace NitroMini;

public partial class MainWindow
{
    [STAThread]
    public static void Main()
    {
        var app = new App(); app.InitializeComponent();
        var w = new MainWindow();
        w.Model.Text = "Nitro AN16-41";
        w.live = new(new(95, 45, 55, 75), 2450, 3105, 1, true, new(85, 0xF4C066, true), new(85, 65, 87, 87));
        w.hardwareRead = true;
        w.UpdateReadings(); w.SeedInputs(SettingsProfile.Empty with { Temperature = 95, Gpu = 2450 }); w.Settings.IsEnabled = true;
        void Draw(int width, int height, string name)
        {
            var grid = (Grid)w.Content;
            grid.Background = w.Background;

            grid.Width = width - 32; grid.Height = height - 8; grid.Measure(new Size(width, height)); grid.Arrange(new Rect(0, 0, width, height)); grid.UpdateLayout();
            Console.WriteLine(name + " " + w.Settings.ActualHeight + " " + ((ScrollViewer)w.Settings.Parent).ViewportHeight);
            var render = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            var frame = new DrawingVisual(); using (var dc = frame.RenderOpen()) { dc.DrawRectangle(w.Background, null, new Rect(0, 0, width, height)); dc.DrawRectangle(new VisualBrush { AutoLayoutContent = false, Visual = grid }, null, new Rect(16, 0, grid.ActualWidth, grid.ActualHeight)); }
            render.Render(frame); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(render));
            using var output = File.Create(name + ".png"); png.Save(output);
        }
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            Console.WriteLine("OK " + name);
        }
        Draw(592, 668, "ru");
        Check(w.GpuNow.Text == "2450 МГц" && w.Gpu.Text == "2450" && w.TemperatureNow.Text == "95 °C", "Russian units and live values");
        Check(w.Gpu.ToolTip!.ToString()!.Contains("3105"), "GPU range tooltip");
        Check(w.ChangeTemperature.IsChecked == true && w.ChangeGpu.IsChecked == true, "profile inputs restored");
        Check(((ScrollViewer)w.Settings.Parent).ScrollableHeight == 0, "default window fits");
        Check(ReadLimit(w.ChangeTemperature, w.Temperature, "APU", 50, 100) == 95, "temperature validation");
        w.Temperature.Text = "120";
        bool rejected = false;
        try { ReadLimit(w.ChangeTemperature, w.Temperature, "APU", 50, 100); } catch (FormatException) { rejected = true; }
        Check(rejected, "out-of-range temperature rejected");
        w.Temperature.Text = "95";
        w.EnglishFlag.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Draw(526, 432, "small");
        Check(((ScrollViewer)w.Settings.Parent).ScrollableHeight > 0, "compact layout scrolls");
        Check(w.GpuNow.Text == "2450 MHz" && w.Gpu.Text == "2450" && w.Fan.SelectedIndex == 0, "English keeps input and fan selection");
        Draw(592, 668, "en");
        w.RussianFlag.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        w.live = default; w.UpdateReadings(); Draw(526, 432, "missing");
        Check(!w.ChangeGpuTemperature.IsEnabled && w.GpuNow.Text == "Нет данных", "missing sensor handling");
        Check(w.queuedChanges == 0 && !w.keyboardTimer.IsEnabled, "no hardware writes queued");
    }
}


