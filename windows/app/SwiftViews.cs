using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PathShape = System.Windows.Shapes.Path;

namespace DogSC;

// Swift evaluates the original views at build time. The Windows backend handles
// measurement, drawing, accessibility, input and binding to the running project.
internal sealed record ViewNode
{
    public string Kind { get; init; } = "";
    public string? Value { get; init; }
    public string? Id { get; init; }
    public string? Label { get; init; }
    public Dictionary<string,double>? Numbers { get; init; }
    public ViewNode[] Children { get; init; } = [];
    public double N(string name, double fallback = 0) => Numbers?.GetValueOrDefault(name, fallback) ?? fallback;
}
internal sealed class SwiftViews
{
    public static SwiftViews Shared { get; } = Read();
    public Dictionary<string,ViewNode[]> Setup { get; init; } = [];
    public Dictionary<string,ViewNode> Inspector { get; init; } = [];
    public Dictionary<string,ViewNode> Icons { get; init; } = [];
    public string[] Modes { get; init; } = [];
    public string[] Tabs { get; init; } = [];
    public string[] FrameTabs { get; init; } = [];
    public ViewNode[] Transport { get; init; } = [];
    public Dictionary<string,ViewNode> FrameNav { get; init; }=[];
    public Dictionary<string,ViewNode> MaterialNav { get; init; }=[];
    public Material[] Patterns { get; init; }=[];
    public Material[] Dynamic { get; init; }=[];
    public ViewNode Workspace { get; init; } = new();
    public ViewNode Stop { get; init; } = new();
    static SwiftViews Read()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DogSC.Views.json")
            ?? throw new InvalidOperationException("Missing DogSC view resources");
        return JsonSerializer.Deserialize<SwiftViews>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    }
    public static Brush ColorBrush(string hex) => (Brush)new BrushConverter().ConvertFromInvariantString(hex)!;
    static readonly Dictionary<string, Brush> tones = new()
    {
        ["ink"]=Appearance.PublicInk, ["primary"]=Appearance.PublicInk, ["secondary"]=Appearance.PublicMuted,
        ["tertiary"]=Appearance.PublicFaint, ["muted"]=Appearance.PublicMuted, ["faint"]=Appearance.PublicFaint,
        ["well"]=Appearance.PublicWell, ["accent"]=Appearance.PublicInk, ["recording"]=ColorBrush("#FF453B"),
        ["hover"]=Appearance.PublicWell, ["stage"]=Appearance.Ground, ["panel"]=Appearance.PublicPanel, ["rule"]=ColorBrush("#151C1C1B"), ["white"]=Appearance.PublicOnInk, ["clear"]=Brushes.Transparent
    };
    public static Border Surface(UIElement child, double radius = 24) => new()
    {
        Background = Appearance.PublicPanel, CornerRadius = new CornerRadius(radius), Child = child
    };
    public static Button Hit(string name, string id, object? content, Action<Button> action)
    {
        var button = new Button { Content=content, Style=(Style)Application.Current.FindResource("SourceButton"),
            ToolTip=name, Focusable=true, Cursor=Cursors.Hand };
        AutomationProperties.SetName(button, name); AutomationProperties.SetAutomationId(button,id);
        button.Click += (_,_) => action(button);
        return button;
    }
    public static string Local(string name) => L.Text(name, name switch
    {
        "投屏窗口"=>"Mirroring", "仅摄像头"=>"Camera only", "画面"=>"Canvas", "开场"=>"Opening", "运镜"=>"Motion", "声音"=>"Audio",
        "布局"=>"Layout", "调色"=>"Color", "样机"=>"Mockup", "背景"=>"Background", "区域"=>"Area",
        "保存与录制配置"=>"Recording settings", "拖动录制条"=>"Drag recorder", _=>name
    });
    public delegate void Command(string id, Button source, int step);
    public sealed class Context
    {
        public Command? Invoke { get; init; }
        public Func<string,bool>? Available { get; init; }
        public Action? Drag { get; init; }
        public Func<ViewNode, FrameworkElement>? Slot { get; init; }
        public TextBlock? Clock { get; init; }
        public string? Duration { get; init; }
    }
    public FrameworkElement Icon(string name, Brush? ink = null) => Draw(Icons[name], new(), ink);
    public FrameworkElement Icon(string name, double size, Brush? ink = null)
    {
        var el = Draw(Icons[name], new(), ink);
        el.Width = size; el.Height = size;
        return el;
    }
    public FrameworkElement Draw(ViewNode node, Context context, Brush? ink = null) =>
        Build(node, context, ink ?? tones["ink"], 13, FontWeights.Normal, "", "");

    static IEnumerable<ViewNode> Expanded(ViewNode[] nodes) =>
        nodes.SelectMany(v => v.Kind == "group" ? Expanded(v.Children) : new[] {v});
    FrameworkElement Build(ViewNode n, Context ctx, Brush ink, double fontSize, FontWeight weight, string id, string label)
    {
        id = n.Id ?? id; label = n.Label ?? label;
        FrameworkElement Child(ViewNode item) => Build(item,ctx,ink,fontSize,weight,id,label);
        FrameworkElement Only() => Child(n.Children.Single());
        FrameworkElement result;
        switch (n.Kind)
        {
            case "row": case "column":
                bool across = n.Kind == "row";
                if(Expanded(n.Children).Any(x=>Grows(x,across)))
                {
                    var trackGrid=new Grid();
                    foreach(var item in Expanded(n.Children))
                    {
                        var length=Grows(item,across)?new GridLength(1,GridUnitType.Star):GridLength.Auto;
                        var child=Child(item);
                        int count=trackGrid.Children.Count;
                        if(across){trackGrid.ColumnDefinitions.Add(new(){Width=length});Grid.SetColumn(child,count);}
                        else{trackGrid.RowDefinitions.Add(new(){Height=length});Grid.SetRow(child,count);}
                        if(count>0){double gap=n.N("gap");child.Margin=new Thickness(across?gap:0,across?0:gap,0,0);}
                        trackGrid.Children.Add(child);
                    }
                    result=trackGrid;break;
                }
                var stack = new StackPanel { Orientation=across ? Orientation.Horizontal : Orientation.Vertical,
                    VerticalAlignment=VerticalAlignment.Center, HorizontalAlignment=HorizontalAlignment.Center };
                foreach (var item in Expanded(n.Children))
                {
                    var child=Child(item); var gap=stack.Children.Count==0 ? 0 : n.N("gap");
                    stack.Children.Add(new Border { Child=child, Margin=new Thickness(across?gap:0,across?0:gap,0,0) });
                }
                result=stack; break;
            case "group": case "overlay":
                var layers=new Grid(); foreach (var item in n.Children) layers.Children.Add(Child(item));
                result=layers; break;
            case "empty":case "spacer": result=new Border{MinWidth=n.N("min")};break;
            case "limit": result=new Border{MaxWidth=n.N("maxWidth"),Child=Only()};break;
            case "flex": result=Only();break;
            case "surface": result=new Border{Background=tones[n.Value!],Child=Only()};break;
            case "slot": result=ctx.Slot!(n);break;
            case "primaryPill":
                ink=Brushes.White;
                var action=(Button)Only(); var face=action.Content as UIElement; action.Content=null;
                action.Content=new Border{Background=DS.Highlight,CornerRadius=new CornerRadius(8),Padding=new Thickness(14,0,14,0),Height=32,Child=face,VerticalAlignment=VerticalAlignment.Center};
                result=action;break;
            case "frame":
                result=new Grid { Children={Only()}, Width=n.N("width",double.NaN), Height=n.N("height",double.NaN),
                    MinWidth=n.N("minWidth"),MinHeight=n.N("minHeight") };
                break;
            case "inset":
                double a=n.N("amount");
                // macOS reserves this strip for its title-bar traffic lights.
                if(ctx.Slot!=null && n.Value=="leading" && a==78)a=12;
                var p=n.Value switch { "horizontal"=>new Thickness(a,0,a,0),
                    "leading"=>new Thickness(a,0,0,0), "trailing"=>new Thickness(0,0,a,0), _=>new Thickness(a) };
                result=new Border{Padding=p,Child=Only()}; break;
            case "button": case "wheel":
                string key=id.Length>0?id:label;
                var button=Hit(Local(label),key,n.Children.Length==0?null:Only(),b=>ctx.Invoke?.Invoke(key,b,1));
                button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                button.VerticalContentAlignment=VerticalAlignment.Stretch;
                button.Width=n.N("width",double.NaN); button.Height=n.N("height",double.NaN);
                button.IsEnabled=ctx.Available?.Invoke(key) ?? true;
                if(n.Kind=="wheel")
                {
                    button.Background=Brushes.Transparent;
                    button.PreviewMouseWheel+=(_,e)=>{ctx.Invoke?.Invoke(key,button,e.Delta>0?-1:1); e.Handled=true;};
                    button.PreviewKeyDown+=(_,e)=>{
                        int step=e.Key switch{Key.Down or Key.Right=>1,Key.Up or Key.Left=>-1,_=>0};
                        if(step!=0){ctx.Invoke?.Invoke(key,button,step);e.Handled=true;}
                    };
                }
                result=button; break;
            case "opacity":
                result=Only(); result.Opacity=n.N("amount",1); break;
            case "ink": case "fill":
                ink=n.Value=="white" && id=="recorder.start" ? Brushes.White : tones[n.Value!]; result=Only(); break;
            case "font":
                fontSize=n.N("size",13); weight=n.Value switch{"semibold"=>FontWeights.SemiBold,"bold"=>FontWeights.Bold,"medium"=>FontWeights.Medium,_=>FontWeights.Normal};
                result=Only(); break;
            case "text":
                string value=n.Value!;
                if(ctx.Duration!=null && value.StartsWith("/ ",StringComparison.Ordinal)) value="/ "+ctx.Duration;
                result=new TextBlock {Text=Local(value),FontSize=fontSize,FontWeight=weight,Foreground=ink,
                    HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
                break;
            case "symbol":
                result=Symbol(n.Value!,ink,fontSize); break;
            case "circle": case "capsule": case "rounded": case "rectangle":
                var shapeBorder=new Border {Background=ink,CornerRadius=new CornerRadius(n.Kind=="rectangle"?0:n.Kind=="rounded"?n.N("radius",12):18)};
                if(n.Kind is "capsule" or "circle")
                    shapeBorder.SizeChanged+=(_,_)=>{double r=Math.Max(0,Math.Min(shapeBorder.ActualWidth,shapeBorder.ActualHeight)/2);if(r>0)shapeBorder.CornerRadius=new CornerRadius(r);};
                result=shapeBorder;
                break;
            case "path":
                var grid=new Grid{Width=18,Height=18};
                grid.Children.Add(new PathShape{Data=Geometry.Parse(n.Value!),Stroke=ink,StrokeThickness=n.N("stroke",1.5),
                    StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round});
                result=new Viewbox{Child=grid,Stretch=Stretch.Uniform}; break;
            case "currentTime": result=ctx.Clock ?? new TextBlock(); break;
            default: throw new InvalidOperationException("Unsupported Swift view: "+n.Kind);
        }
        if(n.Id=="recorder.window-drag-grip")
        {
            var grip=new Border{Child=result,Background=Brushes.Transparent,Cursor=Cursors.SizeAll,ToolTip=Local(label)};
            AutomationProperties.SetAutomationId(grip,n.Id);
            grip.MouseLeftButtonDown+=(_,_)=>ctx.Drag?.Invoke(); return grip;
        }
        return result;
    }
    static bool Grows(ViewNode n,bool horizontal) => n.Kind switch
    {
        "flex" or "spacer"=>true,
        "surface" or "ink" or "opacity" => Grows(n.Children[0],horizontal),
        "frame" => horizontal && (n.N("expand")>0 || n.N("width")==0 && Grows(n.Children[0],true)),
        "row"=>!horizontal && n.Children.Any(x=>Grows(x,false)),
        _=>false
    };
    FrameworkElement Symbol(string key,Brush ink,double size)
    {
        if(key=="ellipsis" || key=="chevron.up.chevron.down")
        {
            var g=new Grid {Width=size,Height=size};
            if(key=="ellipsis")
                for(int i=0;i<3;i++)g.Children.Add(new Ellipse{Width=3,Height=3,Fill=ink,HorizontalAlignment=HorizontalAlignment.Center,RenderTransform=new TranslateTransform((i-1)*5,0)});
            else
                g.Children.Add(new PathShape{Data=Geometry.Parse("M1,3 L4,0 L7,3 M1,5 L4,8 L7,5"),Stroke=ink,StrokeThickness=1.1,StrokeLineJoin=PenLineJoin.Round});
            return g;
        }
        string glyph=key switch{"mic.fill" or "mic.slash.fill"=>"microphone","video.fill"=>"camera","video.slash.fill"=>"cameraOff",
            "speaker.wave.2.fill"=>"speaker","speaker.slash.fill"=>"speakerOff",_=>throw new InvalidOperationException(key)};
        var icon=new Grid{Width=size,Height=size};
        icon.Children.Add(new Viewbox{Child=Icon(glyph,ink)});
        if(key=="mic.slash.fill") icon.Children.Add(new Line{X1=1,Y1=2,X2=size-1,Y2=size-1,Stroke=ink,StrokeThickness=1.55});
        return icon;
    }
}
