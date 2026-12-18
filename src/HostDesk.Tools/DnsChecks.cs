using System.Net;
using DnsClient;

namespace HostDesk.Tools;

internal static class DnsChecks
{
    public static async Task<(string Status, string Text)> Query(string host, CheckOptions? options, CancellationToken token)
    {
        var type = options?.DnsType;
        var server = options?.Resolver;
        if (string.IsNullOrWhiteSpace(type) && string.IsNullOrWhiteSpace(server))
        {
            var addresses = await Dns.GetHostAddressesAsync(host,token);
            return (addresses.Length == 0 ? "dnsNone" : "success",string.Join("\n",addresses.Select(ip => ip.ToString())));
        }
        if (type is not ("A" or "AAAA" or "CNAME" or "MX" or "TXT" or "NS" or "SRV" or "PTR"))
            throw new InvalidDataException();
        LookupClientOptions settings;
        if (string.IsNullOrWhiteSpace(server)) settings = new();
        else if (IPAddress.TryParse(server,out var ip)) settings = new(ip);
        else if (IPEndPoint.TryParse(server,out var endpoint) && endpoint.Port > 0) settings = new(endpoint);
        else throw new InvalidDataException();
        settings.UseCache = false;
        settings.Timeout = TimeSpan.FromSeconds(5);
        settings.Retries = 0;
        var lookup = new LookupClient(settings);
        IDnsQueryResponse response;
        if (type == "PTR")
        {
            if (!IPAddress.TryParse(host,out var address)) throw new InvalidDataException();
            response = await lookup.QueryReverseAsync(address,token);
        }
        else
        {
            response = await lookup.QueryAsync(host,Enum.Parse<QueryType>(type),QueryClass.IN,token);
        }
        var status = response.Header.ResponseCode == DnsHeaderResponseCode.NoError
            ? response.Answers.Count == 0 ? "dnsNone" : "success"
            : "dnsError";
        var summary = $"{response.NameServer.Address} · {type} · {response.Header.ResponseCode}";
        var records = response.Answers.Take(256).Select(record => $"{record} · TTL {record.InitialTimeToLive} s");
        return (status,summary + "\n" + string.Join("\n",records));
    }
}
