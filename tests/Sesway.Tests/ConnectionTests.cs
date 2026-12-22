using System.Net.Sockets;
using Session = Sesway.Ssh.Session;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Sesway.Core;
using Sesway.Ssh;
using Renci.SshNet;
using Xunit;

namespace Sesway.Tests;

public class ConnectionTests
{
    private static async Task CheckRoutes(Session session,CancellationToken token)
    {
        using var server = new TcpListener(System.Net.IPAddress.Loopback,0);
        server.Start();
        var bound = (uint)((System.Net.IPEndPoint)server.LocalEndpoint).Port;
        var remote = new Route("remote",22345,"127.0.0.1",bound);
        Assert.Equal(remote,Assert.Single(session.ChangeRoute("start",remote)));
        using (var connection = await server.AcceptTcpClientAsync(token))
        {
            byte[] bytes = new byte[7];
            await connection.GetStream().ReadExactlyAsync(bytes,token);
            Assert.Equal("fixture",Encoding.ASCII.GetString(bytes));
        }
        Assert.Empty(session.ChangeRoute("stop",remote));
        server.Stop();
        foreach (var kind in new[] { "local", "socks" })
        {
            var route = new Route(kind,bound,"127.0.0.1",5432);
            Assert.Equal(route,Assert.Single(session.ChangeRoute("start",route)));
            using (var client = new TcpClient())
            {
                await client.ConnectAsync("127.0.0.1",(int)bound,token);
                var channel = client.GetStream();
                if (kind == "socks")
                {
                    await channel.WriteAsync(new byte[]{5,1,0},token);
                    byte[] hello = new byte[2];
                    await channel.ReadExactlyAsync(hello,token);
                    Assert.Equal(new byte[]{5,0},hello);
                    await channel.WriteAsync(new byte[]{5,1,0,1,127,0,0,1,21,56},token);
                    byte[] answer = new byte[10];
                    await channel.ReadExactlyAsync(answer,token);
                    Assert.Equal(0,answer[1]);
                }
                await channel.WriteAsync(new byte[]{44},token);
                byte[] data = new byte[1];
                await channel.ReadExactlyAsync(data,token);
                Assert.Equal(44,data[0]);
            }
            Assert.Empty(session.ChangeRoute("stop",route));
        }
    }

    private static async Task CheckAgent(Profile profile, string privateKey, string directory, CancellationToken token)
    {
        var socket = Path.Combine(directory,"agent.sock");
        using var process = Process.Start(new ProcessStartInfo("ssh-agent")
        {
            ArgumentList = { "-D","-a",socket }, RedirectStandardOutput = true
        })!;
        try
        {
            await process.StandardOutput.ReadLineAsync(token);
            var start = new ProcessStartInfo("ssh-add") { ArgumentList = { "-" }, RedirectStandardInput = true };
            start.Environment["SSH_AUTH_SOCK"] = socket;
            using var add = Process.Start(start)!;
            await add.StandardInput.WriteLineAsync(privateKey);
            add.StandardInput.Close();
            await add.WaitForExitAsync(token);
            Assert.Equal(0,add.ExitCode);
            using var channel = new Socket(AddressFamily.Unix,SocketType.Stream,ProtocolType.Unspecified);
            await channel.ConnectAsync(new UnixDomainSocketEndPoint(socket),token);
            using var keys = new AgentKeys(new NetworkStream(channel),token);
            using var auth = new PrivateKeyAuthenticationMethod(profile.User,keys);
            using var session = await Session.Open(profile,auth,_ => true,80,24,token);
            Assert.NotNull(session.Files);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync();
        }
    }

    private static async Task CheckKeyInstall(string publicKey, string local, CancellationToken token)
    {
        var home = Directory.CreateDirectory(Path.Combine(local,"key-install"));
        var command = AuthorizedKey.InstallCommand(publicKey);
        for (var i = 0; i < 2; i++)
        {
            var start = new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c",command }, UseShellExecute = false };
            start.Environment["HOME"] = home.FullName;
            using var shell = Process.Start(start)!;
            await shell.WaitForExitAsync(token);
            Assert.Equal(0,shell.ExitCode);
        }
        var installed = await File.ReadAllLinesAsync(Path.Combine(home.FullName,".ssh","authorized_keys"),token);
        Assert.Equal(publicKey,Assert.Single(installed,line => line.Length > 0));
        Assert.Throws<InvalidDataException>(() => AuthorizedKey.InstallCommand(publicKey + " unexpected-comment"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RoundTrip(bool keyLogin)
    {
        var root = Directory.CreateTempSubdirectory();
        var local = root.CreateSubdirectory("local");
        var script = Path.GetFullPath("../../../../server.cjs", AppContext.BaseDirectory);
        using var fixture = Process.Start(new ProcessStartInfo("node")
        {
            ArgumentList = { script }, RedirectStandardOutput = true, RedirectStandardInput = true,
            WorkingDirectory = root.FullName, UseShellExecute = false
        })!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = limit.Token;
        try
        {
            var line = await fixture.StandardOutput.ReadLineAsync(token);
            var server = JsonDocument.Parse(line!).RootElement;
            var profile = new Profile("Test", "127.0.0.1", "fixture", server.GetProperty("port").GetInt32(),
                keyLogin ? "key" : "password");
            var store = new Store(local.FullName);
            store.Load(() => false);
            profile = store.Update(w => w.Upsert(profile)).Profiles.Single();
            using var keyStream = new MemoryStream(Encoding.UTF8.GetBytes(server.GetProperty("key").GetString()!));
            using var key = new PrivateKeyFile(keyStream);
            var publicInfo = KeyVault.Describe(key,"lab");
            Assert.StartsWith("ssh-ed25519 ",publicInfo.Public);
            Assert.DoesNotContain("PRIVATE",publicInfo.Public);
            var imported = OpenSshFiles.KnownHosts("[example.test]:2222 " + publicInfo.Public, []);
            Assert.Equal(publicInfo.Fingerprint,imported["example.test:2222"].Sha256);
            AuthenticationMethod Auth() => keyLogin ? new PrivateKeyAuthenticationMethod(profile.User, key)
                : new PasswordAuthenticationMethod(profile.User, server.GetProperty("password").GetString()!);
            if (keyLogin)
            {
                await CheckAgent(profile,server.GetProperty("key").GetString()!,local.FullName,token);
                await CheckKeyInstall(KeyVault.Describe(key,"fixture").Public,local.FullName,token);
            }
            using var reject = Auth();
            await Assert.ThrowsAsync<UntrustedHostException>(() =>
                Session.Open(profile, reject, _ => false, 80, 24, token));
            using var auth = Auth();
            using var session = await Session.Open(profile, auth, presented =>
                store.Verify(profile.Endpoint, presented, _ => Trust.Save, () => { }), 80, 24, token);
            var output = Channel.CreateUnbounded<string>();
            var reading = Task.Run(() => session.Read(data =>
            {
                output.Writer.TryWrite(Encoding.UTF8.GetString(data));
                return Task.CompletedTask;
            }, token), token);
            async Task Expect(string expected)
            {
                string text = "";
                while (!text.Contains(expected)) text += await output.Reader.ReadAsync(token);
            }
            await Expect("ready");
            session.Write("привіт\r");
            await Expect("привіт");
            session.Resize(112, 36);
            await Expect("size=112x36");

            Assert.Throws<InvalidDataException>(() => session.DatabasePorts("open",1234));
            var port = Assert.Single(session.DatabasePorts("open",5432));
            using (var socket = new System.Net.Sockets.TcpClient())
            {
                await socket.ConnectAsync("127.0.0.1",(int)port.Local,token);
                await socket.GetStream().WriteAsync(new byte[]{42},token);
                byte[] reply = new byte[1];
                await socket.GetStream().ReadExactlyAsync(reply,token);
                Assert.Equal(42,reply[0]);
            }
            session.StopForwards();
            Assert.Empty(session.DatabasePorts("list",0));
            if (keyLogin) await CheckRoutes(session,token);
            var pod = new ServerRequest("podForward","qa","default","app",Value:"80");
            Assert.Throws<InvalidDataException>(() => Session.PodCommand(pod with {Value="65536"}));
            Assert.Throws<InvalidDataException>(() => Session.PodCommand(pod with {Name="bad name"}));
            var route = await session.ForwardPod(pod,token);
            Assert.Equal(route,Assert.Single(session.ChangeRoute("list",null)));
            using (var socket = new TcpClient())
            {
                await socket.ConnectAsync("127.0.0.1",(int)route.Bind,token);
                await socket.GetStream().WriteAsync(new byte[] {43},token);
                byte[] reply = new byte[1];
                await socket.GetStream().ReadExactlyAsync(reply,token);
                Assert.Equal(43,reply[0]);
            }
            session.StopForwards();
            Assert.Empty(session.ChangeRoute("list",null));
            using (var viaAuth = Auth())
            using (var inner = await Session.Open(profile,viaAuth,_ => true,80,24,token,session))
            {
                var routed = await inner.Execute(ServerPlan.Build(new("metrics")),token);
                Assert.Contains("disk ",routed.Text);
            }
            var snapshot = await session.Execute(ServerPlan.Build(new("metrics")),token);
            Assert.Contains("disk ",snapshot.Text);
            var pods = await session.Execute(ServerPlan.Build(new("resources","staging","default",Kind:"pods")),token);
            Assert.Contains("proxy",pods.Text);
            Assert.DoesNotContain("must-stay-private",pods.Text);
            var patch = ServerPlan.Build(new("patch","staging","default","web-settings",Value:"{\"level\":\"debug\"}",Revision:"41"));
            var applied = await session.Execute(patch,token);
            Assert.Contains("web-settings",applied.Text);
            var files = Assert.IsType<RemoteFiles>(session.Files);
            var document = await files.SaveDocument("config.yml","","ключ: 1\r\n",true,token);
            Assert.True(document.Bom);
            Assert.Equal("600",document.Mode);
            Assert.Equal("ключ: 1\r\n",document.Text);
            await files.Manage("permissions","config.yml","640",token);
            document = await files.ReadDocument("config.yml",false,token);
            var next = await files.SaveDocument("config.yml",document.Revision,"key: 2",true,token,backup:true);
            var backup = Assert.Single(root.GetFiles("*.bak"));
            Assert.Equal("ключ: 1\r\n",await File.ReadAllTextAsync(backup.FullName,token));
            await files.RelayTo(files,"config.yml","replica.yml",(_,_) => {},token);
            var replica = await files.ReadDocument("replica.yml",false,token);
            Assert.Equal("600",replica.Mode);
            Assert.Equal("key: 2",replica.Text);
            await Assert.ThrowsAsync<IOException>(() => files.RelayTo(files,"config.yml","replica.yml",(_,_) => {},token));
            Assert.Equal("640",next.Mode);
            Assert.Equal("key: 2",next.Text);
            await File.WriteAllTextAsync(Path.Combine(root.FullName,"config.yml"),"key: 3",token);
            var conflict = await Assert.ThrowsAsync<IOException>(() => files.SaveDocument("config.yml",next.Revision,"bad",false,token));
            Assert.Equal("remoteChanged",conflict.Message);
            Assert.Equal("key: 3",(await files.ReadDocument("config.yml",false,token)).Text);
            await File.WriteAllTextAsync(Path.Combine(root.FullName,"large.log"),new string('x',600000)+"last",token);
            Assert.EndsWith("last",(await files.ReadDocument("large.log",false,token)).Text);
            await File.WriteAllTextAsync(Path.Combine(root.FullName,"huge.log"),new string('x',10*1024*1024+1),token);
            Assert.Equal("tooLarge",(await Assert.ThrowsAsync<IOException>(() => files.ReadDocument("huge.log",false,token))).Message);
            await File.WriteAllBytesAsync(Path.Combine(root.FullName,"archive.zip"),[0x50,0x4b,3,4,0,0],token);
            Assert.Equal("notText",(await Assert.ThrowsAsync<IOException>(() => files.ReadDocument("archive.zip",false,token))).Message);
            var tail = await files.ReadDocument("large.log",true,token);
            Assert.True(tail.Truncated);
            Assert.EndsWith("last",tail.Text);
            Assert.Empty(root.GetFiles(".sesway-edit-*"));
            await files.Manage("newFolder","example","",token);
            await files.Manage("renameFile","example","renamed",token);
            await files.Manage("permissions","renamed","700",token);
            Assert.Contains(await files.List(".",token),e => e.Name == "renamed" && e.Mode == "700");
            await files.Manage("removeFile","renamed","",token);
            await Assert.ThrowsAsync<InvalidDataException>(() => files.Manage("newFolder","../bad","",token));
            // A folder that cannot be opened leaves the panel where it was.
            var here = files.Directory;
            await Assert.ThrowsAnyAsync<Exception>(() => files.List("missing-folder",token));
            Assert.Equal(here,files.Directory);
            // Folders download whole, without following links, and delete whole, without touching what links point to.
            var tree = root.CreateSubdirectory("site/assets");
            await File.WriteAllTextAsync(Path.Combine(root.FullName,"site","index.txt"),"home",token);
            await File.WriteAllTextAsync(Path.Combine(tree.FullName,"a.txt"),"asset",token);
            var outside = root.CreateSubdirectory("outside");
            await File.WriteAllTextAsync(Path.Combine(outside.FullName,"keep.txt"),"keep",token);
            Directory.CreateSymbolicLink(Path.Combine(root.FullName,"site","linked"),outside.FullName);
            var copy = Path.Combine(local.FullName,"site");
            long seen = 0,size = 0;
            Assert.Equal(1,await files.Fetch("site",copy,(done,total) => (seen,size) = (done,total),token,new TransferPause(),here,new TransferCheckpoint()));
            Assert.Equal((9L,9L),(seen,size));
            Assert.Equal("home",await File.ReadAllTextAsync(Path.Combine(copy,"index.txt"),token));
            Assert.Equal("asset",await File.ReadAllTextAsync(Path.Combine(copy,"assets","a.txt"),token));
            Assert.False(Path.Exists(Path.Combine(copy,"linked")));
            await files.Manage("removeFile","site","",token);
            Assert.False(Directory.Exists(Path.Combine(root.FullName,"site")));
            Assert.True(File.Exists(Path.Combine(outside.FullName,"keep.txt")));
            var source = Path.Combine(local.FullName, "transfer.bin");
            var result = source + ".download";
            var data = RandomNumberGenerator.GetBytes(250001);
            await File.WriteAllBytesAsync(source, data, token);
            var pause = new TransferPause();
            pause.Pause();
            var uploading = files.Upload(source, (_, _) => { }, token,pause);
            Assert.False(uploading.IsCompleted);
            pause.Resume();
            await uploading;
            await Assert.ThrowsAsync<IOException>(() => files.Upload(source, (_, _) => { }, token));
            Assert.Contains(await files.List(".", token), entry => entry.Name == "transfer.bin");
            await files.Download("transfer.bin", result, (_, _) => { }, token);
            Assert.Equal(SHA256.HashData(data), SHA256.HashData(await File.ReadAllBytesAsync(result, token)));

            var checkpoint = new TransferCheckpoint();
            using var interrupted = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => files.Download("transfer.bin", result,
                (_,_) => interrupted.Cancel(),interrupted.Token,checkpoint:checkpoint));
            Assert.Single(local.GetFiles(".sesway-*"));
            await files.Download("transfer.bin",result,(_,_)=>{},token,checkpoint:checkpoint);
            Assert.Equal(data,await File.ReadAllBytesAsync(result,token));
            var queuedTarget = LocalTargetState.Read(result);
            await File.WriteAllTextAsync(result, "preserve", token);
            await Assert.ThrowsAsync<IOException>(() =>
                files.Download("transfer.bin",result,(_,_) => { },token,targetState:queuedTarget));
            Assert.Equal("preserve",await File.ReadAllTextAsync(result,token));
            using var cancel = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                files.Download("transfer.bin", result, (_, _) => cancel.Cancel(), cancel.Token));
            Assert.Equal("preserve", await File.ReadAllTextAsync(result, token));
            Assert.Empty(local.GetFiles(".sesway-*"));
            var empty = Path.Combine(local.FullName, "empty.txt");
            await File.WriteAllBytesAsync(empty, [], token);
            await files.Upload(empty, (_, _) => { }, token);
            await files.Download("empty.txt", result, (_, _) => { }, token);
            Assert.Equal(0, new FileInfo(result).Length);

            session.Write("disconnect\r");
            await reading.WaitAsync(token);
            session.Dispose();
            var reopened = new Store(local.FullName);
            reopened.Load(() => false);
            Assert.Equal(profile, reopened.Current.Profiles.Single());
            var previous = reopened.Current.Hosts[profile.Endpoint];
            Assert.True(reopened.Verify(profile.Endpoint, previous, _ => throw new Exception(), () => { }));
            reopened.Update(w => w with { Hosts = new() { [profile.Endpoint] = previous with { Sha256 = "changed" } } });
            bool alerted = false;
            using var changed = Auth();
            await Assert.ThrowsAsync<UntrustedHostException>(() => Session.Open(profile, changed,
                presented => reopened.Verify(profile.Endpoint, presented, _ => Trust.Cancel, () => alerted = true),
                80, 24, token));
            Assert.True(alerted);
        }
        finally
        {
            if (!fixture.HasExited) fixture.Kill(true);
            await fixture.WaitForExitAsync();
            root.Delete(true);
        }
    }
}
