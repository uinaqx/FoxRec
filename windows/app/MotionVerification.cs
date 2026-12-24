using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    internal static async Task<int> Motion(string folder)
    {
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) return 2;
        Directory.CreateDirectory(folder);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        string report = Path.Combine(folder, "motion.txt");
        void Pass(string step) => File.AppendAllText(report, "PASS " + step + Environment.NewLine);
        try
        {
            const string page = """
                <!doctype html><meta name="dogsc-duration" content="0.4">
                <script id="dogsc-sound" type="application/json">[{"at":0.05,"type":"tap","volume":0.8},{"at":0.23,"type":"mark","volume":0.7}]</script>
                <script id="dogsc-params" type="application/json">{"label":"开始","ink":"#2255FF","enabled":true,"size":32}</script>
                <style>body{width:100vw;height:100vh;--ink:red}#card{position:absolute;left:70px;top:80px;background:var(--ink);width:300px;height:140px}
                div[data-param]{position:absolute;top:260px;left:40px;font-size:32px}#art{position:absolute;left:500px;width:80px;height:100px;background:yellow}</style>
                <div id="card"></div><div data-param="label" data-split="chars"></div><div id="art"></div>
                <script>window.dogsc = {seek:t=>document.querySelector('#card').style.transform='translateX('+(t*400)+'px)'}</script>
                """;
            var source = Path.Combine(folder, "test.html");
            File.WriteAllText(source, page);
            var info = HtmlMotion.Describe(source);
            Check(Math.Abs(info.Duration - .4) < 1e-9 && info.Fields["enabled"] == "1" && info.Fields["size"] == "32", "parameter types");
            using var session = await HtmlMotion.Session.Open(token);
            await session.Prepare(page, info.Fields);
            using (var first = SKBitmap.Decode(await session.Frame(0)))
            {
                Check(first.Width == 1280 && first.Height == 720 && first.GetPixel(0, 0).Alpha == 0, "size or transparency");
                Check(first.GetPixel(80, 90) == SKColor.Parse("#2255FF"), "parameter precedence");
            }
            var list = await session.Elements();
            Check(list.Single(e => e.Key == "param:label").Text == "开始" && list.Length == 4, "text units or selectors");
            Pass("Offline browser, transparent 1280x720 frame, parameter precedence, split text and element keys");
            var edits = new Dictionary<string, MotionEdit>
            {
                ["param:label"] = new() { Text = "A👋 <span>中文", FontWeight = 700, Color = "#008833" },
                ["#card"] = new() { Dx = 10, Dy = 15, Fill = "#FF5522", Radius = 20, Opacity = .5 },
                ["#art"] = new() { Hidden = true }
            };
            await session.Prepare(page, info.Fields, edits);
            using (var changed = SKBitmap.Decode(await session.Frame(.25)))
            {
                var color = changed.GetPixel(220, 160);
                Check(color.Red >= 250 && color.Green is > 81 and < 90 && color.Alpha is > 123 and < 132, "edited alpha/fill");
                Check(changed.GetPixel(100, 160).Alpha == 0 && changed.GetPixel(510, 60).Alpha == 0, "motion or hidden state");
            }
            list = await session.Elements();
            Check(list.Single(e => e.Key == "param:label") is { Bold: true, Color: "#008833", Text: "A👋 <span>中文" } &&
                list.Single(e => e.Key == "#card") is { Left: 180, Top: 95, Width: 300, Height: 140 }, "element geometry and literal text");
            Pass("Time scrubbing, move, recolor, typography, literal input, hide and translucency");
            string movie = Path.Combine(folder, "render.mov");
            await HtmlMotion.Encode(session, movie, info.Duration, token);
            var output = Tools.Probe(movie);
            Check(info.HasScore && Imports.Inspect(movie, token).Audio, "score not present in rendered asset");
            string stream = Path.Combine(folder, "decoded.wav");
            Tools.Run(["-v","error","-nostdin","-i",movie,"-map","0:a","-c:a","pcm_s16le",stream], token);
            Check(new FileInfo(stream).Length is > 19200 and < 20000, "wrong score duration or channel count");
            Pass("24 kHz motion cues muxed with the 12-frame transparent movie and decoded");
            Check(output is { W: 1280, H: 720, Fps: 30 } && Math.Abs(output.Seconds - .4) < .001 && File.ReadAllText(source) == page, "duration or source changed");
            using (var decode = new Decoder(movie, 0, 1280, 720, 30, token, alpha: true))
            {
                decode.Next();
                Check(decode.Frame.GetPixel(120, 140).Alpha is > 123 and < 132 && decode.Frame.GetPixel(0, 0).Alpha == 0, "movie alpha");
            }
            Pass("Unmodified source, transparent movie renders from time zero after scrubbing, decoded by editor");
            foreach (bool english in new[] { false, true })
            {
                foreach (var template in MotionTemplate.All(english))
                {
                    var file = Path.Combine(folder, template.Key + (english ? "-en" : "-zh") + ".html");
                    File.WriteAllText(file, template.Source);
                    var description = HtmlMotion.Describe(file);
                    Check(description.Duration == template.Duration && description.Fields.Count == 4, "template metadata");
                    await session.Prepare(template.Source, description.Fields);
                    byte[] pixels = await session.Frame(1.15);
                    var labels = await session.Elements();
                    Check(labels.Any(a => a.Key == "param:title" && a.Text == description.Fields["title"]),
                        template.Key + " title");
                    foreach (var el in labels.Where(e => e.Key.StartsWith("param:")))
                        Check(el.Left >= 0 && el.Top >= 0 && el.Width > 0 && el.Height > 0 &&
                            el.Left + el.Width <= 1281 && el.Top + el.Height <= 721, template.Key + " layout " + el);
                    using var bitmap = SKBitmap.Decode(pixels);
                    using var tile = bitmap.Resize(new SKSizeI(448, 252), SKFilterQuality.High);
                    using var png = tile.Encode(SKEncodedImageFormat.Png, 90);
                    File.WriteAllBytes(Path.ChangeExtension(file, ".png"), png.ToArray());
                }
            }
            Pass("All ten templates in Chinese and English contain editable text and fit the canvas");
            const string literal = "</script><b>Hello 中文</b>";
            var op = new Proposal("graphic", 1, 2.25, literal, Style: "step", Subtitle: "A & B", Badge: "23", Accent: "#232323");
            var designed = MotionTemplate.Design(op, true);
            string fileName = Path.Combine(folder, "assistant.html");
            File.WriteAllText(fileName, designed.Source);
            var description2 = HtmlMotion.Describe(fileName);
            Check(!designed.Source.Contains(literal) && description2.Fields["title"] == literal && description2.Duration == 1.25 &&
                description2.Fields["accent"] == "#232323", "assistant fields");
            await session.Prepare(designed.Source, description2.Fields);
            await session.Frame(.6);
            Check((await session.Elements()).Any(e => e.Key == "param:title" && e.Text == literal), "assistant text interpreted as HTML");
            foreach (var rejected in new[] { op with { Style = "unknown" }, op with { Accent = "blue" }, op with { End = 42 } })
            {
                try { MotionTemplate.Design(rejected, true); throw new Exception("invalid graphic"); } catch (InvalidDataException) { }
            }
            Pass("Assistant-authored titles are literal text. Unsupported styles, durations and colors rejected.");
            await CheckMotionRequests(folder, page, movie, source, token);
            Pass("Approved motion replacement, saved and inline previews, standalone SVG rendering and retention of manual fields");
            await Task.Run(() => CheckPresenter(folder, token), token);
            Pass("Presenter slot, masked camera, placement timing, decoded AAC, move and mute");
            return 0;
        }
        catch (Exception ex) { File.AppendAllText(report, "FAIL " + ex); return 1; }
    }
}
