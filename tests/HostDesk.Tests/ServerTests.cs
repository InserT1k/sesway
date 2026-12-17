using System.Diagnostics;
using HostDesk.Core;
using HostDesk.Ssh;
using Xunit;

namespace HostDesk.Tests;

public class ServerTests
{
    [Fact]
    public void CommandsBindScopeAndKeepConfigOutOfArguments()
    {
        var plan = ServerPlan.Build(new("patch","ctx","example","web",Value:"{\"sample\":\"sensitive\"}",Revision:"17"));
        Assert.True(plan.Changes);
        Assert.Contains("--context='ctx' --namespace=example",plan.Command);
        Assert.DoesNotContain("sensitive",plan.Command);
        Assert.Contains("resourceVersion",plan.Input);
        Assert.Contains("sensitive",plan.Input);
        Assert.Throws<InvalidDataException>(() => ServerPlan.Build(new("resources","ctx","ns",Kind:"secrets")));
        Assert.Throws<InvalidDataException>(() => ServerPlan.Build(new("dockerStop","default",Name:"short")));
        Assert.Throws<InvalidDataException>(() => ServerPlan.Build(new("scale","ctx","ns","web","deployments",Value:"-1",Revision:"2")));
        Assert.Throws<InvalidDataException>(() => ServerPlan.Build(new("journal",Lines:5001)));
        Assert.Throws<UnauthorizedAccessException>(() => new Policy(DisableTools:true).Check("server"));
    }

    [Theory]
    [InlineData("bad';touch xyz")]
    [InlineData("--flag")]
    [InlineData("one\ntwo")]
    [InlineData("$(id)")]
    public void RejectUnsafeIdentifiers(string value)
    {
        Assert.Throws<InvalidDataException>(() => ServerPlan.Build(new("journal",Name:value)));
        Assert.Throws<InvalidDataException>(() => ServerPlan.Build(new("rollout","ctx","ns",value,"deployments")));
        Assert.Throws<InvalidDataException>(() => ServerPlan.Build(new("config","ctx",value,"web")));
        Assert.Throws<InvalidDataException>(() => ServerPlan.Build(new("dockerRestart","ctx",Name:value)));
    }

    [Fact]
    public async Task LinuxSnapshotRunsWithoutAShellProfile()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var process = Process.Start(new ProcessStartInfo("/bin/sh")
        {
            ArgumentList = { "-c",ServerPlan.Snapshot },RedirectStandardOutput = true,UseShellExecute = false
        })!;
        var text = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(0,process.ExitCode);
        Assert.Equal(2,text.Split('\n').Count(line => line.StartsWith("cpu ")));
        Assert.Contains("mem ",text);
        Assert.Contains("disk ",text);
    }
}
