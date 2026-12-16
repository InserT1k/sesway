using HostDesk.Core;
using Xunit;

namespace HostDesk.Tests;

public sealed class WorkspaceTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private static readonly Profile Profile = new("Web", "web-01.example.test", "engineer");
    private static readonly HostKey Key = new("ssh-ed25519", "SHA256:fixture", "test", DateTimeOffset.UtcNow);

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

    public void Dispose() => root.Delete(true);
}
