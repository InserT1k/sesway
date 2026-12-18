using HostDesk.Core;
using Xunit;

namespace HostDesk.Tests;

public class WslTests
{
    private readonly WslCatalog catalog = new(true,["Debian","Ubuntu-24.04"],"Ubuntu-24.04");
    private static Profile WslProfile(WslOptions options) => new("Linux","localhost","WSL",Wsl:options);

    [Fact]
    public void DefaultAndExplicitLaunchResolveToRegisteredDistributions()
    {
        Assert.Equal(new[] { "--distribution","Ubuntu-24.04","--cd","~" },catalog.Resolve(new()).Arguments());
        var args = catalog.Resolve(new("debian","alice","/home/alice/My Projects")).Arguments();
        Assert.Equal(new[] { "--distribution","Debian","--user","alice","--cd","/home/alice/My Projects" },args);
        Assert.Equal("noWsl",Assert.Throws<IOException>(() => new WslCatalog(false,[],"").Resolve(new())).Message);
        Assert.Equal("noDistro",Assert.Throws<IOException>(() => new WslCatalog(true,[],"").Resolve(new())).Message);
        Assert.Equal("missingDistro",Assert.Throws<IOException>(() => catalog.Resolve(new("removed"))).Message);
        Assert.Throws<IOException>(() => (catalog with { DefaultName = "" }).Resolve(new()));
    }

    [Theory]
    [InlineData("--exec","","~")]
    [InlineData("Ubuntu\" --exec cmd","","~")]
    [InlineData("Ubuntu","-e","~")]
    [InlineData("Ubuntu","x\ny","~")]
    [InlineData("Ubuntu","","relative")]
    [InlineData("Ubuntu","","/home/test\" bad")]
    [InlineData("Ubuntu","","/home/\n")]
    public void InvalidLaunchParametersAreRejected(string distro,string user,string folder)
    {
        var options = new WslOptions(distro,user,folder);
        Assert.Throws<InvalidDataException>(options.Validate);
        Assert.Throws<InvalidDataException>(WslProfile(options).Validate);
    }

    [Fact]
    public void WslIsIndependentOfSshAndPowerShell()
    {
        var profile = WslProfile(new("Debian","admin","/srv"));
        var workspace = new Workspace().Upsert(profile);
        var exported = System.Text.Encoding.UTF8.GetString(ProfileExchange.Export(workspace));
        Assert.Equal(profile.Wsl,ProfileExchange.Parse(exported).Profiles.Single().Wsl);
        Assert.Throws<InvalidDataException>((profile with { PowerShell = new() }).Validate);
        Assert.Throws<InvalidDataException>((profile with { Rdp = new() }).Validate);
        Assert.Throws<InvalidDataException>((profile with { StartupCommand = "test" }).Validate);
        Assert.Throws<InvalidDataException>((profile with { Host = "other" }).Validate);
        var disabled = Policy.Resolve(new(),new() { ["DisableWsl"] = true });
        Assert.Throws<UnauthorizedAccessException>(() => disabled.Check("wslList"));
        Assert.Throws<UnauthorizedAccessException>(() => disabled.Check("connect",profile));
        new Policy(DisablePowerShell:true).Check("connect",profile);
    }
}
