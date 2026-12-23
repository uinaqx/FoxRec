using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace DogSC;

// A placement copies a self-contained, ordinary DogSC HTML document.
// Nothing on disk is executed when the gallery is opened.
internal sealed record MotionTemplate(string Key, string Name, string Detail, double Duration, string Source)
{
    // Assistant proposals can populate a packaged layout. Content always
    // enters through HTML-safe JSON. No assistant-supplied code is evaluated.
    internal static MotionTemplate Design(Proposal plan, bool english)
    {
        plan.ValidateGraphic();
        var original = Array.Find(All(english), card => card.Key == plan.Style)
            ?? throw new System.IO.InvalidDataException("Unknown motion template");
        double duration = plan.End - plan.Start;
        string seconds = duration.ToString("0.########", CultureInfo.InvariantCulture);
        string oldDuration = original.Duration.ToString("0.##", CultureInfo.InvariantCulture);
        const string marker = """<script id="dogsc-params" type="application/json">""";
        int start = original.Source.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        int end = original.Source.IndexOf("</script>", start, StringComparison.Ordinal);
        var fields = JsonSerializer.Deserialize<Dictionary<string, string>>(original.Source[start..end])!;
        fields["title"] = plan.Text!;
        fields["subtitle"] = plan.Subtitle ?? "";
        fields["tag"] = plan.Badge ?? fields["tag"];
        fields["accent"] = plan.Accent ?? fields["accent"];
        string source = original.Source[..start].Replace($"content=\"{oldDuration}\"", $"content=\"{seconds}\"") +
            JsonSerializer.Serialize(fields) + original.Source[end..].Replace($"--duration:{oldDuration}s", $"--duration:{seconds}s");
        return original with { Duration = duration, Source = source };
    }

    internal static MotionTemplate[] All(bool english)
    {
        string T(string zh, string en) => english ? en : zh;
        MotionTemplate Card(string id, string name, string desc, double duration, string title, string sub, string tag, string accent, string css, string content)
        {
            string seconds = duration.ToString("0.##", CultureInfo.InvariantCulture);
            var fields = new Dictionary<string, string> { ["title"] = title, ["subtitle"] = sub, ["tag"] = tag, ["accent"] = accent };
            string source = $$$"""
                <!doctype html><html lang="{{{T("zh-CN","en")}}}"><head><meta charset="utf-8">
                <meta name="dogsc-duration" content="{{{seconds}}}">
                <script id="dogsc-params" type="application/json">{{{JsonSerializer.Serialize(fields)}}}</script>
                <style>
                :root{--accent:{{{accent}}};--duration:{{{seconds}}}s;--ease:cubic-bezier(.16,.85,.22,1)}
                *{box-sizing:border-box;margin:0}body{font:500 28px/1.28 "Segoe UI","Microsoft YaHei UI","Noto Sans CJK SC",sans-serif;
                color:#191B1E;width:1280px;height:720px;overflow:hidden}main{position:absolute;animation:reveal var(--duration) both}
                h1,h2,p{overflow-wrap:anywhere;text-wrap:balance;white-space:pre-line}h1,h2{line-height:1.16}em{font-style:normal}
                [data-param=title]{animation:arrival .54s .08s var(--ease) both}
                [data-param=subtitle]{animation:arrival .55s .19s var(--ease) both}
                [data-param=tag]{font-weight:700;animation:pop .48s var(--ease) both}
                .dogsc-unit{display:inline-block;animation:step .42s calc(.03s * var(--i) + .1s) var(--ease) both}
                @keyframes reveal{0%,100%{opacity:0}7%,92%{opacity:1}}
                @keyframes arrival{from{opacity:0;transform:translateY(22px)}to{opacity:1;transform:none}}
                @keyframes pop{from{opacity:0;transform:scale(.7) rotate(-6deg)}to{opacity:1;transform:none}}
                @keyframes step{from{opacity:0;transform:translateY(.28em)}to{opacity:1;transform:none}}
                @keyframes line{from{transform:scaleX(0)}to{transform:scaleX(1)}}
                {{{css}}}
                </style></head><body><main>{{{content}}}</main></body></html>
                """;
            return new(id, name, desc, duration, source);
        }
        return [
            Card("step", T("步骤角标", "Step card"), T("教程 · 左下角", "Tutorial · lower left"), 3.6,
                T("先听一遍原声", "Listen to the original"), T("找到自然停顿的位置。", "Find the natural pauses."), "01", "#272824",
                """
                main{left:64px;bottom:62px;max-width:800px}header{display:table;padding:9px 22px;color:#fff;
                font-size:17px;letter-spacing:2px;background:var(--accent);border-radius:14px 14px 0 0}
                section{display:flex;gap:24px;align-items:center;background:#FCFAF2;padding:24px 36px 26px;
                border-radius:0 22px 22px 22px;box-shadow:0 10px 30px #15161020}
                strong{font:italic 72px/1 Georgia,serif;color:var(--accent)}
                article{padding-left:24px;border-left:2px solid #25251F29}h1{font-size:41px;color:var(--accent)}p{font-size:24px;color:#706F65;margin-top:10px}
                """,
                "<header>" + T("操作步骤","STEP BY STEP") + """
                </header><section><strong data-param="tag"></strong><article><h1 data-param="title"></h1><p data-param="subtitle"></p></article></section>
                """),
            Card("lower", T("人物名条", "Lower third"), T("访谈 · 透明背景", "Interview · transparent"), 4,
                T("林小夏", "Alex Lin"), T("视频创作者", "Video creator"), T("主讲", "HOST"), "#ACF5D9",
                """
                main{left:70px;bottom:70px;display:flex;align-items:center;gap:24px;max-width:900px;padding:18px 35px 19px 22px;border-radius:20px;
                background:#161A21F5;color:#FAFAF7;box-shadow:0 6px 24px #14151836}
                h1{font-size:44px}p{font-size:23px;color:#B7C2CB;margin-top:5px}
                aside{padding:15px 22px;background:var(--accent);color:#172A26;border-radius:11px;font-size:22px;letter-spacing:2px}
                """,
                """<aside data-param="tag"></aside><section><h1 data-param="title"></h1><p data-param="subtitle"></p></section>"""),
            Card("keys", T("快捷键提示", "Keystroke"), T("演示 · 居中提示", "Demo · centered hint"), 2.4,
                "S", T("在播放头处切开", "Split at the playhead"), T("快捷键", "SHORTCUT"), "#FFCF85",
                """
                main{left:50%;transform:translateX(-50%);bottom:60px;display:flex;align-items:center;gap:22px;color:#FFFEFA;
                padding:19px 26px 20px;background:#14151AF2;border:1px solid #FFFFFF38;box-shadow:0 6px 18px #10101740;border-radius:28px;width:max-content;max-width:1100px}
                h1{font:700 38px/1.2 Consolas,monospace;color:#26262A;background:#FFFFFB;border-radius:15px;box-shadow:0 6px #A9A9AE;
                padding:9px 24px;margin-bottom:5px}em{display:block;font-size:17px;letter-spacing:.14em;color:var(--accent)}p{margin-top:4px;font-size:24px}
                """,
                """<h1 data-param="title"></h1><section><em data-param="tag"></em><p data-param="subtitle"></p></section>"""),
            Card("chapter", T("章节片头", "Chapter opener"), T("分节 · 全屏", "Divider · full screen"), 3.2,
                T("从这里开始", "Start here"), T("录制和剪辑的第一步", "Your first recording and edit"), T("第一章", "CHAPTER 01"), "#DEFC94",
                """
                main{inset:0;background:#193C37;color:#FEFCF4;display:grid;place-content:center;text-align:center;padding:48px}
                h1{font-size:105px;letter-spacing:-.035em;margin:27px 0 24px}p{font-size:31px;color:#CEDBD2}em{font-size:23px;letter-spacing:.18em;color:var(--accent)}
                i{position:absolute;background:var(--accent);height:7px;bottom:0;left:0;width:100%;transform-origin:left;animation:line var(--duration) linear both}
                b{position:absolute;width:480px;height:480px;border:2px solid #EBFEE92B;border-radius:100%;right:-140px;top:-180px;box-shadow:0 0 0 60px #FFFFFF07,0 0 0 126px #FFFFFF04}
                """,
                """<b id="orbit"></b><em data-param="tag"></em><h1 data-param="title" data-split="words"></h1><p data-param="subtitle"></p><i id="progress"></i>"""),
            Card("idea", T("重点提示", "Quick tip"), T("标注 · 右上角", "Callout · top right"), 3.8,
                T("先录一段试试", "Try a short take"), T("听听麦克风里有没有杂音。", "Listen for any background noise."), T("小提示", "TIP"), "#F6CE70",
                """
                main{right:58px;top:65px;width:468px;color:#2A2119;background:#FFF8E9;border-radius:22px;padding:30px 30px 31px;
                box-shadow:0 12px 30px #21232626}
                aside{display:table;font-size:19px;letter-spacing:.08em;padding:7px 17px;background:var(--accent);border-radius:40px}
                h1{font-size:40px;margin-top:18px}p{color:#706451;font-size:25px;margin-top:13px}
                """,
                """<aside data-param="tag"></aside><h1 data-param="title"></h1><p data-param="subtitle"></p>"""),
            Card("stat", T("数字强调", "Key figure"), T("数据 · 角标", "Data · corner badge"), 3.6,
                "60", T("每秒帧数", "Frames per second"), "FPS", "#7CE7FF",
                """
                main{right:76px;bottom:66px;text-align:right;min-width:345px;background:#09182CEB;padding:20px 36px 28px;
                border-radius:30px;box-shadow:0 8px 26px #10162130}section{display:flex;align-items:baseline;gap:16px;justify-content:flex-end}
                h1{font-size:118px;letter-spacing:-.07em;color:var(--accent);font-variant-numeric:tabular-nums}
                em{color:#C1D7E2;font:700 36px Consolas,monospace}p{font-size:25px;color:#F1F8FA}
                """,
                """<section><h1 data-param="title" data-split="chars"></h1><em data-param="tag"></em></section><p data-param="subtitle"></p>"""),
            Card("quote", T("引言卡片", "Pull quote"), T("金句 · 居中", "Quote · centered"), 4.8,
                T("留一点时间，让画面自己说话。", "Give the picture time to speak."), T("剪辑笔记", "Editing notes"), "“", "#BA502F",
                """
                main{width:890px;left:195px;top:50%;transform:translateY(-50%);border-radius:15px;background:#FAF7F0;color:#2E2B27;
                box-shadow:0 12px 60px #14131226;padding:26px 72px 62px}em{display:block;font:116px/1 Georgia,serif;height:88px;color:var(--accent)}
                h1{font:600 52px/1.4 Georgia,"Microsoft YaHei UI",serif}p{font-size:26px;color:var(--accent);margin-top:28px}
                """,
                """<em data-param="tag"></em><h1 data-param="title"></h1><p data-param="subtitle"></p>"""),
            Card("presenter", T("讲解人画面", "Presenter"), T("摄像头窗口 · 带音效", "Camera slot · sound"), 6,
                T("把细节讲清楚", "A closer look"), T("跟着画面，一步一步来。", "Follow the screen, step by step."), T("实操演示", "WALKTHROUGH"), "#E2B65B",
                """
                main{inset:0;background:#102829;color:#F7F2E6;overflow:hidden}
                section{position:absolute;left:84px;top:175px;width:575px}aside{display:inline-block;border:1px solid var(--accent);border-radius:40px;padding:7px 22px;color:var(--accent);letter-spacing:.14em;font-size:20px}
                h1{font-size:66px;letter-spacing:-.03em;margin-top:36px}p{margin-top:28px;font-size:30px;color:#CEE1DC}
                article{position:absolute;left:716.8px;top:86.4px;width:460.8px;height:547.2px;border-radius:36.864px;background:linear-gradient(140deg,#326663,#1F4847);box-shadow:0 0 0 3px var(--accent);display:grid;place-items:center}
                b{font:500 42px/1 Consolas;color:#FFFFFF60;letter-spacing:.15em}i{position:absolute;left:86px;bottom:92px;height:7px;width:145px;background:var(--accent);animation:line .8s var(--ease) both;transform-origin:left}
                """,
                """
                <script type="application/json" id="dogsc-camera-slot">{"x":0.56,"y":0.12,"width":0.36,"height":0.76,"aspect":1.77777778,"radius":0.08,"aboveGraphics":true}</script>
                <script type="application/json" id="dogsc-sound">[{"at":0.02,"type":"air","volume":0.5},{"at":0.24,"type":"mark","volume":0.35}]</script>
                <article id="portrait-frame"><b>CAM 01</b></article><section><aside data-param="tag"></aside><h1 data-param="title"></h1><p data-param="subtitle"></p></section><i id="line"></i>
                """),
            Card("countdown", T("开场倒数", "Countdown"), T("三拍倒数 · 带音效", "Three beats · sound"), 3.5,
                T("准备开始", "Ready to start"), T("跟上节拍", "On the beat"), "REC", "#F9764B",
                """
                main{inset:0;color:#F7F0E1;background:#202024;display:flex;align-items:center;padding:0 90px;gap:90px}
                article{height:400px;width:400px;flex-shrink:0;border-radius:100%;border:3px solid #F5FFFA4D;box-shadow:0 0 0 20px #FAF9F808;position:relative}
                article i{position:absolute;inset:-7px;border:10px solid transparent;border-top-color:var(--accent);border-right-color:var(--accent);border-radius:50%;animation:turn 1s linear 3}
                b{position:absolute;inset:0;display:grid;place-content:center;font:600 260px/1 Consolas,monospace;opacity:0;animation:tick 1s ease both}
                b:nth-child(3){animation-delay:1s}b:nth-child(4){animation-delay:2s}b:nth-child(5){animation-delay:3s;color:var(--accent);font-size:150px}
                @keyframes turn{to{transform:rotate(360deg)}}@keyframes tick{0%{opacity:0;transform:scale(.76)}14%,84%{opacity:1;transform:scale(1)}100%{opacity:0;transform:scale(1.07)}}
                section{max-width:550px}aside{font:700 28px/1 Consolas;letter-spacing:.12em;color:var(--accent)}h1{font-size:70px;margin-top:25px}p{font-size:30px;margin-top:14px;color:#D0CABB}
                """,
                """
                <script type="application/json" id="dogsc-sound">[{"at":0.02,"type":"step","volume":0.8},{"at":1.02,"type":"step","volume":0.8},{"at":2.02,"type":"step","volume":0.8},{"at":3.02,"type":"mark","volume":1}]</script>
                <article><i></i><b>3</b><b>2</b><b>1</b><b>GO</b></article><section><aside data-param="tag"></aside><h1 data-param="title"></h1><p data-param="subtitle"></p></section>
                """),
            Card("end", T("结束画面", "End card"), T("片尾 · 全屏", "Closing · full screen"), 4.2,
                T("谢谢观看", "Thanks for watching"), T("我们下期再见", "See you next time"), "FIN", "#F18459",
                """
                main{inset:0;display:flex;flex-direction:column;justify-content:center;padding:90px 110px;align-items:start;background:#F6F2E9;color:#1C2323}
                aside{font-size:24px;letter-spacing:.18em;font-weight:700;padding:10px 20px;border:2px solid #1C2323;border-radius:9px}
                h1{font-size:86px;letter-spacing:-.035em;margin:34px 0 26px}p{color:#5A5B56;font-size:34px}
                b{width:85px;height:85px;position:absolute;right:95px;top:96px;background:var(--accent);border-radius:50%;
                animation:pop .65s var(--ease) both;box-shadow:0 0 0 18px #F6F2E9,0 0 0 20px var(--accent)}
                """,
                """<b id="stamp"></b><aside data-param="tag"></aside><h1 data-param="title" data-split="words"></h1><p data-param="subtitle"></p>""")
        ];
    }
}
