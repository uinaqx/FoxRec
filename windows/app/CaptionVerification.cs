using System;
using System.Collections.Generic;
using System.Linq;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static void CheckCaptionTools(Project sample)
    {
        string web = "WEBVTT - test\nLanguage: zh-Hans\n\nNOTE sample\nignored\n\nSTYLE\n::cue { color: red }\n\n" +
            "cue #1\n00:00.200 --> 00:01.500 align:start\n<v FoxRec>录屏 &amp; 剪辑</v>\n<i>Take &lt;1&gt;</i>\n\n" +
            "00:00:01.500 --> 00:00:02.025\n<c.orange>Click</c>";
        var fromVtt = Subtitles.Parse(web, 2);
        var again = Subtitles.Parse(Subtitles.Format(fromVtt, true), 2);
        Check(again.Count == 2 && again[0].Text == "录屏 & 剪辑\nTake <1>" && again[0].Start == .2 && again[1].End == 2 && again[1].Text == "Click",
            "WebVTT headers, timing, metadata, plain text, entities and round trip");
        Check(Subtitles.Parse(Subtitles.Format(again, language: "translation"), 2).Single().Text == "Take <1>" &&
            Subtitles.Parse(Subtitles.Format(again, true, "main"), 2)[0].Text == "录屏 & 剪辑", "separate tracks");
        var cue = new Caption(.1, 2, "嗯，v1.2.3，2,000 元啊。\nVersion 1.2.3!");
        var tidy = Subtitles.Revise(cue, Subtitles.CleanLine, "main");
        Check(tidy.Text == "v1.2.3 2,000 元\nVersion 1.2.3!" && tidy.Id == cue.Id && tidy.Edited && tidy.End == cue.End &&
            Subtitles.Revise(cue, _ => "", "main") == cue, "cleanup, language selection and number preservation");

        var aligned = Subtitles.AlignToSpeech([cue, new(2, 3, "quiet")], [new(.35, 1.7, "", "")]);
        Check(Math.Abs(aligned[0].Start - .28) < .00001 && Math.Abs(aligned[0].End - 1.8) < .00001 &&
            aligned[0].Text == cue.Text && aligned[1].Start == 2 && aligned[1].End == 3, "voice activity edge alignment");
        var cues = Enumerable.Range(0, 50000).Select(i => new Caption(i, i + .8, i.ToString())).ToList();
        cues.Add(new(49998.8, 49999.98, "Overlapping"));
        cues.Sort((a,b) => a.Start.CompareTo(b.Start));
        var index = new CueIndex(cues);
        Check(index.FirstPossible(49999.95) == 49999 && index.Overlaps(new(49999.9, 50000, "")) &&
            !index.Overlaps(new(5.8, 6, "")) && index.Overlaps(new(5.8, 6.0001, "")), "overlap index");
        var p = sample.Snapshot();
        p.Captions = cues;
        p.CaptionStyle = CaptionAppearance.Standard();
        using var renderer = new Composer(p);
        using var bitmap = new SKBitmap(640, 360, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        void Draw(double t)
        {
            canvas.Clear(SKColors.Transparent);
            renderer.DrawCaptions(canvas, 640, 360, t);
            canvas.Flush();
        }
        Draw(49999.95);
        var box = renderer.CaptionAt(640, 360, 49999.95);
        Check(box?.Cue.Text == "Overlapping" && renderer.CaptionAt(640, 360, 49999.95, new SKPoint(1, 1)) == null,
            "late timeline overlay lookup");
        for (int j = 0; j < 18; ++j) Draw(1 + j / 30d);
        Check(renderer.CaptionRasterCount == 2, "shared subtitle pixels");
        p.Captions = [new Caption(0, 2, "录屏字幕\nEnglish text")];
        var style = p.CaptionStyle;
        style.Scale = 1;
        Draw(.8);
        var bilingual = renderer.CaptionAt(640, 360, .8)!.Value.Bounds;
        Check(Math.Abs(bilingual.Bottom - 342) < 1 && renderer.CaptionAt(640, 360, .8, new SKPoint(320, 335)) != null, "bottom anchor");
        style.ShowTranslation = false; Draw(.8);
        Check(renderer.CaptionAt(640, 360, .8)!.Value.Bounds.Height < bilingual.Height, "hide secondary");
        int Bright() => bitmap.Pixels.Count(c => c.Red > 120 && c.Alpha > 120);
        foreach (var mode in new[] { "fade", "rise", "pop", "typewriter" })
        {
            style.Entrance = mode;
            Draw(0);
            Check(Bright() == 0, mode + " start");
            Draw(.8); int white = Bright();
            Check(white > 20, mode + " middle");
            Draw(1.998);
            Check(Bright() == 0, mode + " exit");
        }
        style.ShowTranslation = true; style.Entrance = "none"; style.FontFamily = "Segoe UI"; style.Outline = .08;
        Draw(1.5);
        Check(Bright() > 30, "installed family with CJK fallback");
        var left = new Layer { Text = "Title\nSub", Kind = "title", TextAlign = "left", Font = "serif", Bold = true };
        Check(Composer.MeasureLayer(left, null, 0, 640, 360).TitleLines?.Length == 2, "multiline title");
    }
}
