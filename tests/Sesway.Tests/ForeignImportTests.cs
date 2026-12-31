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

    private const string Look = "#MobaFont%10%0%0%-1%15%236,236,236%30,30,30%180,180,192%0%-1%0%%xterm%-1%0%_Std_Colors_0_%80%24%0%1%-1%<none>%%0%0%-1%0#0#";

    [Fact]
    public void MobaXtermKeepsFoldersAccountsAndBastionsButNoPasswords()
    {
        var key = Path.Combine(Path.GetTempPath(), "ops.ppk");
        var preview = ForeignImport.MobaXterm(string.Join("\r\n",
            "[Misc]", "Fake=#109#0%misc.example.test%22%x%",
            "[Passwords]", "ssh22:ops@web.example.test=TOPSECRET",
            "[Credentials]", "corp=LAB\\admin:TOPSECRET",
            "[Bookmarks]", "SubRep=", "ImgNum=42",
            "desk=#128#5%10.0.0.5%5901%-1%-1%%%%%-1%0%0%%0%%1080%%" + Look + " #-1",
            "ubuntu=#105#14%Ubuntu-24.04%",
            "router=#98#1%10.0.0.1%23%admin%%2%%%%%0%0%%1080%%%0%-1%0" + Look + " #-1",
            "[Bookmarks_1]", "SubRep=Prod\\Web/EU", "ImgNum=41",
            $"web=#109#0%web.example.test%2222%ops%%-1%-1%%%%%0%0%0%{key}%%-1%0%0%0%%1080%%0%0%1%%0%%%%0%-1%-1%0{Look}first __DIEZE__1#-1",
            "gw=#109#0%gw.example.test%22%jump%%-1%-1%%%%%0%0%0%%%-1%0%0%0%%1080%" + Look + " #-1",
            "app=#109#0%10.1.0.2%22%<default>%%-1%-1%%gw.example.test%22%jump%0%0%0%%%-1%0%0%0%%1080%" + Look + " #-1",
            "deep=#109#0%10.1.0.3%22%ops%%-1%-1%uptime%gw.example.test__PIPE__10.1.0.9%22__PIPE__2200%jump__PIPE__hop%0%0%0%%__PIPE__%-1%0%0%5%%1080%" + Look + " #-1",
            "files=#140#7%sftp.example.test%2022%ops%-1%0%/srv%0%0%%0%%1080%%%%0" + Look + " #-1",
            "[Bookmarks_2]", "SubRep=Windows", "ImgNum=41",
            "dc=#91#4%dc.example.test%3389%[corp]%0%-1%0%-1%-1%0%11%-1%%%%%0%0%%-1%%-1%-1%0%-1%0%-1%0%0%0%0" + Look + " #-1",
            "web=#91#4%win.example.test%3390%CORP\\ops%0%0%0%0%-1%0%0%-1%%%%%0%0%%-1%rdgw.example.test%-1" + Look + " #-1"), "local");
        Profile Named(string name) => preview.Profiles.Single(p => p.Name == name);
        Assert.Equal(["desk", "ubuntu", "web", "gw", "app", "deep", "files", "dc", "web (2)", "bastion 10.1.0.9"],
            preview.Profiles.Select(p => p.Name));
        Assert.Equal(("", 5901, new Vnc(ViewOnly: true), ""), (Named("desk").User, Named("desk").Port, Named("desk").Vnc, Named("desk").Group));
        Assert.Equal(new WslOptions("Ubuntu-24.04"), Named("ubuntu").Wsl);
        var web = Named("web");
        Assert.Equal(("web.example.test", "ops", 2222, "key", "Prod/Web-EU"), (web.Host, web.User, web.Port, web.Auth, web.Group));
        Assert.Equal((key, "first #1 · MobaXterm: " + key), (web.KeyPath, web.Note));
        Assert.Equal(("local", "password"), (Named("app").User, Named("app").Auth));
        Assert.Equal(("/srv", 2022), (Named("files").Directory, Named("files").Port));
        Assert.Equal(("admin", new Rdp("LAB", "", "window", 1920, 1080)), (Named("dc").User, Named("dc").Rdp));
        Assert.Equal(("ops", 3390, new Rdp("CORP", "rdgw.example.test")), (Named("web (2)").User, Named("web (2)").Port, Named("web (2)").Rdp));
        // The bastion is the session that already leads there; an unknown hop becomes its own profile.
        var jumps = preview.Profiles.Select(p => p.Name).Zip(preview.Jumps!).ToDictionary();
        Assert.Equal(("gw", "bastion 10.1.0.9", "gw", null), (jumps["app"], jumps["deep"], jumps["bastion 10.1.0.9"], jumps["gw"]));
        Assert.Equal(("hop", 2200), (Named("bastion 10.1.0.9").User, Named("bastion 10.1.0.9").Port));
        Assert.Equal(["router · Telnet", "deep · startup command", "deep · proxy"], preview.Warnings);
        Assert.DoesNotContain("TOPSECRET", System.Text.Json.JsonSerializer.Serialize(preview));

        // Key paths are kept only when the operator asks for it.
        var add = preview.Profiles.Select(_ => "add").ToArray();
        var plain = ProfileExchange.Merge(new Workspace(), preview.Profiles, add, preview.Jumps);
        Assert.All(plain.Profiles, p => Assert.Equal("", p.KeyPath));
        var kept = ProfileExchange.Merge(new Workspace(), preview.Profiles, add, preview.Jumps, true);
        Assert.Equal(key, kept.Profiles.Single(p => p.Name == "web").KeyPath);
        Assert.Equal(kept.Profiles.Single(p => p.Name == "gw").Id, kept.Profiles.Single(p => p.Name == "app").Via);
    }

    [Fact]
    public void MobaXtermReadsAnsiFilesSingleSessionsAndForeignKeyPaths()
    {
        var file = Path.GetTempFileName();
        try
        {
            var ansi = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(1251)!;
            File.WriteAllBytes(file, ansi.GetBytes("Сервер= #109#0%a.example.test%22%ops%%-1%-1%%%%%0%0%0%\\\\share\\k.ppk%" + Look + " #-1"));
            var text = ForeignImport.ReadAnsiText(file);
            // The name depends on the code page of this Windows, the rest does not.
            var profile = Assert.Single(ForeignImport.MobaXterm(text, "local").Profiles);
            if (!OperatingSystem.IsWindows()) Assert.Equal("Сервер", profile.Name);
            Assert.Equal(("a.example.test", "key", "", @"MobaXterm: \\share\k.ppk"), (profile.Host, profile.Auth, profile.KeyPath, profile.Note));
            File.WriteAllText(file, "[Bookmarks]\nSubRep=\nСервер=#109#0%a.example.test%22%ops%" + Look + " #-1");
            Assert.Equal("Сервер", ForeignImport.MobaXterm(ForeignImport.ReadAnsiText(file), "local").Profiles.Single().Name);
        }
        finally { File.Delete(file); }
        Assert.Empty(ForeignImport.MobaXterm("[Bookmarks]\nSubRep=\nImgNum=42\n", "local").Profiles);
        Assert.Throws<InvalidDataException>(() => ForeignImport.MobaXterm("hello\n[Other]\na=b", "local"));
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
