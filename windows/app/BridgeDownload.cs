using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using SkiaSharp;
using static DogSC.L;

namespace DogSC;

// Only the approved direct URL is fetched. Never follow a redirect, reuse
// editor credentials or let an untrusted media file choose a second URL.
internal static class BridgeDownload
{
    const int Maximum = 24 * 1024 * 1024;

    internal static Uri Address(string value)
    {
        if (value.Length > 2048 || value.Any(c => c <= ' ' || c > 126 || c == '\\') ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0 ||
            uri.HostNameType != UriHostNameType.Dns || !uri.Host.Contains('.') ||
            uri.Host.EndsWith('.') || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Supply a direct public HTTPS URL without credentials, encoded as ASCII.");
        return uri;
    }

    internal static bool Public(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return (bytes[0] & 0xe0) == 0x20 && !(bytes[0] == 0x20 && (bytes[1] == 2 ||
                bytes[1] == 1 && (bytes[2] <= 1 || bytes[2] == 0x0d && bytes[3] == 0xb8))) &&
                !(bytes[0] == 0x3f && (bytes[1] & 0xf0) == 0xf0);
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        return bytes[0] is not (0 or 10 or 127 or >= 224) && !(bytes[0] == 100 && bytes[1] is >= 64 and <= 127) &&
            !(bytes[0] == 169 && bytes[1] == 254) && !(bytes[0] == 172 && bytes[1] is >= 16 and <= 31) &&
            !(bytes[0] == 192 && (bytes[1] == 168 || bytes[1] == 0 && bytes[2] is 0 or 2 || bytes[1] == 88 && bytes[2] == 99)) &&
            !(bytes[0] == 198 && (bytes[1] is 18 or 19 || bytes[1] == 51 && bytes[2] == 100)) &&
            !(bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113);
    }

    static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        // Connect to the exact checked IP. No second name resolution between validation and connect.
        foreach (var address in addresses.Where(Public))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(address, 443, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new IOException(Text("无法连接至公开素材地址。", "Cannot connect to the public media host."));
    }

    static string Stem(BridgeRequest job)
    {
        string name = job.Value("name", job.Name == "image_download" ? "Image" : "Sound");
        if (name.Length is < 1 or > 80 || string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format))
            throw new InvalidDataException("Supply a short display name without path separators.");
        return "FoxRec-" + Path.GetFileNameWithoutExtension(name.Trim());
    }

    internal static string Details(BridgeRequest job)
    {
        var direct = Address(job.Value("url"));
        var source = Address(job.Value("sourceURL"));
        string description = Text("下载到工程", "Download into project") + " · " + Stem(job) + "\n" +
            Text("直链", "Direct URL") + "\n" + direct.AbsoluteUri + "\n" + Text("来源", "Source") + "\n" + source.AbsoluteUri;
        if (job.Name == "sound_download")
        {
            var license = Address(job.Value("licenseURL"));
            if (license.Host is not ("creativecommons.org" or "www.creativecommons.org") ||
                license.AbsolutePath.TrimEnd('/') != "/publicdomain/zero/1.0" || license.Query != "")
                throw new InvalidDataException("Provide the canonical Creative Commons CC0 1.0 license URL.");
            description += "\n" + license.AbsoluteUri + "\n" +
                Text("请在来源页确认该声音确实采用 CC0。", "Verify that the source actually grants CC0 for this sound.");
        }
        return description;
    }

    internal static async Task<string> Fetch(BridgeRequest job, string directory, CancellationToken ct)
    {
        if (!job.Running) throw new InvalidOperationException("Download needs review.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectCallback = Connect,
            ConnectTimeout = TimeSpan.FromSeconds(10), MaxResponseHeadersLength = 32
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FoxRec/" + typeof(App).Assembly.GetName().Version?.ToString(3));
        using var response = await client.GetAsync(Address(job.Value("url")), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength is > Maximum)
            throw new InvalidDataException(Text("需要小于 24 MiB 且无跳转的素材直链。", "Use a direct download of up to 24 MiB without redirects."));
        await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
        return await ImportStream(job, directory, source, timeout.Token);
    }

    internal static async Task<string> ImportStream(BridgeRequest job, string directory, Stream source, CancellationToken ct)
    {
        string file = Path.Combine(directory, "download.bin");
        await using (var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            byte[] buffer = new byte[65536];
            int n;
            while ((n = await source.ReadAsync(buffer, ct)) != 0)
            {
                if (target.Position + n > Maximum) throw new InvalidDataException("Download exceeds 24 MiB.");
                await target.WriteAsync(buffer.AsMemory(0, n), ct);
            }
        }
        string output = Path.Combine(directory, Stem(job));
        if (job.Name == "sound_download") return Audio(file, output + ".wav", ct);
        return await Image(file, output + ".png", ct);
    }

    static string Audio(string file, string output, CancellationToken ct)
    {
        Span<byte> header = stackalloc byte[12];
        using (var input = File.OpenRead(file)) input.ReadExactly(header);
        string format = header.StartsWith("RIFF"u8) && header[8..].StartsWith("WAVE"u8) ? "wav" :
            header.StartsWith("OggS"u8) ? "ogg" : header.StartsWith("fLaC"u8) ? "flac" :
            header.StartsWith("ID3"u8) || header[0] == 0xff && (header[1] & 0xe0) == 0xe0 ? "mp3" :
            throw new InvalidDataException("Expected WAV, MP3, Ogg or FLAC.");
        Tools.Run(["-nostdin", "-n", "-v", "error", "-protocol_whitelist", "file", "-f", format, "-i", file,
            "-map", "0:a:0", "-t", "121", "-map_metadata", "-1", "-ar", "48000", "-ac", "2", "-c:a", "pcm_s16le", output], ct);
        if (Imports.Inspect(output, ct).Duration > 120) throw new InvalidDataException("Limit sounds to 120 seconds.");
        return output;
    }

    internal static void CheckSvg(string file)
    {
        if (new FileInfo(file).Length > 1024 * 1024) throw new InvalidDataException("Unsupported or oversized image.");
        try
        {
            using var xml = XmlReader.Create(file, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024
            });
            var root = XElement.Load(xml);
            if (root.Name != XName.Get("svg", "http://www.w3.org/2000/svg") || root.Descendants().Take(5001).Count() > 5000)
                throw new InvalidDataException("Expected a standalone SVG.");
            foreach (var node in root.DescendantsAndSelf())
            {
                if (node.Name.Namespace != root.Name.Namespace || node.Name.LocalName.ToLowerInvariant() is
                    "script" or "foreignobject" or "image" or "animate" or "set" or "use" or "filter" or "style" ||
                    node.Attributes().Any(a => !a.IsNamespaceDeclaration &&
                        (a.Name.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase) ||
                         a.Name.LocalName is "src" or "href" || a.Value.Contains("://") || a.Value.Contains("@import"))))
                    throw new InvalidDataException("Use a static, self-contained SVG.");
            }
        }
        catch (XmlException ex) { throw new InvalidDataException("Expected a PNG, JPEG, WebP or standalone SVG.", ex); }
    }

    static async Task<string> Image(string file, string output, CancellationToken ct)
    {
        using var stream = File.OpenRead(file);
        using var codec = SKCodec.Create(stream);
        if (codec == null)
        {
            CheckSvg(file);
            string data = Convert.ToBase64String(await File.ReadAllBytesAsync(file, ct));
            using var browser = await HtmlMotion.Session.Open(ct);
            await browser.Prepare("<img style='width:1280px;height:720px;object-fit:contain' src='data:image/svg+xml;base64," + data + "'>", new());
            await File.WriteAllBytesAsync(output, await browser.Frame(0), ct);
            return output;
        }
        if (codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp) ||
            (long)codec.Info.Width * codec.Info.Height > 25000000) throw new InvalidDataException("Unsupported or oversized image.");
        using var bitmap = SKBitmap.Decode(codec) ?? throw new InvalidDataException("Image decoding failed.");
        using var image = SKImage.FromBitmap(bitmap);
        using var bytes = image.Encode(SKEncodedImageFormat.Png, 100);
        using var target = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
        bytes.SaveTo(target);
        return output;
    }
}
