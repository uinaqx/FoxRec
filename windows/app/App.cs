using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Markup;

namespace DogSC;

internal static class L
{
    static readonly string pref = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoxRec", "language");
    static readonly Dictionary<string, string> words = new();
    public static bool English = SettingsStore.ReadPreference(pref, "") switch { "en" => true, "zh" => false, _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "zh" };
    public static void Init()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "en.strings");
        foreach (string line in SettingsStore.ReadPreference(path, "").Split('\n'))
        {
            var m = Regex.Match(line, "^\"([^\"\\\\]*)\"\\s*=\\s*\"([^\"\\\\]*)\";");
            if (m.Success) words[m.Groups[1].Value] = m.Groups[2].Value;
        }
    }
    public static string Text(string cn, string en) => English ? words.GetValueOrDefault(cn, en) : cn;
    public static void Toggle() { English = !English; SettingsStore.WritePreference(pref, English ? "en" : "zh"); }
}
internal class App : Application
{
    internal static FontFamily InterfaceFont {get; private set;} = new("Segoe UI, Microsoft YaHei UI");
    internal static string CrashLogPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoxRec", "crash.log");
    internal static void LogCrash(string source, Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CrashLogPath)!);
            File.AppendAllText(CrashLogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{source}] {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }
    [STAThread]
    static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        if (args.Length > 0 && args[0] is "--voices" or "--narrate") return AudioCreation.Worker(args);
        if (args.Length > 0 && args[0] == "--export") return ExportCommand.Run(args);
        if (args.Length > 0 && args[0] == "--inspect-frames") return FrameAudit.Run(args);
        if (args is ["--mcp"]) return LocalBridge.RunStdio();
        if (args is ["--benchmark", var project, var destination]) return Verification.Benchmark(project, destination);
        if (args is ["--follow", "zh" or "en"]) return Speech.PromptWorker(args[1]);
        if (args.Length > 0 && args[0] == "--speech") return Speech.Worker(args);
        if (args is ["--verify-html", var motionOutput]) return Verification.Motion(Path.GetFullPath(motionOutput)).GetAwaiter().GetResult();
        if (args.Length is 3 or 4 && args[0] == "--verify-workflow") return Verification.Workflow(
            Path.GetFullPath(args[1]), Path.GetFullPath(args[2]), args.Length == 4 ? Path.GetFullPath(args[3]) : null);
        if (args.Length > 0 && args[0] == "--verify") return Verification.Run(args);
        if (args.Length >= 3 && args[0] == "--snapshot")
        {
            if (args.Length == 4 && args[3] is "zh" or "en") L.English = args[3] == "en";
            return SnapshotRunner.Run(args[1], args[2]);
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash("AppDomain", e.ExceptionObject as Exception);
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) => { LogCrash("TaskScheduler", e.Exception); e.SetObserved(); };
        var app = new App { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.DispatcherUnhandledException += (_, e) =>
        {
            LogCrash("Dispatcher", e.Exception);
            if (e.Exception is OutOfMemoryException or AccessViolationException or StackOverflowException) return;
            e.Handled = true;
            if (app.MainWindow is Editor ed)
            {
                try { ed.NotifyError(e.Exception.Message); } catch { }
            }
        };
        LoadResources(app);
        if (args.Length == 3 && args[0] == "--verify-capture") return Editor.VerifyCapture(app, args[1], Path.GetFullPath(args[2]));
        if (args.Length == 3 && args[0] is "--verify-ui" or "--verify-motion-ui") return Editor.VerifyUi(app, Path.GetFullPath(args[1]), Path.GetFullPath(args[2]), args[0] == "--verify-motion-ui");
        var main = new Editor(args.FirstOrDefault(), interactive: true); app.MainWindow = main;
        main.AttachTray();
        app.Startup += (_, _) => _ = ReleaseNotice.OnStartup();
        app.Exit += (_, _) => ReleaseNotice.Cancel();
        if (args.Length == 0) { main.Record(); return app.Run(); }
        return app.Run(main);
    }
    internal static void LoadResources(Application app)
    {
        L.Init();
        string style = """
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
<Style x:Key="SourceButton" TargetType="Button"><Setter Property="Background" Value="Transparent"/><Setter Property="BorderThickness" Value="0"/><Setter Property="Padding" Value="0"/><Setter Property="Margin" Value="0"/><Setter Property="HorizontalContentAlignment" Value="Center"/><Setter Property="VerticalContentAlignment" Value="Center"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button"><Border x:Name="hit" CornerRadius="16" Background="{TemplateBinding Background}"><ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/></Border><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="hit" Property="Background" Value="#0C000000"/></Trigger><Trigger Property="IsPressed" Value="True"><Setter TargetName="hit" Property="Background" Value="#18000000"/></Trigger><Trigger Property="IsEnabled" Value="False"><Setter TargetName="hit" Property="Opacity" Value=".35"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
<Style TargetType="Window"><Setter Property="FontFamily" Value="Segoe UI, Microsoft YaHei UI"/><Setter Property="FontSize" Value="13"/><Setter Property="Background" Value="#F5F6F8"/></Style>
<Style TargetType="Button"><Setter Property="Padding" Value="11,6"/><Setter Property="Margin" Value="2"/><Setter Property="Background" Value="#F0F1F4"/><Setter Property="Foreground" Value="#242733"/><Setter Property="BorderThickness" Value="0"/><Setter Property="Cursor" Value="Hand"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button"><Border Name="b" CornerRadius="7" Background="{TemplateBinding Background}" Padding="{TemplateBinding Padding}"><ContentPresenter VerticalAlignment="Center" HorizontalAlignment="Center"/></Border><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="b" Property="Opacity" Value=".78"/></Trigger><Trigger Property="IsEnabled" Value="False"><Setter TargetName="b" Property="Opacity" Value=".45"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
<Style TargetType="CheckBox"><Setter Property="Margin" Value="0,5,0,4"/></Style>
<Style TargetType="ComboBox"><Setter Property="Padding" Value="5"/><Setter Property="Margin" Value="0,3,0,5"/></Style>
<Style x:Key="RailButton" TargetType="{x:Type RepeatButton}">
    <Setter Property="Focusable" Value="False"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></Setter.Value></Setter>
</Style>
<Style TargetType="{x:Type ScrollBar}">
  <Setter Property="Width" Value="10"/>
  <Setter Property="MinWidth" Value="10"/>
  <Setter Property="Template"><Setter.Value>
    <ControlTemplate TargetType="ScrollBar">
      <Grid Background="Transparent" Margin="1,2">
        <Track x:Name="PART_Track" Orientation="Vertical" IsDirectionReversed="True">
          <Track.DecreaseRepeatButton><RepeatButton Style="{StaticResource RailButton}" Command="ScrollBar.PageUpCommand"/></Track.DecreaseRepeatButton>
          <Track.Thumb>
            <Thumb MinHeight="16">
              <Thumb.Template><ControlTemplate TargetType="Thumb">
                <Border Name="ThumbBar" Margin="1" CornerRadius="4" Background="#607F7F7C"/>
                <ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="ThumbBar" Property="Background" Value="#B080807C"/></Trigger></ControlTemplate.Triggers>
              </ControlTemplate></Thumb.Template>
            </Thumb>
          </Track.Thumb>
          <Track.IncreaseRepeatButton><RepeatButton Style="{StaticResource RailButton}" Command="ScrollBar.PageDownCommand"/></Track.IncreaseRepeatButton>
        </Track>
      </Grid>
    </ControlTemplate>
  </Setter.Value></Setter>
  <Style.Triggers>
    <Trigger Property="Orientation" Value="Horizontal">
      <Setter Property="Height" Value="10"/><Setter Property="Width" Value="Auto"/>
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar">
        <Track x:Name="PART_Track" Orientation="Horizontal">
          <Track.DecreaseRepeatButton><RepeatButton Style="{StaticResource RailButton}" Command="ScrollBar.PageLeftCommand"/></Track.DecreaseRepeatButton>
          <Track.Thumb><Thumb MinWidth="16"/></Track.Thumb>
          <Track.IncreaseRepeatButton><RepeatButton Style="{StaticResource RailButton}" Command="ScrollBar.PageRightCommand"/></Track.IncreaseRepeatButton>
        </Track>
      </ControlTemplate></Setter.Value></Setter>
    </Trigger>
  </Style.Triggers>
</Style>
<Style x:Key="TimelineScale" TargetType="Slider">
    <Setter Property="IsMoveToPointEnabled" Value="True"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Slider">
        <Grid Height="24" Background="Transparent">
            <Border Background="#50898986" Height="3" CornerRadius="1.5"/>
            <Track x:Name="PART_Track" Orientation="Horizontal">
               <Track.DecreaseRepeatButton><RepeatButton Style="{StaticResource RailButton}" Command="Slider.DecreaseLarge"/></Track.DecreaseRepeatButton>
               <Track.Thumb><Thumb Width="13" Height="13">
                    <Thumb.Template><ControlTemplate TargetType="Thumb">
                      <Border CornerRadius="7" Background="#FDFDFC" BorderThickness="1" BorderBrush="#948A8A86"/>
                    </ControlTemplate></Thumb.Template>
               </Thumb></Track.Thumb>
               <Track.IncreaseRepeatButton><RepeatButton Style="{StaticResource RailButton}" Command="Slider.IncreaseLarge"/></Track.IncreaseRepeatButton>
            </Track>
        </Grid>
    </ControlTemplate></Setter.Value></Setter>
</Style>
</ResourceDictionary>
""";
        app.Resources = (ResourceDictionary)XamlReader.Parse(style);
        var fontDir=Path.Combine(AppContext.BaseDirectory,"Fonts");
        if(Directory.Exists(fontDir)){
            var families=Fonts.GetFontFamilies(new Uri(fontDir+Path.DirectorySeparatorChar));
            InterfaceFont=families.FirstOrDefault(f=>f.Source.Contains("55",StringComparison.OrdinalIgnoreCase))??families.FirstOrDefault()??InterfaceFont;
        }
    }
}
