using System.Text;
using System.Text.RegularExpressions;

namespace Sesway.Linux;

// One FreeRDP client on a private pseudo-terminal. FreeRDP's command-line prompts (password,
// certificate decision, server policy) become Sesway dialogs; everything else it prints is
// dropped, so its log no longer floods the terminal Sesway was started from.
internal sealed record RdpPrompts(Func<string,string> Text, Func<string,Task<string?>> Secret,
    Func<string,string,string,string?,Task<bool>> Ask);

internal sealed partial class FreeRdpSession(RdpPrompts host, Pty terminal, string rdp, string file)
{
    // Writes the .rdp file (owner-only, removed within seconds) and starts the client on a
    // pseudo-terminal. The returned task ends when the client has exited and any error is shown.
    public static Task Start(string client, string rdp, string[] options, string folder, RdpPrompts prompts)
    {
        var file = Path.Combine(folder,Guid.NewGuid().ToString("N") + ".rdp");
        File.WriteAllText(file,rdp,new UTF8Encoding(false));
        File.SetUnixFileMode(file,UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Pty terminal;
        try { terminal = new Pty(client,[client,file, .. options],Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),200,50); }
        catch
        {
            File.Delete(file);
            throw;
        }
        return new FreeRdpSession(prompts,terminal,rdp,file).Run();
    }

    private readonly StringBuilder pending = new();
    private readonly Decoder decoder = new UTF8Encoding(false).GetDecoder();
    private string? failure;
    private bool canceled;
    private int asked;

    private async Task Run()
    {
        _ = Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ => Delete(),TaskScheduler.Default);
        try
        {
            var reading = terminal.Read(Receive,CancellationToken.None);
            await terminal.Exited;
            try { await reading; }
            catch (Exception) { }
        }
        catch (Exception) { }
        finally
        {
            Delete();
            terminal.Dispose();
        }
        if (canceled || failure is null or "ERRCONNECT_CONNECT_CANCELLED") return;
        await host.Ask(host.Text("rdpClientTitle"),Explain(failure),host.Text("close"),null);
    }

    private void Delete()
    {
        try { File.Delete(file); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private async Task Receive(byte[] chunk)
    {
        var characters = new char[decoder.GetCharCount(chunk,0,chunk.Length)];
        decoder.GetChars(chunk,0,chunk.Length,characters,0);
        pending.Append(characters);
        if (pending.Length > 65536) pending.Remove(0,pending.Length - 65536);
        var text = pending.ToString();
        foreach (Match match in ErrorCode().Matches(text)) failure = match.Value;
        var line = text[(text.LastIndexOf('\n') + 1)..].Trim();
        var prompt = Prompt(text,line);
        if (prompt == null) return;
        pending.Clear();
        if (++asked > 8)
        {
            Cancel();
            return;
        }
        var answer = await Answer(prompt,text);
        if (answer == null) Cancel();
        else terminal.Write(answer + "\n");
    }

    private static string? Prompt(string text, string line)
    {
        foreach (var name in new[] { "Password","GatewayPassword","Smartcard-Pin","Username","GatewayUsername","Domain","GatewayDomain" })
            if (line == name + ":") return name;
        if (line.EndsWith("(Y/T/N)",StringComparison.Ordinal)) return "certificate";
        if (text.Contains("agree to the terms of this policy (Y/N)",StringComparison.Ordinal)) return "policy";
        return null;
    }

    private async Task<string?> Answer(string prompt, string text)
    {
        switch (prompt)
        {
            case "Password":
                return await host.Secret(string.Format(host.Text("rdpClientPassword"),Field(rdp,"username:s:"),Field(rdp,"full address:s:")));
            case "GatewayPassword":
                return await host.Secret(string.Format(host.Text("rdpClientGateway"),Field(rdp,"gatewayhostname:s:")));
            case "Smartcard-Pin":
                return await host.Secret(host.Text("rdpClientPin"));
            case "Username":
            case "GatewayUsername":
                return Field(rdp,"username:s:");
            case "Domain":
            case "GatewayDomain":
                // The domain, if any, is already part of the user name in the .rdp file.
                return "";
            case "certificate":
                var changed = text.Contains("has changed!!!",StringComparison.Ordinal);
                var details = new StringBuilder(host.Text(changed ? "rdpClientChanged" : "rdpClientUnverified")).Append("\n\n");
                foreach (var (label,key) in new[] { ("Common Name:","rdpCertName"),("Issuer:","rdpIssuer"),("Thumbprint:","rdpFingerprint") })
                    if (Detail(text,label) is { } value) details.Append(host.Text(key)).Append(": ").Append(value).Append('\n');
                var trusted = await host.Ask(host.Text(changed ? "rdpChanged" : "rdpCertificate"),details.ToString().TrimEnd(),
                    host.Text("rdpClientTrust"),host.Text("cancel"));
                if (!trusted) canceled = true;
                return trusted ? "Y" : "N";
            case "policy":
                var message = string.Join("\n",Human(text).Where(l => !l.Contains("(Y/N)",StringComparison.Ordinal))).Trim();
                var agreed = await host.Ask(host.Text("rdpClientPolicy"),message,host.Text("rdpClientAgree"),host.Text("cancel"));
                if (!agreed) canceled = true;
                return agreed ? "Y" : "N";
        }
        return null;
    }

    private void Cancel()
    {
        canceled = true;
        terminal.Dispose();
    }

    private string Explain(string code) => code switch
    {
        "ERRCONNECT_LOGON_FAILURE" or "ERRCONNECT_WRONG_PASSWORD" or "ERRCONNECT_NO_OR_MISSING_CREDENTIALS" => host.Text("rdpClientLogon"),
        "ERRCONNECT_PASSWORD_EXPIRED" or "ERRCONNECT_PASSWORD_CERTAINLY_EXPIRED" or "ERRCONNECT_PASSWORD_MUST_CHANGE" => host.Text("rdpClientExpired"),
        "ERRCONNECT_DNS_NAME_NOT_FOUND" or "ERRCONNECT_DNS_ERROR" or "ERRCONNECT_CONNECT_FAILED"
            or "ERRCONNECT_CONNECT_TRANSPORT_FAILED" or "ERRCONNECT_CONNECT_UNDEFINED" => host.Text("rdpClientUnreachable"),
        _ => string.Format(host.Text("rdpClientFailed"),code)
    };

    // FreeRDP's log lines start with "[hh:mm:ss:mmm]"; the rest is text meant for a person.
    private static IEnumerable<string> Human(string text) =>
        text.Replace("\r","").Split('\n').Where(l => !LogLine().IsMatch(l));

    private static string? Detail(string text, string label) =>
        Human(text).Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(label,StringComparison.Ordinal))?[label.Length..].Trim();

    private static string Field(string rdp, string name) =>
        rdp.Split("\r\n").FirstOrDefault(l => l.StartsWith(name,StringComparison.Ordinal))?[name.Length..] ?? "";

    [GeneratedRegex(@"ERRCONNECT_[A-Z_]+")]
    private static partial Regex ErrorCode();

    [GeneratedRegex(@"^\s*\[\d\d:\d\d:\d\d:\d+\]")]
    private static partial Regex LogLine();
}
