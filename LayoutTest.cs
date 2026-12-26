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
        w.Model.Text = "Acer Nitro";
        w.live = new(new(95, 45, 55, 75), 2450, 2700, 1, true, new(85, 0xF4C066, true), new(85, 65, 87, 87), FanProfiles.Balanced | FanProfiles.Turbo);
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
        Check(Hardware.MatchesLaptop("Acer", "Nitro AN515-00") &&
            Hardware.MatchesLaptop("ACER", "Nitro V ANV15-00") &&
            Hardware.MatchesLaptop("Acer", "Nitro Lite NL16-00"), "Nitro laptop product families");
        Check(!Hardware.MatchesLaptop("Acer", "Nitro N50-000") &&
            !Hardware.MatchesLaptop("Other", "Nitro AN515-00") &&
            !Hardware.MatchesLaptop("Acer", "Aspire") && !Hardware.MatchesLaptop(null, ""), "reject desktop, other vendor and unknown model");
        Check(Hardware.PhoenixSignature("AuthenticAMD", 0x00A70F40) &&
            !Hardware.PhoenixSignature("AuthenticAMD", 0x00A70F80) &&
            !Hardware.PhoenixSignature("GenuineIntel", 0x00A70F40), "APU protocol guard");
        Check(Nvidia.SameMobileGpu("NVIDIA GeForce Test", "GeForce Test", true) &&
            !Nvidia.SameMobileGpu("Test", "Other", true) && !Nvidia.SameMobileGpu("Test", "Test", false),
            "require matching mobile GPU identity");
        Check(AcerWmi.DecodeProfiles(0x22, false) == FanProfiles.Balanced &&
            AcerWmi.DecodeProfiles(0x20, true) == FanProfiles.Turbo &&
            AcerWmi.DecodeProfiles(0x04, true) == FanProfiles.None, "fan profiles depend on firmware and power");
        var all = new SettingsProfile(90, 40, 45, 50, 1800, 5, true, 0xAA00CC, 90, 80);
        Check(default(LiveSettings).Supported(all).IsEmpty &&
            !SettingsMonitor.NeedsWrite(90, null, 0, true), "missing capabilities block saved and manual overrides");
        Check(w.live.Supported(all) == all, "compatible profile preserved");
        Check(w.live.Supported(all with { Gpu = 3000, GpuTemperature = 95 }) is { Gpu: null, GpuTemperature: null },
            "driver bounds override saved targets");
        Check(w.live.Supported(all with { Gpu = 0, GpuTemperature = 0 }) is { Gpu: 0, GpuTemperature: 0 },
            "supported resets preserved");
        Draw(592, 668, "ru");
        Check(w.GpuNow.Text == "2450 МГц" && w.Gpu.Text == "2450" && w.TemperatureNow.Text == "95 °C", "Russian units and live values");
        Check(w.Gpu.ToolTip!.ToString()!.Contains("2700"), "GPU range tooltip");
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
        w.live = w.live with { Apu = default, Gpu = null, GpuMaximum = null, Profiles = FanProfiles.Balanced };
        w.UpdateReadings();
        Check(!w.ChangeTemperature.IsEnabled && !w.Gpu.IsEnabled && w.GpuTemperature.IsEnabled &&
            w.Battery.IsEnabled && w.Fan.IsEnabled && w.Balanced.IsEnabled && !w.Turbo.IsEnabled &&
            w.KeyboardControls.IsEnabled, "partial support keeps independent controls available");
        Check(w.live.Supported(all) is { HasApuLimits: false, Gpu: null, GpuTemperature: 80, Battery: true, Fan: null },
            "background monitoring only keeps supported overrides");
        w.live = default; w.UpdateReadings(); Draw(526, 432, "missing");
        Check(!w.ChangeGpuTemperature.IsEnabled && w.GpuNow.Text == "Нет данных", "missing sensor handling");
        Check(!w.KeyboardControls.IsEnabled && !w.ChangeKeyboard.IsEnabled && !w.Fan.IsEnabled && !w.Battery.IsEnabled &&
            w.limitFields.All(pair => !pair.Key.IsEnabled && !pair.Value.IsEnabled), "all unavailable controls disabled");
        Check(w.queuedChanges == 0 && !w.keyboardTimer.IsEnabled, "no hardware writes queued");
    }
}


