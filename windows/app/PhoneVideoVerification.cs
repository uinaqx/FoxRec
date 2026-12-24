using System;
using System.IO;
using System.Threading;

namespace DogSC;

internal static partial class Verification
{
    static void CheckPhoneMedia(string root, CancellationToken token)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "mobile-orientation")).FullName;
        string landscape = Path.Combine(folder, "landscape.mp4"), rotated = Path.Combine(folder, "手机竖屏.mp4");
        Tools.Run(["-v", "error", "-nostdin", "-f", "lavfi", "-i",
            "color=red:size=320x180:rate=30000/1001:duration=0.8,drawbox=x=160:y=0:w=160:h=180:color=blue:t=fill",
            "-pix_fmt", "yuv420p", "-c:v", "libx264", "-crf", "13", landscape], token);
        Tools.Run(["-v", "error", "-nostdin", "-display_rotation:v:0", "90", "-i", landscape,
            "-c:v", "copy", rotated], token);
        var info = Imports.Inspect(rotated, token);
        var meta = Tools.Probe(rotated, token);
        Check(info.Width == 180 && info.Height == 320 && !info.CanRemux && Math.Abs(info.Fps - 30000d / 1001) < .0001 &&
            meta.W == info.Width && meta.H == info.Height && meta.Fps == info.Fps, "rotated media source and frame rate");
        var project = Imports.NewVideo(rotated, Path.Combine(folder, "portrait"), token);
        Check(project.Width == 180 && project.Height == 320, "portrait recording dimensions");
        using (var decoded = new Decoder(project.Media, 0, 180, 320, 30, token, single: true))
            Check(decoded.Next() && decoded.Frame.GetPixel(90, 50).Blue > 200 && decoded.Frame.GetPixel(90, 260).Red > 200,
                "phone recording orientation");
        string wide = Path.Combine(folder, "nonsquare.mp4");
        Tools.Run(["-v", "error", "-nostdin", "-i", landscape, "-vf", "setsar=4/3", "-c:v", "libx264", wide], token);
        var adjusted = Imports.Inspect(wide, token);
        Check(adjusted.Width == 427 && adjusted.Height == 180 && !adjusted.CanRemux, "non-square pixels");
        var normalized = Imports.NewVideo(wide, Path.Combine(folder, "normalized"), token);
        Check(normalized.Width == 428 && normalized.Height == 180 && Imports.Inspect(normalized.Media, token).CanRemux,
            "normalized width must be even and square-pixel");
    }
}
