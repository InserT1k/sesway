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
    string Status, string Text);

public static class Checks
{
    public static async Task<Result> Run(string operation, string host, int port, string text,
        string expected, string? path, CancellationToken token)
    {
        var started = DateTimeOffset.UtcNow;
        var timer = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(operation == "tls" ? 45 : 15));
        var ct = deadline.Token;
        string target = host;
        string status = "success";
        string output = "";
        if (operation is "dns" or "tcp" or "tls" or "ping")
        {
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown || host.Length > 255 || port is < 1 or > 65535)
                throw new InvalidDataException();
            if (operation is "tcp" or "tls") target = $"{host}:{port}";
        }
        try
        {
            switch (operation)
            {
                case "dns":
                    output = string.Join("\n", (await Dns.GetHostAddressesAsync(host,ct)).Select(ip => ip.ToString()));
                    break;
                case "ping":
                    using (var ping = new Ping())
                    {
                        var reply = await ping.SendPingAsync(host,TimeSpan.FromSeconds(5),cancellationToken:ct);
                        if (reply.Status != IPStatus.Success) status = "unreachable";
                        output = $"{reply.Status} · {reply.RoundtripTime} ms";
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
                            var san = cert.Extensions["2.5.29.17"]?.Format(false);
                            var issuers = chain?.ChainElements.Select(e => e.Certificate.Subject) ?? [];
                            output = $"{errors}\n{cert.Subject}\n{cert.Issuer}\n{san}\n{cert.NotBefore:u} – {cert.NotAfter:u} ({days} d)\n" +
                                $"{cert.SignatureAlgorithm.FriendlyName}\n{string.Join("\n",issuers)}\n{cert.ExportCertificatePem()}";
                            return errors == SslPolicyErrors.None;
                        });
                        try
                        {
                            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                                {
                                TargetHost = host,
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
                        status = output.Equals(expected.Trim(),StringComparison.OrdinalIgnoreCase) ? "equal" : "different";
                    break;
                case "compare":
                    target = "";
                    var left = text.ReplaceLineEndings("\n").Split('\n');
                    var right = expected.ReplaceLineEndings("\n").Split('\n');
                    var diff = new StringBuilder();
                    for (var i = 0; i < Math.Max(left.Length,right.Length); i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (left.ElementAtOrDefault(i) == right.ElementAtOrDefault(i)) continue;
                        diff.AppendLine($"{i+1} − {left.ElementAtOrDefault(i)}");
                        diff.AppendLine($"{i+1} + {right.ElementAtOrDefault(i)}");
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
        catch (PingException) { status = "unreachable"; }
        if (output.Length > 256000) throw new InvalidDataException();
        return new(operation,target,started,timer.ElapsedMilliseconds,status,output);
    }
}
