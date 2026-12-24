using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using static DogSC.L;

namespace DogSC;

internal static partial class BridgeCatalog
{
    internal static JsonElement AnchorMotion(JsonElement args, BridgeRequest? active, string revision)
    {
        if (args.TryGetProperty("templatePath", out _) == args.TryGetProperty("html", out _))
            throw new InvalidDataException("Choose inline HTML or one packaged template.");
        if (!args.TryGetProperty("speechAnchor", out var anchor))
        {
            if (!args.TryGetProperty("start", out _)) throw new InvalidDataException("Supply a start or speech anchor.");
            return args;
        }
        if (args.TryGetProperty("start", out _) || active?.Transcript == null || !active.Ready ||
            active.Revision != revision || active.Id != anchor.GetProperty("analysisId").GetString())
            throw new InvalidDataException("Use a word from the active analysis instead of an explicit start.");
        double time = active.Transcript.Anchor(anchor.GetProperty("word").GetInt32(),
            anchor.TryGetProperty("localTime", out var offset) ? offset.GetDouble() : 0);
        var fields = args.EnumerateObject().Where(f => f.Name != "speechAnchor").ToDictionary(f => f.Name, f => f.Value);
        fields["start"] = JsonSerializer.SerializeToElement(time);
        return JsonSerializer.SerializeToElement(fields);
    }
}

internal sealed partial class BridgeRequest
{
    bool MainTrack => Value("placement") == "main";

    MotionTemplate Design()
    {
        var template = MotionTemplate.All(English).FirstOrDefault(item => item.Key == Value("templatePath"))
            ?? throw new InvalidDataException("Unknown packaged template.");
        var op = new Proposal("graphic", From, From + Number("duration", template.Duration), Value("name"),
            Style: template.Key, Subtitle: Value("subtitle"), Badge: Args.TryGetProperty("badge", out var badge) ? badge.GetString() : null,
            Accent: Args.TryGetProperty("accent", out var accent) ? accent.GetString() : null);
        return MotionTemplate.Design(op, English);
    }

    string CreateDetails()
    {
        string name = Value("name");
        if (name.Length > 120 || string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
            throw new InvalidDataException("Use a short motion title.");
        if (Code != null && (Value("templatePath") != "" || Args.EnumerateObject().Any(k => k.Name is "badge" or "accent" or "subtitle")))
            throw new InvalidDataException("Title fields apply only to packaged templates.");
        if (Code == null) _ = Design();
        string placement = MainTrack ? Text("主轨", "main track") : Text("叠加轨", "overlay");
        return Text($"在 {From:F3} 秒处向{placement}插入动效「{name}」。",
            $"Insert “{name}” on the {placement} at {From:F3} s.") +
            (Code == null ? "\n" + Value("templatePath") + "  " + Value("subtitle") + "  " + Value("badge") : "");
    }

    object CreateMotion(Project project, Imports batch)
    {
        MotionTemplate template;
        if (Code == null) template = Design();
        else
        {
            string source = FileFor("motion.html");
            File.WriteAllText(source, Code);
            double duration = HtmlMotion.Describe(source).Duration;
            if (duration is < .4 or > 20 || Math.Abs(Number("duration", duration) - duration) > .001)
                throw new InvalidDataException(Text("请在页面中指定一致的时长（0.4–20 秒）。",
                    "Use a matching motion duration between 0.4 and 20 seconds."));
            template = new MotionTemplate("custom", Value("name"), "", duration, Code);
        }
        var asset = batch.CreateGraphic(template);
        var layer = new Layer { AssetId = asset.Id, Kind = "html", Start = From, End = From + asset.Duration, Size = 1, Radius = 0,
            AudioRole = "effect", Volume = MotionScore.DefaultVolume, BehindCamera = asset.CameraSlot?.AboveGraphics == true };
        if (!MainTrack && layer.End > project.Length) project.Freeze(project.Length, layer.End - project.Length);
        project.Layers.Add(layer);
        if (MainTrack) project.PromoteVisual(layer.Id, From, batch);
        return new { assetId = asset.Id, id = layer.Id, start = From, duration = asset.Duration, placement = Value("placement", "overlay") };
    }
}
