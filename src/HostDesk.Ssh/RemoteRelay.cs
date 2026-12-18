namespace HostDesk.Ssh;

public sealed partial class RemoteFiles
{
    public async Task RelayTo(RemoteFiles destination,string name,string newName,
        Action<long,long> progress,CancellationToken token)
    {
        var path = Child(Directory,name);
        var initial = await client.GetAsync(path,token);
        Regular(initial);
        await using var input = await client.OpenAsync(path,FileMode.Open,FileAccess.Read,token);
        await destination.Receive(input,newName,initial.Length,progress,async () =>
        {
            var current = await client.GetAsync(path,token);
            Regular(current);
            if (initial.Length != current.Length || initial.LastWriteTimeUtc != current.LastWriteTimeUtc)
                throw new IOException("remoteChanged");
        },token);
    }

    private async Task Receive(Stream input,string name,long size,Action<long,long> progress,Func<Task> verify,
        CancellationToken token)
    {
        var path = Child(Directory,name);
        if (await client.ExistsAsync(path,token)) throw new IOException("exists");
        var temp = Child(Directory,".hostdesk-relay-"+Guid.NewGuid());
        var output = await client.OpenAsync(temp,FileMode.CreateNew,FileAccess.Write,token);
        try
        {
            await using (output)
            {
                client.ChangePermissions(temp,600);
                await Copy(input,output,size,progress,token,null);
            }
            await verify();
            var staged = await client.GetAsync(temp,token);
            Regular(staged);
            if (staged.Length != size || Mode(staged.Attributes) != "600") throw new IOException("remoteChanged");
            token.ThrowIfCancellationRequested();
            await client.RenameFileAsync(temp,path,token);
        }
        catch
        {
            try { await client.DeleteFileAsync(temp,CancellationToken.None); }
            catch (Exception) { /* Unreachable server or rename already committed. */ }
            throw;
        }
    }
}
