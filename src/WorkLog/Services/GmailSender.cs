using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace WorkLog.Services;

/// <summary>
/// Minimal SMTP sender for Gmail (port 587, STARTTLS, AUTH PLAIN).
/// Used instead of System.Net.Mail.SmtpClient, whose connection gets closed on this PC
/// ("Unable to read data from the transport connection") while these same steps work.
/// </summary>
public static class GmailSender
{
    const string Host = "smtp.gmail.com";
    const int Port = 587;

    public static async Task SendAsync(string from, string password, string to, string subject, string body,
        string? attachmentPath, CancellationToken ct = default)
    {
        using var tcp = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        ct = timeout.Token;

        await tcp.ConnectAsync(Host, Port, ct);
        Stream stream = tcp.GetStream();

        await Expect(stream, 220, ct);
        await Command(stream, "EHLO " + HostName(), 250, ct);
        await Command(stream, "STARTTLS", 220, ct);

        var ssl = new SslStream(stream, false);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = Host }, ct);
        stream = ssl;

        await Command(stream, "EHLO " + HostName(), 250, ct);
        var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"\0{from}\0{password}"));
        await Command(stream, "AUTH PLAIN " + auth, 235, ct, hide: true);
        await Command(stream, $"MAIL FROM:<{from}>", 250, ct);
        await Command(stream, $"RCPT TO:<{to}>", 250, ct);
        await Command(stream, "DATA", 354, ct);

        var mime = BuildMessage(from, to, subject, body, attachmentPath);
        await Write(stream, DotStuff(mime) + "\r\n.\r\n", ct);
        await Expect(stream, 250, ct);
        try { await Command(stream, "QUIT", 221, ct); } catch { /* sent already */ }
    }

    static string HostName()
    {
        var name = System.Net.Dns.GetHostName();
        return string.IsNullOrWhiteSpace(name) ? "localhost" : name;
    }

    static string BuildMessage(string from, string to, string subject, string body, string? attachmentPath)
    {
        var sb = new StringBuilder();
        var boundary = "=_WorkLog_" + Guid.NewGuid().ToString("N");
        sb.Append($"From: <{from}>\r\n");
        sb.Append($"To: <{to}>\r\n");
        sb.Append($"Subject: =?utf-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes(subject))}?=\r\n");
        var now = DateTimeOffset.Now;
        sb.Append("Date: " + now.ToString("ddd, dd MMM yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)
                  + (now.Offset < TimeSpan.Zero ? " -" : " +") + now.Offset.ToString("hhmm") + "\r\n");
        sb.Append($"Message-ID: <{Guid.NewGuid():N}@worklog.local>\r\n");
        sb.Append("MIME-Version: 1.0\r\n");

        var text = Base64Lines(Encoding.UTF8.GetBytes(body.Replace("\r\n", "\n").Replace("\n", "\r\n")));
        if (attachmentPath == null)
        {
            sb.Append("Content-Type: text/plain; charset=utf-8\r\n");
            sb.Append("Content-Transfer-Encoding: base64\r\n\r\n");
            sb.Append(text);
            return sb.ToString();
        }

        var name = Path.GetFileName(attachmentPath);
        sb.Append($"Content-Type: multipart/mixed; boundary=\"{boundary}\"\r\n\r\n");
        sb.Append($"--{boundary}\r\n");
        sb.Append("Content-Type: text/plain; charset=utf-8\r\n");
        sb.Append("Content-Transfer-Encoding: base64\r\n\r\n");
        sb.Append(text);
        sb.Append($"--{boundary}\r\n");
        sb.Append($"Content-Type: application/octet-stream; name=\"{name}\"\r\n");
        sb.Append("Content-Transfer-Encoding: base64\r\n");
        sb.Append($"Content-Disposition: attachment; filename=\"{name}\"\r\n\r\n");
        sb.Append(Base64Lines(File.ReadAllBytes(attachmentPath)));
        sb.Append($"--{boundary}--\r\n");
        return sb.ToString();
    }

    static string Base64Lines(byte[] data)
    {
        var b64 = Convert.ToBase64String(data);
        var sb = new StringBuilder(b64.Length + b64.Length / 76 * 2 + 2);
        for (var i = 0; i < b64.Length; i += 76)
            sb.Append(b64, i, Math.Min(76, b64.Length - i)).Append("\r\n");
        return sb.ToString();
    }

    static string DotStuff(string s) => (s.StartsWith('.') ? "." : "") + s.Replace("\r\n.", "\r\n..");

    static async Task Command(Stream s, string line, int expected, CancellationToken ct, bool hide = false)
    {
        await Write(s, line + "\r\n", ct);
        await Expect(s, expected, ct, hide ? line.Split(' ')[0] + " " + line.Split(' ')[1] : line);
    }

    static Task Write(Stream s, string text, CancellationToken ct) =>
        s.WriteAsync(Encoding.UTF8.GetBytes(text), ct).AsTask().ContinueWith(_ => s.FlushAsync(ct), ct).Unwrap();

    /// <summary>Read one (possibly multi-line) reply; throw with Gmail's own text if the code is wrong.</summary>
    static async Task Expect(Stream s, int expected, CancellationToken ct, string? after = null)
    {
        var reply = new StringBuilder();
        string line;
        do
        {
            line = await ReadLine(s, ct);
            reply.Append(line.Length > 4 ? line[4..] : line).Append(' ');
        } while (line.Length > 3 && line[3] == '-');

        if (!int.TryParse(line.AsSpan(0, Math.Min(3, line.Length)), out var code) || code != expected)
            throw new IOException($"Gmail answered {(after != null ? "\"" + after + "\"" : "the connection")} with: {line[..Math.Min(3, line.Length)]} {reply.ToString().Trim()}");
    }

    static async Task<string> ReadLine(Stream s, CancellationToken ct)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            var n = await s.ReadAsync(one, ct);
            if (n == 0) throw new IOException("Gmail closed the connection.");
            if (one[0] == '\n') break;
            if (one[0] != '\r') bytes.Add(one[0]);
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
