using Sesway.Core;
using Xunit;
using System.Text;

namespace Sesway.Tests;

public class ExchangeTests
{
    [Fact]
    public void RdpWarningModeNeverUsesOrStoresVaultPasswords()
    {
        var secret = Guid.NewGuid().ToString();
        var saved = RdpCredential.Stored(secret);
        Assert.Equal(1u,saved.AuthenticationLevel);
        Assert.False(saved.Remember);
        var pending = RdpCredential.Entered(secret,true,false);
        Assert.Equal(1u,pending.AuthenticationLevel);
        Assert.True(pending.Remember);
        foreach (var credential in new[] { RdpCredential.Entered(secret,false,false),
            RdpCredential.Entered(secret,true,true), RdpCredential.Entered(secret,false,true) })
        {
            Assert.Equal(2u,credential.AuthenticationLevel);
            Assert.False(credential.Remember);
            Assert.DoesNotContain(secret,credential.ToString()!);
        }
        Assert.False(RdpCredential.Entered("",true,false).Remember);
        // A trusted chain keeps Windows strict. A private certificate handed to Windows uses the
        // level where Windows honours that record, and the control refuses any warning itself.
        var verified = RdpCredential.Entered(secret,false,true,true);
        Assert.Equal(1u,verified.AuthenticationLevel);
        Assert.False(verified.Guarded);
        foreach (var guarded in new[] { RdpCredential.Stored(secret,true), RdpCredential.Entered(secret,true,false,false,true) })
        {
            Assert.Equal(2u,guarded.AuthenticationLevel);
            Assert.True(guarded.Guarded);
        }
        foreach (var stored in new[] { saved, pending, verified }) Assert.True(stored.CredSsp);
        // Sign-in on the server screen: nothing is passed or remembered, and NLA is off.
        var onServer = RdpCredential.OnServer();
        Assert.False(onServer.CredSsp);
        Assert.Equal("",onServer.Password);
        Assert.False(onServer.Remember);
        Assert.Equal(2u,onServer.AuthenticationLevel);
        Assert.Equal(1u,RdpCredential.OnServer(true).AuthenticationLevel);
        Assert.True(RdpCredential.OnServer(false,true).Guarded);
    }

    [Fact]
    public void RdpWindowsTrustUsesTheHostNameOnly()
    {
        Assert.Equal("desktop.example.test",Rdp.WindowsServerKey(" Desktop.Example.Test "));
        Assert.Equal("192.0.2.10",Rdp.WindowsServerKey("192.0.2.10"));
        foreach (var bad in new[] { "", "a\\b", "a/b", "a*", "a\nb" })
            Assert.Throws<InvalidDataException>(() => Rdp.WindowsServerKey(bad));
    }

    [Fact]
    public void RdpAcceptsQualifiedAccountsWithoutDuplicatingTheDomain()
    {
        var rdp = new Rdp(Domain:"LAB");
        Assert.Equal(("LAB","tester"),rdp.Identity("tester"));
        Assert.Equal(("LAB","tester"),rdp.Identity(@"LAB\tester"));
        Assert.Equal(("","tester@example.test"),rdp.Identity("tester@example.test"));
        Assert.Equal((".","local"),new Rdp().Identity(@".\local"));
        Assert.Throws<InvalidDataException>(() => rdp.Identity(@"OTHER\tester"));
        var profile = new Profile("QA","localhost",@"LAB\tester",3391,Rdp:rdp);
        Assert.Contains("username:s:LAB\\tester\r\n",rdp.Render(profile));
    }

    [Fact]
    public void LocalIncludesAreOrderedAndCyclesFailClosed()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var config = Path.Combine(dir.FullName,"config");
            File.WriteAllText(config,"Include *.conf\nHost *\n  User test");
            File.WriteAllText(Path.Combine(dir.FullName,"a.conf"),"Host first.example.test");
            Assert.Equal("test",OpenSshConfig.Parse(OpenSshFiles.Expand(config),"local").Profiles.Single().User);
            File.WriteAllText(config,"Include config");
            Assert.Throws<InvalidDataException>(() => OpenSshFiles.Expand(config));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void WildcardsUseFirstMatchingValueAndDoNotCreateProfiles()
    {
        var preview = OpenSshConfig.Parse("""
            Host web-01
              HostName web-01.example.test
              User engineer
              IdentityFile ~/.ssh/test
            Host web-* !web-02
              Port 2222
            Host web-02
            Host *
              User default
              Port 22
              ForwardAgent yes
              ConnectTimeout 7
              ServerAliveInterval 12
              ProxyCommand ignored
            """, "local");
        Assert.Equal(2,preview.Profiles.Length);
        var web = preview.Profiles.Single(p => p.Name == "web-01");
        Assert.Equal(("engineer",2222,"key",7,12),(web.User, web.Port, web.Auth, web.Timeout, web.KeepAlive));
        Assert.Equal(22,preview.Profiles.Single(p => p.Name == "web-02").Port);
        Assert.Equal(2,preview.Warnings.Length);
    }

    [Fact]
    public void ExchangeIgnoresSecretFieldsAndPreservesLocalIdsOnReplace()
    {
        var import = ProfileExchange.Parse("""
            {"version":1,"profiles":[{"name":"Test","user":"test","host":"example.test",
              "password":"forbidden","passphrase":"forbidden","privateKey":"forbidden","identityFile":"forbidden"}]}
            """);
        var workspace = ProfileExchange.Merge(new Workspace(),import.Profiles,["add"]);
        var updated = ProfileExchange.Merge(workspace,import.Profiles,["replace"]);
        Assert.Equal(workspace.Profiles.Single().Id,updated.Profiles.Single().Id);
        var json = Encoding.UTF8.GetString(ProfileExchange.Export(updated));
        Assert.DoesNotContain("forbidden",json);
        Assert.Equal(updated.Profiles.Single(),ProfileExchange.Parse(json).Profiles.Single());
        Assert.Throws<InvalidOperationException>(() => ProfileExchange.Merge(workspace,import.Profiles,["add"]));
    }

    [Fact]
    public void PortableProfilesCannotEnableRiskyOptionsEvenWhenReplacing()
    {
        var original = new Profile("Lab","localhost","tester",3389,Id:Guid.NewGuid(),
            Rdp:new Rdp(Domain:"LAB",Drives:true,Clipboard:true,Admin:true));
        var ssh = new Profile("SSH","localhost","tester",Legacy:true);
        var reuse = new Profile("Login","localhost","tester",Sudo:"ssh");
        var workspace = new Workspace { Profiles=[original] };
        var incoming = new[] {original,ssh,reuse};
        var untrusted = System.Text.Json.JsonSerializer.Serialize(new ProfileExchange(1,incoming),Store.Json);
        var preview = ProfileExchange.Parse(untrusted);
        var merged = ProfileExchange.Merge(workspace,incoming,["replace","add","add"]);
        foreach (var profiles in new[]{preview.Profiles,merged.Profiles})
        {
            Assert.Equal(new Rdp(Domain:"LAB"),profiles.Single(p => p.Name=="Lab").Rdp);
            Assert.False(profiles.Single(p => p.Name=="SSH").Legacy);
            Assert.Equal("auto",profiles.Single(p => p.Name=="Login").Sudo);
        }
        Assert.Equal(original.Id,merged.Profiles.Single(p => p.Name=="Lab").Id);
        Assert.True(workspace.Profiles.Single().Rdp!.Drives);
        var exported = System.Text.Json.JsonSerializer.Deserialize<ProfileExchange>(ProfileExchange.Export(workspace),Store.Json)!;
        Assert.Equal(new Rdp(Domain:"LAB"),exported.Profiles.Single().Rdp);
    }

    [Fact]
    public void PowerShellRestrictsSessionArguments()
    {
        var ps = new PowerShellOptions(Remote:true,Configuration:"Test.Endpoint");
        var p = new Profile("test","example.test","PowerShell",5986, PowerShell:ps);
        Assert.Contains("-UseSSL",ps.Arguments(p).Last());
        Assert.Throws<InvalidDataException>(() => ps.Arguments(p with { Host = "host'; cmd" }));
        Assert.Throws<InvalidDataException>(() => (ps with { Configuration = "x; cmd" }).Arguments(p));
        Assert.Equal(["-NoLogo"],new PowerShellOptions().Arguments(p));
    }

    [Fact]
    public void RdpRejectsExtraDirectivesAndDisablesRedirection()
    {
        var p = new Profile("test","example.test","engineer",3389,Rdp:new Rdp());
        var output = p.Rdp!.Render(p);
        Assert.Contains("authentication level:i:1\r\n",output);
        Assert.Contains("enablecredsspsupport:i:1\r\n",output);
        Assert.Contains("redirectclipboard:i:0",output);
        Assert.Contains("drivestoredirect:s:\r\n",output);
        Assert.DoesNotContain("password",output);
        Assert.Throws<InvalidDataException>(() => p.Rdp.Render(p with { User = "test\r\nredirectclipboard:i:1" }));
    }
}
