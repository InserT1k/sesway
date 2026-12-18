using HostDesk.Core;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace HostDesk.Tests;

public sealed class DesktopTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory();
    private readonly Profile profile = new("web","example.test","ops",Id:Guid.NewGuid());
    public void Dispose() => dir.Delete(true);

    [Fact]
    public void EmptyFoldersSurviveRestartAndRemovalPreservesProfiles()
    {
        var store = new Store(dir.FullName);
        store.Update(w => w.Folder("","Production").Folder("","Staging"));
        store = new Store(dir.FullName);
        store.Load(() => false);
        Assert.Equal(2,store.Current.Folders.Length);
        store.Update(w => w.Upsert(profile with { Group = "Production" }));
        Assert.Throws<InvalidOperationException>(() => store.Update(w => w.Folder("Production","staging")));
        Assert.Throws<InvalidDataException>(() => store.Update(w => w.Folder(""," ")));
        store.Update(w => w.Folder("Production","Prod"));
        Assert.Equal("Prod",store.Current.Profiles.Single().Group);
        store.Update(w => w.Folder("Prod",""));
        Assert.Equal(profile,store.Current.Profiles.Single());
        Assert.Equal("Staging",store.Current.Folders.Single());
    }

    [Fact]
    public void KeyPathIsLocalOnly()
    {
        var path = Path.Combine(dir.FullName,"private_key");
        var saved = profile with { KeyPath = path,Auth = "key" };
        var state = new Workspace().Upsert(saved);
        Assert.Equal(path,state.Profiles.Single().KeyPath);
        var json = Encoding.UTF8.GetString(ProfileExchange.Export(state));
        Assert.DoesNotContain("private_key",json);
        Assert.Empty(ProfileExchange.Parse(json).Profiles.Single().KeyPath);
        Assert.Throws<InvalidDataException>(() => (saved with { KeyPath = "../file" }).Validate());
        Assert.Throws<InvalidDataException>(() => (saved with { KeyPath = @"\\server\share\file" }).Validate());
    }

    [Fact]
    public void SafeBindsEachSecretAndLocksAfterRestart()
    {
        var master = Guid.NewGuid().ToString();
        var password = Guid.NewGuid().ToString();
        var next = Guid.NewGuid().ToString();
        using var safe = new PasswordSafe(dir.FullName,b => b,b => b);
        Assert.Throws<InvalidDataException>(() => safe.Configure("","tiny"));
        safe.Configure("",master);
        safe.Save(profile,password);
        Assert.Equal(password,safe.Read(profile with { Name = "changed" }));
        Assert.Null(safe.Read(profile with { User = "other" }));
        Assert.Null(safe.Read(profile with { Port = 23 }));
        Assert.Null(safe.Read(profile with { Host = "different.test" }));
        Assert.Null(safe.Read(profile with { Rdp = new Rdp() }));
        Assert.Null(safe.Read(profile with { Auth = "key" }));
        var disk = File.ReadAllText(Path.Combine(dir.FullName,"credentials.v1"));
        Assert.DoesNotContain(password,disk);
        Assert.DoesNotContain(master,disk);
        safe.Dispose();
        Assert.True(safe.Locked);
        Assert.Null(safe.Read(profile));
        Assert.ThrowsAny<CryptographicException>(() => safe.Unlock("wrong"));
        Assert.True(safe.Locked);
        safe.Unlock(master);
        Assert.ThrowsAny<CryptographicException>(() => safe.Configure("wrong",next));
        safe.Configure(master,next);
        safe.Dispose();
        Assert.ThrowsAny<CryptographicException>(() => safe.Unlock(master));
        safe.Unlock(next);
        Assert.Equal(password,safe.Read(profile));
        safe.Remove(profile.Id);
        safe.Dispose();
        safe.Unlock(next);
        Assert.Empty(safe.Saved());
        Assert.Null(safe.Read(profile));
    }

    [Fact]
    public void SshPasswordRequiresTheSavedServerKey()
    {
        using var safe = new PasswordSafe(dir.FullName,b => b,b => b);
        safe.Configure("",Guid.NewGuid().ToString());
        var secret = Guid.NewGuid().ToString();
        safe.Save(profile,secret,"SHA256:first");
        Assert.Equal(secret,safe.Read(profile,"SHA256:first"));
        Assert.Null(safe.Read(profile,"SHA256:changed"));
        Assert.Null(safe.Read(profile));
        Assert.Null(safe.Read(profile with { PowerShell = new() },"SHA256:first"));
        Assert.Throws<InvalidDataException>(() => safe.Save(profile with { Wsl = new() },secret));
    }

    [Fact]
    public void SupportBundleMasksSessionAndUriCredentials()
    {
        var cleaned = HostDesk.Diagnostics.Bundle.Clean(
            "Cookie: sid=private1\nsession_id=private2\nhttps://me:private3@localhost/db\nordinary text",false);
        Assert.DoesNotContain("private",cleaned);
        Assert.Contains("ordinary text",cleaned);
    }

    [Fact]
    public void PolicyGuardsSecretsAndFolders()
    {
        var policy = Policy.Resolve(new(),new() { ["DisablePasswordSaving"] = true,["DisableProfiles"] = true });
        Assert.Throws<UnauthorizedAccessException>(() => policy.Check("folder"));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Check("saveSecret"));
        policy.Check("forgetSecret");
        policy.Check("lock");
    }
}
