using Sesway.Core;
using Xunit;

namespace Sesway.Tests;

public sealed class WorkspaceTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private static readonly Profile Profile = new("Web", "web-01.example.test", "engineer");
    private static readonly HostKey Key = new("ssh-ed25519", "SHA256:fixture", "test", DateTimeOffset.UtcNow);

    [Fact]
    public void SudoIsBoundToUserHostKeyAndRouteAcrossRotation()
    {
        var profile = Profile with {Id=Guid.NewGuid(), Auth="key"};
        var master = Guid.NewGuid().ToString();
        byte[] secret = System.Text.Encoding.UTF8.GetBytes(Guid.NewGuid().ToString());
        using var safe = new PasswordSafe(root.FullName,b => b.ToArray(),b => b.ToArray());
        safe.Configure("",master);
        safe.SaveSudo(profile,Key.Sha256,secret);
        safe.Save(profile,Guid.NewGuid().ToString());
        Assert.Equal(secret,safe.ReadSudo(profile,Key.Sha256));
        Assert.Null(safe.ReadSudo(profile with {Via=Guid.NewGuid()},Key.Sha256));
        Assert.Null(safe.ReadSudo(profile with {User="other"},Key.Sha256));
        Assert.Null(safe.ReadSudo(profile,"other"));
        Assert.Throws<InvalidDataException>(() => safe.SaveSudo(profile,Key.Sha256,[10]));
        Assert.Throws<InvalidDataException>(() => safe.SaveSudo(profile,"",secret));
        var rotated = Guid.NewGuid().ToString();
        safe.Configure(master,rotated);
        safe.Dispose();
        Assert.Null(safe.ReadSudo(profile,Key.Sha256));
        safe.Unlock(rotated);
        Assert.Equal(secret,safe.ReadSudo(profile,Key.Sha256));
        safe.Remove(profile.Id,sudoOnly:true);
        Assert.NotNull(safe.Read(profile));
        Assert.Empty(safe.SavedSudo());
    }

    [Fact]
    public void SettingsBackupAuthenticatesTheEntireWorkspace()
    {
        var password = Guid.NewGuid().ToString();
        var source = new Workspace().Upsert(Profile);
        var data = SettingsBackup.Export(source,password);
        Assert.DoesNotContain(Profile.Host,System.Text.Encoding.UTF8.GetString(data));
        Assert.Equal(source.Profiles.Single(),SettingsBackup.Import(data,password).Profiles.Single());
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => SettingsBackup.Import(data,Guid.NewGuid().ToString()));
        data[^1] ^= 1;
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => SettingsBackup.Import(data,password));
        Assert.Throws<InvalidDataException>(() => SettingsBackup.Import([],password));
        Assert.Throws<InvalidDataException>(() => SettingsBackup.Export(source,""));
    }

    [Fact]
    public void UnlockTicketExpiresOnMasterRotation()
    {
        using var safe = new PasswordSafe(root.FullName,b => b.ToArray(),b => b.ToArray());
        var password = Guid.NewGuid().ToString();
        safe.Configure("",password);
        var ticket = safe.Suspend()!;
        Assert.True(safe.Locked);
        Assert.Null(safe.Suspend());
        safe.Resume(ticket);
        Assert.False(safe.Locked);
        safe.Configure(password,Guid.NewGuid().ToString());
        safe.Dispose();
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => safe.Resume(ticket));
        Assert.True(safe.Locked);
    }

    [Fact]
    public void MovingParentPreservesNestedProfileAndRejectsCycles()
    {
        var source = new Workspace().Folder("","East").Folder("","East/DB").Upsert(Profile with {Group="East/DB"});
        var moved = source.Folder("East","West");
        Assert.Equal("West/DB",moved.Profiles.Single().Group);
        Assert.Contains("West/DB",moved.Folders);
        Assert.Throws<InvalidDataException>(() => moved.Folder("West","West/A"));
        Assert.Throws<InvalidDataException>(() => moved.Folder("","A//B"));
    }

    [Fact]
    public void LanguageFollowsInstallerThenWindowsThenSettings()
    {
        var ukrainian = System.Globalization.CultureInfo.GetCultureInfo("uk-UA");
        var german = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        Assert.Equal("uk", InterfaceLanguage.Initial(null, ukrainian));
        Assert.Equal("en", InterfaceLanguage.Initial("auto", german));
        Assert.Equal("en", InterfaceLanguage.Initial("en", ukrainian));
        Assert.Equal("uk", InterfaceLanguage.Initial("uk", german));
        Assert.Equal("en", InterfaceLanguage.Initial("fr", german));
        Assert.Equal("en", InterfaceLanguage.FromInstaller("en", null));
        Assert.Equal("uk", InterfaceLanguage.FromInstaller("uk", "en"));
        Assert.Null(InterfaceLanguage.FromInstaller("en", "en"));
        Assert.Null(InterfaceLanguage.FromInstaller("auto", null));
        Assert.Null(InterfaceLanguage.FromInstaller(null, "uk"));

        var store = new Store(root.FullName, language:"en");
        store.Load(() => false);
        Assert.Equal("en", store.Current.Language);
        store.Update(w => w with { Language = "uk" });
        var reopened = new Store(root.FullName, language:"en");
        reopened.Load(() => false);
        Assert.Equal("uk", reopened.Current.Language);
        Assert.Equal("uk", new Store(root.FullName, language:"xx").Current.Language);
    }

    [Fact]
    public void BackupRestoresLastGoodStateOnlyWithConsent()
    {
        var store = new Store(root.FullName);
        store.Load(() => false);
        var profile = store.Update(w => w.Upsert(Profile)).Profiles.Single();
        store.Update(w => w.Remove(profile.Id));
        var path = Path.Combine(root.FullName, "workspace.json");
        File.WriteAllText(path, "{");
        var reopened = new Store(root.FullName);
        Assert.Throws<OperationCanceledException>(() => reopened.Load(() => false));
        Assert.Equal("{", File.ReadAllText(path));
        reopened.Load(() => true);
        Assert.Equal(profile, reopened.Current.Profiles.Single());
        Assert.Single(root.GetFiles("*.bad-*"));
    }

    [Fact]
    public void UnknownVersionCannotBeOverwritten()
    {
        var path = Path.Combine(root.FullName, "workspace.json");
        File.WriteAllText(path, """{"version":2}""");
        Assert.Throws<NotSupportedException>(() => new Store(root.FullName).Load(() => true));
        Assert.Equal("""{"version":2}""", File.ReadAllText(path));
    }

    [Fact]
    public void OldTrustDecisionCannotReplaceNewPin()
    {
        var store = new Store(root.FullName);
        store.Load(() => false);
        var address = Profile.Endpoint;
        var next = Key with { Sha256 = "SHA256:new" };
        Assert.True(store.Verify(address, Key, _ => Trust.Once, () => { }));
        Assert.Empty(store.Current.Hosts);
        Assert.True(store.Verify(address, Key, _ => Trust.Save, () => { }));
        Assert.False(store.Verify(address, next, _ => Trust.Once, () => { }));
        Assert.False(store.Verify(address, next, _ => Trust.Save, () => { }));
        Assert.Throws<InvalidOperationException>(() => store.Verify(address, next, _ =>
        {
            store.Update(w => w with { Hosts = [] });
            return Trust.Replace;
        }, () => { }));
        Assert.Empty(store.Current.Hosts);
    }

    [Fact]
    public void InvalidOrDuplicateProfileDoesNotReplaceExistingData()
    {
        var store = new Store(root.FullName);
        store.Load(() => false);
        store.Update(w => w.Upsert(Profile));
        Assert.Throws<InvalidOperationException>(() => store.Update(w => w.Upsert(Profile with { Name = "web" })));
        Assert.Throws<InvalidDataException>(() => store.Update(w => w.Upsert(Profile with { Port = 65536 })));
        Assert.Single(store.Current.Profiles);
    }

    [Theory]
    [InlineData("../file")]
    [InlineData("..\\file")]
    [InlineData("NUL.txt")]
    [InlineData("COM¹.zip")]
    [InlineData("aux .txt")]
    [InlineData("a:b")]
    [InlineData("log.")]
    [InlineData("log ")]
    [InlineData("bad\u202efdp.exe")]
    [InlineData("")]
    public void RejectUnsafeWindowsNames(string name) => Assert.False(SafeName.Valid(name));

    [Theory]
    [InlineData("a:b.txt","a_b.txt")]
    [InlineData("CON","_CON")]
    [InlineData("dots...","dots")]
    [InlineData("Звіт.log","Звіт.log")]
    public void CleanServerNames(string name,string expected) => Assert.Equal(expected,SafeName.Clean(name));

    [Fact]
    public void NumberNamesBeforeTheExtension()
    {
        Assert.Equal("report (1).txt",SafeName.Numbered("report.txt",1));
        Assert.Equal(".env (2)",SafeName.Numbered(".env",2));
        Assert.True(SafeName.Numbered(new string('x',250)+".txt",1).Length <= 255);
    }

    [Theory]
    [InlineData("scan.PDF",true)]
    [InlineData("setup.exe",false)]
    [InlineData("page.html",false)]
    [InlineData("macro.docm",false)]
    [InlineData("photo.png.lnk",false)]
    public void OpenOnlyPassiveFiles(string name,bool expected) => Assert.Equal(expected,SafeName.Openable(name));

    [Fact]
    public void AcceptUnicodeName() => Assert.True(SafeName.Valid("Звіт 01.log"));

    [Fact]
    public void RegistryOverridesPolicyFileEvenWhenExplicitlyFalse()
    {
        var policy = Policy.Resolve(new() { ["DisableRdp"] = true, ["DisableTools"] = true },
            new() { ["DisableRdp"] = false, ["DisablePowerShell"] = true });
        policy.Check("rdp");
        policy.Check("connect",Profile);
        Assert.Throws<UnauthorizedAccessException>(() => policy.Check("check"));
        Assert.Throws<UnauthorizedAccessException>(() =>
            policy.Check("connect",Profile with { PowerShell = new PowerShellOptions() }));
    }

    [Fact]
    public void VncProfilesNeedNoUserCanUseAnSshRouteAndNeverKeepPasswords()
    {
        var vnc = new Profile("Lab desktop","lab.example.test","",5900,Id: Guid.NewGuid(),Vnc: new Vnc(Clipboard: true));
        vnc.Validate();
        (vnc with { Via = Guid.NewGuid() }).Validate();
        Assert.True(vnc.RemoteScreen);
        foreach (var bad in new[] { vnc with { Vnc = new Vnc(Scale: "zoom") }, vnc with { Vnc = new Vnc(Quality: "best") },
            vnc with { Rdp = new Rdp() }, vnc with { Auth = "key" }, vnc with { Legacy = true }, vnc with { StartupCommand = "id" },
            vnc with { PowerShell = new PowerShellOptions() }, vnc with { Vnc = null } })
            Assert.Throws<InvalidDataException>(bad.Validate);
        using var safe = new PasswordSafe(root.FullName,b => b.ToArray(),b => b.ToArray());
        safe.Configure("",Guid.NewGuid().ToString());
        Assert.Throws<InvalidDataException>(() => safe.Save(vnc,"secret"));
        Assert.Throws<InvalidDataException>(() => safe.SaveSudo(vnc,Key.Sha256,[1]));
        // Exchanged profiles never bring clipboard sharing along.
        var exchanged = ProfileExchange.Parse(System.Text.Encoding.UTF8.GetString(
            ProfileExchange.Export(new Workspace { Profiles = [vnc] })));
        Assert.Equal(new Vnc(), exchanged.Profiles.Single().Vnc);
        var policy = Policy.Resolve(new() { ["DisableVnc"] = true },new());
        Assert.Throws<UnauthorizedAccessException>(() => policy.Check("vnc"));
        policy.Check("rdp");
    }

    [Fact]
    public async Task VncLinkCarriesBytesInOrderBothWays()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var peer = await listener.AcceptTcpClientAsync();
            var stream = peer.GetStream();
            await stream.WriteAsync("RFB 003.008\n"u8.ToArray());
            var buffer = new byte[64];
            var seen = new List<byte>();
            while (seen.Count < 30)
            {
                var read = await stream.ReadAsync(buffer);
                if (read == 0) break;
                seen.AddRange(buffer[..read]);
            }
            return seen.ToArray();
        });
        using var link = await VncLink.Connect("127.0.0.1",port,5,CancellationToken.None);
        var received = new List<byte>();
        var greeting = new TaskCompletionSource();
        var run = link.Run(bytes => { received.AddRange(bytes); if (received.Count >= 12) greeting.TrySetResult(); return Task.CompletedTask; },CancellationToken.None);
        await greeting.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("RFB 003.008\n",System.Text.Encoding.ASCII.GetString(received.ToArray()));
        for (byte i = 0; i < 30; i++) Assert.True(link.Send([i]));
        Assert.False(link.Send([]));
        Assert.Equal(Enumerable.Range(0,30).Select(i => (byte)i),await server.WaitAsync(TimeSpan.FromSeconds(10)));
        // The server closing its side ends the link.
        await run.WaitAsync(TimeSpan.FromSeconds(10));
        listener.Stop();
        // Linux refuses at once; Windows retries a refused loopback port until the profile timeout.
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => VncLink.Connect("127.0.0.1",port,2,CancellationToken.None));
        Assert.True(refused is System.Net.Sockets.SocketException or TimeoutException,refused.GetType().Name);
    }

    public void Dispose() => root.Delete(true);
}
