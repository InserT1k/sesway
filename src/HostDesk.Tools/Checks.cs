using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace HostDesk.Tools;

public sealed record Result(string Operation, string Target, DateTimeOffset Started, long Milliseconds,
    string Status, string Text, string? Pem = null);

public sealed record CheckOptions(string? ServerName = null, bool IgnoreSpaces = false, string? OtherFile = null,
    string? DnsType = null, string? Resolver = null);

public static class Checks
{
    public static async Task<Result> Run(string operation, string host, int port, string text,
        string expected, string? path, CancellationToken token, CheckOptions? options = null)
    {
        var started = DateTimeOffset.UtcNow;
        var timer = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(operation == "tls" ? 45 : 15));
        var ct = deadline.Token;
        string target = host;
        string status = "success";
        string output = "";
        string? pem = null;
        var serverName = string.IsNullOrWhiteSpace(options?.ServerName) ? host : options.ServerName;
        if (operation == "tls" && (Uri.CheckHostName(serverName) == UriHostNameType.Unknown || serverName.Length > 255))
            throw new InvalidDataException();
        if (operation is "dns" or "tcp" or "tls" or "ping" or "trace")
        {
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown || host.Length > 255 || port is < 1 or > 65535)
                throw new InvalidDataException();
            if (operation is "tcp" or "tls") target = $"{host}:{port}";
        }
        try
        {
            switch (operation)
            {
                case "web":
                    if (!Uri.TryCreate(host,UriKind.Absolute,out var addressToCheck) ||
                        addressToCheck.Scheme is not ("http" or "https") || addressToCheck.UserInfo != "" ||
                        addressToCheck.Query != "" || addressToCheck.Fragment != "") throw new InvalidDataException();
                    using (var client = new HttpClient(new HttpClientHandler
                        {AllowAutoRedirect=false,UseCookies=false,UseProxy=false}))
                    using (var request = new HttpRequestMessage(HttpMethod.Get,addressToCheck))
                    using (var response = await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct))
                    {
                        output = "HTTP "+(int)response.StatusCode;
                        status = (int)response.StatusCode < 400 ? "success" : "unreachable";
                    }
                    break;
                case "dns":
                    (status,output) = await DnsChecks.Query(host,options,ct);
                    break;
                case "ping":
                    using (var ping = new Ping())
                    {
                        var reply = await ping.SendPingAsync(host,TimeSpan.FromSeconds(5),cancellationToken:ct);
                        if (reply.Status != IPStatus.Success) status = "unreachable";
                        output = $"{reply.Status} · {reply.RoundtripTime} ms";
                    }
                    break;
                case "trace":
                    var address = (await Dns.GetHostAddressesAsync(host,ct)).FirstOrDefault()
                        ?? throw new SocketException((int)SocketError.HostNotFound);
                    var hops = new StringBuilder();
                    status = "unreachable";
                    using (var probe = new Ping())
                    {
                        for (var ttl = 1; ttl <= 20; ttl++)
                        {
                            var reply = await probe.SendPingAsync(address,TimeSpan.FromMilliseconds(600),new byte[32],
                                new PingOptions(ttl,false),ct);
                            var location = reply.Address is { } router && !router.Equals(IPAddress.Any) &&
                                !router.Equals(IPAddress.IPv6Any) ? router.ToString() : "*";
                            hops.AppendLine($"{ttl,2}  {location}  {reply.Status}  {reply.RoundtripTime} ms");
                            output = hops.ToString();
                            if (reply.Status != IPStatus.Success) continue;
                            status = "success";
                            break;
                        }
                    }
                    break;
                case "tcp":
                case "tls":
                    using (var socket = new TcpClient())
                    {
                        await socket.ConnectAsync(host,port,ct);
                        if (operation == "tcp") { status = "open"; break; }
                        using var ssl = new SslStream(socket.GetStream(),false,(_, certificate, chain, errors) =>
                        {
                            if (certificate is not X509Certificate2 cert) return false;
                            var days = (int)Math.Floor((cert.NotAfter.ToUniversalTime() - DateTime.UtcNow).TotalDays);
                            if (errors != SslPolicyErrors.None) status = "notTrusted";
                            else if (days < 30) status = "expires";
                            pem = cert.ExportCertificatePem();
                            using var publicKey = cert.GetRSAPublicKey() as AsymmetricAlgorithm ?? cert.GetECDsaPublicKey();
                            var bits = publicKey == null ? "" : $" · {publicKey.KeySize} bit";
                            var san = cert.Extensions["2.5.29.17"]?.Format(false);
                            var issuers = chain?.ChainElements.Select(e => e.Certificate.Subject) ?? [];
                            output = $"{errors}\n{cert.Subject}\n{cert.Issuer}\n{san}\n{cert.NotBefore:u} – {cert.NotAfter:u} ({days} d)\n" +
                                $"{cert.SignatureAlgorithm.FriendlyName}{bits}\n{string.Join("\n",issuers)}\n{pem}";
                            return errors == SslPolicyErrors.None;
                        });
                        try
                        {
                            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                                {
                                TargetHost = serverName,
                                AllowTlsResume = false,
                                CertificateChainPolicy = new X509ChainPolicy
                                {
                                    DisableCertificateDownloads = true,
                                    ApplicationPolicy = { new Oid("1.3.6.1.5.5.7.3.1") }
                                }
                            },ct);
                            output = $"{ssl.SslProtocol} · {ssl.NegotiatedCipherSuite}\n{output}";
                        }
                        catch (System.Security.Authentication.AuthenticationException) { status = "notTrusted"; }
                    }
                    break;
                case "shaText":
                case "shaFile":
                    target = path == null ? "SHA-256" : Path.GetFileName(path);
                    if (path == null) output = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
                    else
                    {
                        deadline.CancelAfter(Timeout.Infinite);
                        await using var stream = File.OpenRead(path);
                        output = Convert.ToHexString(await SHA256.HashDataAsync(stream,ct));
                    }
                    if (!string.IsNullOrWhiteSpace(expected))
                    {
                        var digest = expected.Trim();
                        if (digest.Length != 64 || digest.Any(c => !Uri.IsHexDigit(c))) throw new InvalidDataException();
                        status = output.Equals(digest,StringComparison.OrdinalIgnoreCase) ? "equal" : "different";
                    }
                    break;
                case "compareFiles":
                case "compare":
                    target = "";
                    if (operation == "compareFiles")
                    {
                        var first = path ?? throw new InvalidDataException();
                        var second = options?.OtherFile ?? throw new InvalidDataException();
                        text = await ReadText(first,ct);
                        expected = await ReadText(second,ct);
                        target = $"{Path.GetFileName(first)} ↔ {Path.GetFileName(second)}";
                    }
                    var left = text.ReplaceLineEndings("\n").Split('\n');
                    var right = expected.ReplaceLineEndings("\n").Split('\n');
                    var diff = new StringBuilder();
                    for (var i = 0; i < Math.Max(left.Length,right.Length); i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var a = left.ElementAtOrDefault(i);
                        var b = right.ElementAtOrDefault(i);
                        string? Normalize(string? line) => options?.IgnoreSpaces == true && line != null
                            ? string.Concat(line.Where(c => !char.IsWhiteSpace(c))) : line;
                        if (Normalize(a) == Normalize(b)) continue;
                        if (a != null) diff.AppendLine($"{i+1} − {a}");
                        if (b != null) diff.AppendLine($"{i+1} + {b}");
                        if (diff.Length > 200000) throw new InvalidDataException();
                    }
                    output = diff.ToString();
                    status = output.Length == 0 ? "equal" : "different";
                    break;
                default: throw new InvalidDataException();
            }
        }
        catch (OperationCanceledException) { status = token.IsCancellationRequested ? "cancelled" : "timeoutError"; }
        catch (SocketException e) { status = e.SocketErrorCode == SocketError.ConnectionRefused ? "refused" : "unreachable"; }
        catch (TimeoutException) { status = "timeoutError"; }
        catch (DnsClient.DnsResponseException) { status = "dnsError"; }
        catch (PingException) { status = "unreachable"; }
        if (output.Length > 256000) throw new InvalidDataException();
        return new(operation,target,started,timer.ElapsedMilliseconds,status,output,pem);
    }

    private static async Task<string> ReadText(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        if (stream.Length > 256000) throw new IOException("tooLarge");
        var bytes = new byte[stream.Length];
        await stream.ReadExactlyAsync(bytes,token);
        var content = new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF');
        if (content.Contains('\0')) throw new InvalidDataException();
        return content;
    }
}
