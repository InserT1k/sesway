using Sesway.Core;
using Xunit;

namespace Sesway.Tests;

public class ForeignImportTests
{
    [Fact]
    public void PuttySessionsBecomeSshProfilesWithoutTelnetOrDefaults()
    {
        var key = Path.Combine(Path.GetTempPath(), "web.ppk");
        var preview = ForeignImport.Putty([
            ("Default%20Settings", new Dictionary<string,object> { ["HostName"] = "" }),
            ("web%2001", new Dictionary<string,object> { ["HostName"] = "deploy@web01.example.test", ["PortNumber"] = 2222,
                ["Protocol"] = "ssh", ["PublicKeyFile"] = key, ["PingIntervalSecs"] = 0 }),
            ("router", new Dictionary<string,object> { ["HostName"] = "10.0.0.1", ["Protocol"] = "telnet" }),
            ("db", new Dictionary<string,object> { ["HostName"] = "db.example.test", ["UserName"] = "dba", ["ProxyMethod"] = 5 })
        ], "local");
        Assert.Equal(["web 01", "db"], preview.Profiles.Select(p => p.Name));
        var web = preview.Profiles[0];
        Assert.Equal(("web01.example.test", "deploy", 2222, "key", 0), (web.Host, web.User, web.Port, web.Auth, web.KeepAlive));
        Assert.Equal(key, web.KeyPath);
        Assert.Equal(("dba", "password", ""), (preview.Profiles[1].User, preview.Profiles[1].Auth, preview.Profiles[1].KeyPath));
        Assert.Contains("router · telnet", preview.Warnings);
        Assert.Contains("db · proxy", preview.Warnings);
    }

    [Fact]
    public void MremotengKeepsFoldersInheritsAccountsAndNeverRedirects()
    {
        var preview = ForeignImport.MRemoteNg("""
            <?xml version="1.0" encoding="utf-8"?>
            <mrng:Connections xmlns:mrng="http://mremoteng.org" Name="Connections" FullFileEncryption="false" ConfVersion="2.6">
              <Node Name="Prod" Type="Container" Username="ops" Domain="CORP" Protocol="RDP" Port="3389">
                <Node Name="dc1" Type="Connection" Hostname="dc1.corp.test" Protocol="RDP" Port="3389" Password="c2VjcmV0"
                  InheritUsername="true" InheritDomain="true" RedirectDiskDrives="true" RedirectClipboard="true"
                  ConnectToConsole="true" Resolution="1600x900" Descr="Domain controller" />
                <Node Name="web/1" Type="Container">
                  <Node Name="web" Type="Connection" Hostname="web.corp.test" Protocol="SSH2" Port="2200" Username="deploy" />
                  <Node Name="web" Type="Connection" Hostname="web2.corp.test" Protocol="SSH2" Port="22" Username="deploy" />
                  <Node Name="cam" Type="Connection" Hostname="cam.corp.test" Protocol="VNC" />
                </Node>
              </Node>
            </mrng:Connections>
            """, "local");
        var dc = preview.Profiles[0];
        Assert.Equal(("dc1", "ops", "Prod", "Domain controller"), (dc.Name, dc.User, dc.Group, dc.Note));
        Assert.Equal(new Rdp("CORP", "", "window", 1600, 900), dc.Rdp);
        Assert.Equal(["web", "web (2)", "cam"], preview.Profiles.Skip(1).Select(p => p.Name));
        Assert.All(preview.Profiles.Skip(1), p => Assert.Equal("Prod/web-1", p.Group));
        Assert.Null(preview.Profiles[1].Rdp);
        Assert.Equal(2200, preview.Profiles[1].Port);
        // VNC servers usually ask only for a password: no account is made up for them.
        var cam = preview.Profiles[3];
        Assert.Equal(("", 5900, new Vnc()), (cam.User, cam.Port, cam.Vnc));
        Assert.Empty(preview.Warnings);
        Assert.Throws<InvalidOperationException>(() => ForeignImport.MRemoteNg(
            """<Connections FullFileEncryption="true">AAAA</Connections>""", "local"));
        Assert.Throws<InvalidDataException>(() => ForeignImport.MRemoteNg(
            """<!DOCTYPE x [<!ENTITY e SYSTEM "file:///c:/windows/win.ini">]><Connections>&e;</Connections>""", "local"));
    }

    [Fact]
    public void RdcmanReadsBothSchemasAndInheritedCredentials()
    {
        var modern = ForeignImport.Rdcman("""
            <RDCMan programVersion="2.7" schemaVersion="3">
              <file>
                <properties><name>Lab</name></properties>
                <logonCredentials inherit="None"><userName>admin</userName><password>x</password><domain>LAB</domain></logonCredentials>
                <group>
                  <properties><name>Servers</name></properties>
                  <server>
                    <properties><name>app01.lab.test</name><displayName>App 01</displayName><comment>first</comment></properties>
                    <connectionSettings inherit="None"><port>3390</port></connectionSettings>
                    <gatewaySettings inherit="None"><enabled>True</enabled><hostName>gw.lab.test</hostName></gatewaySettings>
                  </server>
                  <server>
                    <properties><name>app02.lab.test</name></properties>
                    <logonCredentials inherit="None"><userName>other</userName><domain>LAB</domain></logonCredentials>
                  </server>
                </group>
              </file>
            </RDCMan>
            """, "local");
        Assert.Equal(["App 01", "app02.lab.test"], modern.Profiles.Select(p => p.Name));
        var first = modern.Profiles[0];
        Assert.Equal(("app01.lab.test", "admin", 3390, "Servers", "first"), (first.Host, first.User, first.Port, first.Group, first.Note));
        Assert.Equal(("LAB", "gw.lab.test"), (first.Rdp!.Domain, first.Rdp.Gateway));
        Assert.Equal(("other", 3389, ""), (modern.Profiles[1].User, modern.Profiles[1].Port, modern.Profiles[1].Rdp!.Gateway));

        var legacy = ForeignImport.Rdcman("""
            <RDCMan schemaVersion="1"><file><properties><name>Old</name></properties>
              <group><properties><name>Branch</name></properties>
                <server><name>old01.test</name><displayName>Old 01</displayName><comment /></server>
              </group></file></RDCMan>
            """, "local");
        Assert.Equal(("Old 01", "old01.test", "local", "Branch"),
            (legacy.Profiles[0].Name, legacy.Profiles[0].Host, legacy.Profiles[0].User, legacy.Profiles[0].Group));
    }

    [Fact]
    public void RdpFilesKeepAddressAccountAndWindowButDropRedirection()
    {
        var preview = ForeignImport.RdpFiles([
            ("finance", "full address:s:fin.example.test:3391\r\nusername:s:CORP\\anna\r\nscreen mode id:i:1\r\n" +
                "desktopwidth:i:1440\r\ndesktopheight:i:900\r\ndrivestoredirect:s:*\r\nredirectclipboard:i:1\r\n" +
                "gatewayhostname:s:rdg.example.test\r\ngatewayusagemethod:i:1\r\n"),
            ("v6", "full address:s:[fd00::5]:3389\r\nuse multimon:i:1\r\n"),
            ("broken", "username:s:x\r\n")
        ], "local");
        var finance = preview.Profiles[0];
        Assert.Equal(("fin.example.test", 3391, "anna", "RDP"), (finance.Host, finance.Port, finance.User, finance.Group));
        Assert.Equal(new Rdp("CORP", "rdg.example.test", "window", 1440, 900), finance.Rdp);
        Assert.Equal(("fd00::5", "multi", "local"), (preview.Profiles[1].Host, preview.Profiles[1].Rdp!.Screen, preview.Profiles[1].User));
        Assert.Contains("broken · ⚠", preview.Warnings);
    }

    [Fact]
    public void ProxyJumpLinksImportedProfilesAndChains()
    {
        var preview = OpenSshConfig.Parse("""
            Host edge
              HostName edge.example.test
            Host inner
              HostName inner.example.test
            Host app
              HostName app.internal
              ProxyJump edge,inner
            Host db
              HostName db.internal
              ProxyJump inner
            Host lost
              HostName lost.internal
              ProxyJump admin@elsewhere:2222
            """, "local");
        var jumps = preview.Profiles.Select(p => p.Name).Zip(preview.Jumps!).ToDictionary();
        Assert.Equal("inner", jumps["app"]);
        Assert.Equal("edge", jumps["inner"]);
        Assert.Equal("inner", jumps["db"]);
        Assert.Null(jumps["edge"]);
        Assert.Null(jumps["lost"]);
        Assert.Contains("lost · ProxyJump admin@elsewhere:2222", preview.Warnings);

        var names = preview.Profiles.Select(p => p.Name).ToArray();
        var merged = ProfileExchange.Merge(new Workspace(), preview.Profiles,
            names.Select(_ => "add").ToArray(), preview.Jumps);
        Profile Named(string name) => merged.Profiles.Single(p => p.Name == name);
        Assert.Equal(Named("inner").Id, Named("app").Via);
        Assert.Equal(Named("edge").Id, Named("inner").Via);
        Assert.Null(Named("edge").Via);

        // A loop is never stored.
        var loop = ProfileExchange.Merge(new Workspace(), [new("a", "a.test", "u"), new("b", "b.test", "u")],
            ["add", "add"], ["b", "a"]);
        Assert.Contains(loop.Profiles, p => p.Via == null);
    }

    [Fact]
    public void ReleaseNoticeOnlyAcceptsPublishedReleasesOfThisRepository()
    {
        var release = Release.Parse("""{"tag_name":"v0.12.0","html_url":"https://github.com/InserT1k/sesway/releases/tag/v0.12.0","draft":false,"prerelease":false}""");
        Assert.Equal(new Release("0.12.0", "https://github.com/InserT1k/sesway/releases/tag/v0.12.0"), release);
        Assert.Null(Release.Parse("""{"tag_name":"v0.12.0","html_url":"https://github.com/InserT1k/sesway/releases/tag/v0.12.0","prerelease":true}"""));
        Assert.Null(Release.Parse("""{"tag_name":"v0.12.0","html_url":"https://evil.test/InserT1k/sesway/releases/tag/v0.12.0"}"""));
        Assert.Null(Release.Parse("""{"tag_name":"v0.12.0","html_url":"https://github.com/InserT1k/sesway/releases/../../other"}"""));
        Assert.Null(Release.Parse("""{"tag_name":"latest; rm","html_url":"https://github.com/InserT1k/sesway/releases/tag/x"}"""));
        Assert.Null(Release.Parse("not json"));
        Assert.Throws<UnauthorizedAccessException>(() => new Policy(DisableUpdates: true).Check("releaseCheck"));
    }
}
