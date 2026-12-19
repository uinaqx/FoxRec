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
    public static bool English = File.Exists(pref) ? File.ReadAllText(pref) == "en" : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "zh";
    public static void Init()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "en.strings");
        if (File.Exists(path)) foreach (string line in File.ReadLines(path))
        {
            var m = Regex.Match(line, "^\"([^\"\\\\]*)\"\\s*=\\s*\"([^\"\\\\]*)\";");
            if (m.Success) words[m.Groups[1].Value] = m.Groups[2].Value;
        }
    }
    public static string Text(string cn, string en) => English ? words.GetValueOrDefault(cn, en) : cn;
    public static void Toggle() { English = !English; Directory.CreateDirectory(Path.GetDirectoryName(pref)!); File.WriteAllText(pref, English ? "en" : "zh"); }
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
        if (args.Length > 0 && args[0] == "--verify") return Verification.Run(args);
        if (args.Length >= 3 && args[0] == "--snapshot") return SnapshotRunner.Run(args[1], args[2]);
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
        L.Init();
        string style = """
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
<Style x:Key="SourceButton" TargetType="Button"><Setter Property="Background" Value="Transparent"/><Setter Property="BorderThickness" Value="0"/><Setter Property="Padding" Value="0"/><Setter Property="Margin" Value="0"/><Setter Property="HorizontalContentAlignment" Value="Center"/><Setter Property="VerticalContentAlignment" Value="Center"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button"><Border x:Name="hit" CornerRadius="16" Background="{TemplateBinding Background}"><ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/></Border><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="hit" Property="Background" Value="#0C000000"/></Trigger><Trigger Property="IsPressed" Value="True"><Setter TargetName="hit" Property="Background" Value="#18000000"/></Trigger><Trigger Property="IsEnabled" Value="False"><Setter TargetName="hit" Property="Opacity" Value=".35"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
<Style TargetType="Window"><Setter Property="FontFamily" Value="Segoe UI, Microsoft YaHei UI"/><Setter Property="FontSize" Value="13"/><Setter Property="Background" Value="#F5F6F8"/></Style>
<Style TargetType="Button"><Setter Property="Padding" Value="11,6"/><Setter Property="Margin" Value="2"/><Setter Property="Background" Value="#F0F1F4"/><Setter Property="Foreground" Value="#242733"/><Setter Property="BorderThickness" Value="0"/><Setter Property="Cursor" Value="Hand"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button"><Border Name="b" CornerRadius="7" Background="{TemplateBinding Background}" Padding="{TemplateBinding Padding}"><ContentPresenter VerticalAlignment="Center" HorizontalAlignment="Center"/></Border><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="b" Property="Opacity" Value=".78"/></Trigger><Trigger Property="IsEnabled" Value="False"><Setter TargetName="b" Property="Opacity" Value=".45"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
<Style TargetType="CheckBox"><Setter Property="Margin" Value="0,5,0,4"/></Style>
<Style TargetType="ComboBox"><Setter Property="Padding" Value="5"/><Setter Property="Margin" Value="0,3,0,5"/></Style>
</ResourceDictionary>
""";
        app.Resources = (ResourceDictionary)XamlReader.Parse(style);
        var fontDir=Path.Combine(AppContext.BaseDirectory,"Fonts");
        if(Directory.Exists(fontDir)){
            var families=Fonts.GetFontFamilies(new Uri(fontDir+Path.DirectorySeparatorChar));
            InterfaceFont=families.FirstOrDefault(f=>f.Source.Contains("55",StringComparison.OrdinalIgnoreCase))??families.FirstOrDefault()??InterfaceFont;
        }
        var main = new Editor(args.FirstOrDefault()); app.MainWindow = main;
        if (args.Length == 0) { main.Record(); return app.Run(); }
        return app.Run(main);
    }
}