using HostDesk.Core;
using HostDesk.Ssh;
using System.Xml;
using Xunit;

namespace HostDesk.Tests;
public class LinuxTests
{
    private static readonly Profile Admin = new("Host","test","admin",Auth:"key");
    [Fact]
    public void MonitoringIsPortableAndUnprivileged()
    {
        string script = ServerPlan.Build(new("metrics")).Command;
        Assert.DoesNotContain('\r',script);
        Assert.DoesNotContain("sudo",script);
        Assert.Contains("/proc/meminfo",script);
        Assert.False(Privileges.Requires("metrics",true));
    }

    [Fact]
    public void PrivilegesAreLimitedToReviewedTools()
    {
        foreach (var action in new[]{"script","dockerManage","linuxQuery","linuxCron","patch","metrics","zip"})
            Assert.False(Privileges.Requires(action,true));
        Assert.True(Privileges.Requires("sudoWrite",false));
        Assert.True(Privileges.Requires("linuxService",false));
        Assert.False(Privileges.Requires("journal",false));
        Assert.True(Privileges.Requires("journal",true));
        Assert.Throws<InvalidDataException>(() => (Admin with { Sudo="ssh" }).Validate());
        Assert.Throws<InvalidDataException>(() => (Admin with { Sudo="other" }).Validate());
        Assert.Equal("auto",Admin.Sudo);
    }

    [Fact]
    public void TunnelBoundsAndWorkspaceMigration()
    {
        new Route("socks",1080,"127.0.0.1",1).Validate();
        new Route("local",9090,"db.local",5432).Validate();
        new Route("remote",9091,"127.0.0.1",5000).Validate();
        Assert.Throws<InvalidDataException>(() => new Route("remote",9090,"other",80).Validate());
        Assert.Throws<InvalidDataException>(() => new Route("local",0,"bad",80).Validate());
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var old = new Store(dir.FullName);
            old.Load(() => false);
            old.Update(w => w.Upsert(Admin));
            old.Update(w => w with { Language="en" });
            static byte[] Codec(byte[] b) => b.Select(v => (byte)(v^123)).ToArray();
            var store = new Store(dir.FullName,Codec,Codec);
            store.Load(() => false);
            foreach (var file in dir.GetFiles()) Assert.DoesNotContain("admin",File.ReadAllText(file.FullName));
            var next = new Store(dir.FullName,Codec,Codec);
            next.Load(() => false);
            Assert.Equal("admin",Assert.Single(next.Current.Profiles).User);
        }
        finally { dir.Delete(true); }
    }
    [Fact]
    public void LinuxTaskArgumentsAreBound()
    {
        foreach (var kind in new[]{"mysql","redis","postgres"})
        {
            var plan = ServerPlan.Build(new("linuxQuery",Kind:kind,Value:"example"));
            Assert.DoesNotContain("example",plan.Command);
            Assert.Equal("example\n",plan.Input);
        }
        Assert.Throws<InvalidDataException>(() => ServerPlan.Build(new("linuxMembership",Kind:"add",Value:"bad;id",Name:"demo")));
        Assert.Throws<InvalidDataException>(() => ServerPlan.Build(new("linuxSaveCron",Revision:"bad")));
        Assert.Contains("nginx",ServerPlan.Build(new("sudoWrite",Name:"/etc/nginx/nginx.conf")).Command);
        Assert.Contains("ss -a",ServerPlan.Build(new("linuxNet")).Command);
        Assert.Contains("nft",ServerPlan.Build(new("nftables")).Command);
    }

    [Fact]
    public void ContainerOperationsRespectScope()
    {
        var plan = ServerPlan.Build(new("rollback","demo","ns","web","deployments",Value:"12",Kubeconfig:"/test/kube"));
        Assert.Contains("KUBECONFIG='/test/kube'",plan.Command);
        Assert.Contains("--to-revision=12",plan.Command);
        Assert.Throws<InvalidDataException>(() => ServerPlan.Build(new("dockerManage","default",Kind:"volume",Value:"deleteAll")));
        Assert.Throws<InvalidDataException>(() => ServerPlan.Build(new("dockerProject","demo",Name:"/bad'path",Value:"up")));
        Assert.Contains("config --quiet",ServerPlan.Build(new("dockerProject","default",Name:"/example",Value:"up")).Command);
        Assert.Contains("--prefix",ServerPlan.Build(new("groupLogs","demo","ns",Value:"app=demo")).Command);
        Assert.Equal("example",ServerPlan.Build(new("replaceYaml","demo","ns","web","deployments",Value:"example")).Input);
    }

    [Fact]
    public void PolicyRequiresLocalValidationAndKeyBasedAdmin()
    {
        ServerRequest r = new("linuxPolicy",Kind:"ssh");
        Assert.Throws<InvalidDataException>(() => ServerPlan.Build(r));
        Assert.Throws<ServerError>(() => LinuxTools.Policy(Admin with { User="root" },r));
        Assert.Throws<ServerError>(() => LinuxTools.Policy(Admin with { Auth="password" },r));
        Assert.Throws<ServerError>(() => LinuxTools.Policy(Admin with { Legacy=true },r));
        Assert.Throws<InvalidDataException>(() => LinuxTools.Policy(Admin,r with { Kind="create",Name="root" }));
        Assert.Throws<ServerError>(() => LinuxTools.Policy(Admin,r with { Kind="create",Name="newuser",Value="PRIVATE KEY" }));
        Assert.Throws<UnauthorizedAccessException>(() => new Policy(DisableTools:true).Check("catalog"));
        var plan = LinuxTools.Policy(Admin,r);
        Assert.True(plan.Changes);
        Assert.StartsWith("sudo -n -- /bin/bash",plan.Command);
        Assert.Contains("OnActiveSec=300s",plan.Input);
        Assert.Contains("sshd -t",plan.Input);
        Assert.False(ServerPlan.Build(new("linuxCheck")).Changes);
        Assert.Contains("rootLogin",LinuxTools.Check);
    }

    [Theory]
    [InlineData("name;id")]
    [InlineData("-option")]
    [InlineData("/a")]
    [InlineData("x\n")]
    public void NoShellExpansion(string name)
    {
        Assert.Throws<InvalidDataException>(() => LinuxTools.Policy(Admin,new("linuxPolicy",Kind:"create",Name:name)));
        Assert.Throws<InvalidDataException>(() => ServerPlan.Build(new("linuxService",Name:name+".service",Value:"start")));
        Assert.Throws<InvalidDataException>(() => ServerPlan.Build(new("linuxStopProcess",Name:"11",Value:name)));
        Assert.Throws<InvalidDataException>(() => ServerPlan.Build(new("linuxStopProcess",Name:"1",Value:"init")));
    }

    [Fact]
    public async Task CatalogIsBoundedInertData()
    {
        const string valid = """
            <catalog xmlns="http://csrc.nist.gov/ns/oscal/1.0">
              <metadata><version>8.1</version></metadata>
              <control id="cisc-4.6"><title>  Example   title </title></control>
            </catalog>
            """;
        static ControlCatalog Read(string xml) => ControlCatalog.Parse(System.Text.Encoding.UTF8.GetBytes(xml));
        Assert.Equal(new Safeguard("4.6","Example title"),Assert.Single(Read(valid).Items));
        Assert.Throws<XmlException>(() => Read("<!DOCTYPE catalog SYSTEM 'file:///x'>"+valid));
        Assert.Throws<InvalidDataException>(() => Read(valid.Replace("4.6","19.1")));
        Assert.Throws<InvalidDataException>(() => ControlCatalog.Parse(new byte[2097153]));
        if (Environment.GetEnvironmentVariable("HOSTDESK_TEST_OSCAL") is {} path)
        {
            var archive = await ControlCatalog.Read(path,CancellationToken.None);
            Assert.Equal(171,archive.Items.Count);
            Assert.Equal("cb16b528cb9e3df19496314d6c732ddc0697462df4a9835feb2aef7feac777a1",archive.Hash.ToLowerInvariant());
        }
    }
}
