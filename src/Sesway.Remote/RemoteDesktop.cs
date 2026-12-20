using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Devolutions.IronRdp;
using IronAction = Devolutions.IronRdp.Action;

namespace Sesway.Remote;

public sealed record RemoteDesktopOptions(string Host, int Port, string User, string Domain, string Password,
    int Width, int Height, bool NetworkLevelAuthentication, bool Clipboard = false);

// The local clipboard shared with the server: text and images both ways, no files. IronRDP opens it
// itself (Wayland data-control or X11 on Linux, NSPasteboard on macOS).
internal sealed class SharedClipboard : IDisposable
{
    private readonly IDisposable owner;
    private readonly Func<ClipboardMessage?> next;
    private readonly System.Action? poll;
    public CliprdrBackendFactory Factory { get; }

    private SharedClipboard(IDisposable owner, CliprdrBackendFactory factory, Func<ClipboardMessage?> next, System.Action? poll)
    {
        this.owner = owner;
        Factory = factory;
        this.next = next;
        this.poll = poll;
    }

    // Null when the desktop offers no clipboard to IronRDP; the session then runs without one.
    public static SharedClipboard? Open()
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var linux = LinuxCliprdr.New();
                return new(linux,linux.BackendFactory(),linux.NextClipboardMessage,null);
            }
            if (OperatingSystem.IsMacOS() && RemoteDesktop.MainThread is { } main)
            {
                // The macOS backend must be created, polled and released on the main thread.
                MacCliprdr? mac = null;
                main(() => mac = MacCliprdr.New());
                return new(new MainThreadOwner(mac!,main),mac!.BackendFactory(),() =>
                {
                    ClipboardMessage? message = null;
                    main(() =>
                    {
                        mac.Poll();
                        message = mac.NextClipboardMessage();
                    });
                    return message;
                },null);
            }
        }
        catch (Exception) { }
        return null;
    }

    public ClipboardMessage? Next()
    {
        poll?.Invoke();
        return next();
    }

    public void Dispose() => owner.Dispose();

    private sealed class MainThreadOwner(IDisposable inner, Action<System.Action> main) : IDisposable
    {
        public void Dispose() => main(inner.Dispose);
    }
}

// Why a connection ended before or during the session. Logon covers a wrong user name or password.
public enum RemoteDesktopFailure { Unreachable, Certificate, Logon, ServerSignInNotAllowed, Protocol }

public sealed class RemoteDesktopException(RemoteDesktopFailure kind, string detail, Exception? inner = null)
    : IOException(detail, inner)
{
    public RemoteDesktopFailure Kind { get; } = kind;
}

// One RDP session: connection, TLS with a certificate decision made by the caller, CredSSP (NTLM),
// then the active stage. The desktop image is RGBA, 4 bytes a pixel, with the server's pointer drawn
// into it. Input methods may be called from any thread.
// The connection sequence follows IronRDP's own Connection.cs (MIT), which accepts every certificate.
public sealed class RemoteDesktop : IAsyncDisposable
{
    private readonly object stage = new();
    private readonly InputDatabase input = InputDatabase.New();
    private readonly Framed<Stream> framed;
    private readonly ActiveStage active;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim writing = new(1,1);
    private readonly SharedClipboard? clipboard;
    private DecodedImage image;
    private long version;
    private bool softwarePointer;

    // Runs an action on the UI thread and waits for it; the macOS host sets it for the clipboard.
    public static Action<System.Action>? MainThread { get; set; }

    // Loads the native IronRDP library, so a packaging fault shows before the first connection.
    public static void CheckNative() => GC.KeepAlive(InputDatabase.New());

    // Raised from the session thread after the image changed; read it with CopyTo.
    public event System.Action? Changed;
    public int Width { get; private set; }
    public int Height { get; private set; }

    private RemoteDesktop(ConnectionResult result, Framed<Stream> framed, SharedClipboard? clipboard)
    {
        this.framed = framed;
        this.clipboard = clipboard;
        Width = result.DesktopSize.Width;
        Height = result.DesktopSize.Height;
        image = DecodedImage.New(PixelFormat.RgbA32,(ushort)Width,(ushort)Height);
        softwarePointer = result.PointerSoftwareRendering;
        active = ActiveStage.New(result);
    }

    // acceptCertificate gets the server certificate and whether the system trusts it for this host name.
    public static async Task<RemoteDesktop> Connect(RemoteDesktopOptions options, Func<X509Certificate2,bool,bool> acceptCertificate,
        CancellationToken token)
    {
        var config = Configure(options);
        var clipboard = options.Clipboard ? SharedClipboard.Open() : null;
        TcpClient client;
        try { client = await Open(options.Host,options.Port,token); }
        catch (Exception e) when (e is SocketException or IOException or TimeoutException)
        {
            clipboard?.Dispose();
            throw new RemoteDesktopException(RemoteDesktopFailure.Unreachable,e.Message,e);
        }
        try
        {
            var address = client.Client.LocalEndPoint?.ToString() ?? "0.0.0.0:0";
            var plain = new Framed<NetworkStream>(client.GetStream());
            var connector = ClientConnector.New(config,address);
            connector.WithDynamicChannelDisplayControl();
            if (clipboard != null) connector.AttachStaticCliprdr(clipboard.Factory.BuildCliprdr());
            var buffer = WriteBuf.New();
            try
            {
                while (!connector.ShouldPerformSecurityUpgrade())
                    await Connection.SingleSequenceStep(connector,buffer,plain,token);
            }
            catch (IronRdpException e) when (e.Message.Contains("negotiation failure",StringComparison.Ordinal))
            {
                // The server insists on Network Level Authentication while the password is to be typed on its screen.
                throw new RemoteDesktopException(options.NetworkLevelAuthentication ? RemoteDesktopFailure.Protocol
                    : RemoteDesktopFailure.ServerSignInNotAllowed,e.Message,e);
            }
            var (stream,_) = plain.GetInner();
            byte[]? publicKey = null;
            bool refused = false;
            var tls = new SslStream(stream,false,(_,certificate,_,errors) =>
            {
                if (certificate == null) return false;
                using var presented = new X509Certificate2(certificate);
                if (!acceptCertificate(presented,errors == SslPolicyErrors.None))
                {
                    refused = true;
                    return false;
                }
                publicKey = presented.GetPublicKey();
                return true;
            });
            try
            {
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = options.Host,
                    AllowTlsResume = false
                },token);
            }
            catch (Exception e) when (e is System.Security.Authentication.AuthenticationException or IOException)
            {
                throw new RemoteDesktopException(refused ? RemoteDesktopFailure.Certificate : RemoteDesktopFailure.Protocol,e.Message,e);
            }
            var secure = new Framed<SslStream>(tls);
            connector.MarkSecurityUpgradeAsDone();
            if (connector.ShouldPerformCredssp())
            {
                try { await Credssp(connector,options.Host,buffer,secure,publicKey!,token); }
                catch (IronRdpException e)
                {
                    throw new RemoteDesktopException(RemoteDesktopFailure.Logon,e.Message,e);
                }
            }
            while (!connector.DynState.IsTerminal())
                await Connection.SingleSequenceStep(connector,buffer,secure,token);
            var state = connector.ConsumeAndCastToClientConnectorState();
            if (state.EnumType != ClientConnectorStateType.Connected)
                throw new RemoteDesktopException(RemoteDesktopFailure.Protocol,state.EnumType.ToString());
            return new RemoteDesktop(state.GetConnectedResult(),new Framed<Stream>(tls),clipboard);
        }
        catch (RemoteDesktopException)
        {
            client.Dispose();
            clipboard?.Dispose();
            throw;
        }
        catch (OperationCanceledException)
        {
            client.Dispose();
            clipboard?.Dispose();
            throw;
        }
        catch (Exception e)
        {
            client.Dispose();
            clipboard?.Dispose();
            throw new RemoteDesktopException(e is IOException or SocketException ? RemoteDesktopFailure.Unreachable
                : RemoteDesktopFailure.Protocol,e.Message,e);
        }
    }

    private static Config Configure(RemoteDesktopOptions options)
    {
        var builder = ConfigBuilder.New();
        // With the password typed on the server's sign-in screen, the session starts without credentials.
        builder.WithUsernameAndPassword(options.User,options.Password);
        if (options.Domain.Length > 0) builder.Domain = options.Domain;
        builder.SetDesktopSize((ushort)Math.Clamp(options.Height,200,8192),(ushort)Math.Clamp(options.Width & ~1,200,8192));
        builder.EnableTls = true;
        builder.EnableCredssp = options.NetworkLevelAuthentication;
        builder.Autologon = options.NetworkLevelAuthentication;
        builder.ClientName = "Sesway";
        builder.ClientDir = "C:\\Windows\\System32\\mstscax.dll";
        builder.PerformanceFlags = PerformanceFlags.NewDefault();
        builder.EnableServerPointer = true;
        builder.PointerSoftwareRendering = true;
        return builder.Build();
    }

    private static async Task<TcpClient> Open(string host, int port, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        var client = new TcpClient();
        try
        {
            if (IPAddress.TryParse(host,out var address)) await client.ConnectAsync(address,port,limit.Token);
            else await client.ConnectAsync(host,port,limit.Token);
            return client;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            client.Dispose();
            throw new TimeoutException();
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task Credssp(ClientConnector connector, string host, WriteBuf buffer, Framed<SslStream> framed,
        byte[] publicKey, CancellationToken token)
    {
        var init = CredsspSequence.Init(connector,host,publicKey,CredsspPackage.Ntlm,null);
        var sequence = init.GetCredsspSequence();
        var request = init.GetTsRequest();
        while (true)
        {
            ClientState state;
            using (var generator = await Task.Run(() => sequence.ProcessTsRequest(request),token))
            {
                // NTLM needs no network round trip of its own; a Kerberos request would suspend here.
                var step = generator.Start();
                if (!step.IsCompleted()) throw new RemoteDesktopException(RemoteDesktopFailure.Protocol,"credssp");
                state = step.ClientStateIfCompleted;
            }
            buffer.Clear();
            var written = sequence.HandleProcessResult(state,buffer);
            if (written.Size.IsSome())
            {
                var reply = new byte[(int)written.Size.Get()];
                buffer.ReadIntoBuf(reply);
                await framed.Write(reply);
            }
            var hint = sequence.NextPduHint();
            if (hint == null) break;
            var pdu = await framed.ReadByHint(hint,token);
            var decoded = sequence.DecodeServerMessage(pdu);
            if (decoded == null) break;
            request = decoded;
        }
    }

    // Runs the session until the server ends it, the connection drops or the session is disposed.
    // Returns normally for an ordinary sign-out or disconnect.
    public async Task Run(CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        var stop = linked.Token;
        var sharing = clipboard == null ? Task.CompletedTask : ShareClipboard(clipboard,stop);
        try
        {
            while (true)
            {
                var (action,payload) = await framed.ReadPdu(stop);
                if (IsDemandActive(payload))
                {
                    // Some servers (FreeRDP's shadow server among them) start a new activation without
                    // a Deactivate All first, which the active stage refuses to decode.
                    await Reactivate(stop,payload);
                    continue;
                }
                ActiveStageOutputIterator outputs;
                lock (stage) outputs = active.Process(image,action,payload);
                if (!await Handle(outputs,stop)) return;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or ObjectDisposedException or EndOfStreamException)
        {
            if (!stop.IsCancellationRequested) throw new RemoteDesktopException(RemoteDesktopFailure.Unreachable,e.Message,e);
        }
        finally
        {
            linked.Cancel();
            try { await sharing; }
            catch (Exception) { }
        }
    }

    // Local clipboard changes and data requests reach the server through the active stage.
    private async Task ShareClipboard(SharedClipboard board, CancellationToken token)
    {
        var timeouts = System.Diagnostics.Stopwatch.StartNew();
        while (!token.IsCancellationRequested)
        {
            await Task.Delay(100,token).ContinueWith(_ => { },TaskScheduler.Default);
            if (token.IsCancellationRequested) return;
            try
            {
                ClipboardMessage? message;
                while ((message = board.Next()) != null)
                {
                    VecU8 frame;
                    using (message) lock (stage) frame = active.SubmitClipboardMessage(message);
                    using (frame) if (frame.Size > 0) await Send(frame);
                }
                if (timeouts.Elapsed >= TimeSpan.FromSeconds(5))
                {
                    timeouts.Restart();
                    VecU8 frame;
                    lock (stage) frame = active.DriveClipboardTimeouts();
                    using (frame) if (frame.Size > 0) await Send(frame);
                }
            }
            catch (IronRdpException) { }
        }
    }

    // Presses the keys in order and releases them in reverse, for combinations the local desktop keeps.
    public void Press(params ushort[] scancodes)
    {
        foreach (var code in scancodes) Key(code,true);
        for (var i = scancodes.Length - 1; i >= 0; i--) Key(scancodes[i],false);
    }

    private async Task<bool> Handle(ActiveStageOutputIterator outputs, CancellationToken token)
    {
        using (outputs)
        while (!outputs.IsEmpty())
        {
            using var output = outputs.Next()!;
            switch (output.EnumType)
            {
                case ActiveStageOutputType.Terminate:
                    return false;
                case ActiveStageOutputType.ResponseFrame:
                    using (var frame = output.ResponseFrame) await Send(frame);
                    break;
                case ActiveStageOutputType.GraphicsUpdate:
                    Interlocked.Increment(ref version);
                    Changed?.Invoke();
                    break;
                case ActiveStageOutputType.DeactivateAll:
                    await Reactivate(token);
                    break;
            }
        }
        return true;
    }

    // The server changed the desktop (for example after a resize): run the activation again.
    private async Task Reactivate(CancellationToken token, byte[]? demandActive = null)
    {
        ConnectionActivationSequence sequence;
        lock (stage) sequence = active.CreateConnectionActivation();
        {
            var buffer = WriteBuf.New();
            if (demandActive != null)
            {
                buffer.Clear();
                var written = sequence.Step(demandActive,buffer);
                if (written.Size.IsSome())
                {
                    var reply = new byte[(int)written.Size.Get()];
                    buffer.ReadIntoBuf(reply);
                    await framed.Write(reply);
                }
            }
            while (sequence.State.Type != ConnectionActivationStateType.Finalized)
                await Connection.SingleSequenceStep(sequence,buffer,framed,token);
            var done = sequence.State.Finalized;
            lock (stage)
            {
                var size = done.DesktopSize;
                var previous = image;
                image = DecodedImage.New(PixelFormat.RgbA32,size.Width,size.Height);
                previous.Dispose();
                Width = size.Width;
                Height = size.Height;
                active.Reactivate(sequence.IoChannelId,sequence.UserChannelId,done.ShareId,done.EnableServerPointer,
                    done.PointerSoftwareRendering,done.StaticChannelChunkSize,done.WindowSupportLevel);
                active.EnableServerPointer = done.EnableServerPointer;
                softwarePointer = done.PointerSoftwareRendering;
            }
        }
        Interlocked.Increment(ref version);
        Changed?.Invoke();
    }

    // A slow-path Share Control PDU of type Demand Active: TPKT, X.224 data, MCS Send Data
    // Indication, then the share control header (totalLength, pduType).
    public static bool IsDemandActive(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 7 || frame[0] != 3 || frame[4] != 2 || frame[5] != 0xF0 || frame[6] != 0x80) return false;
        var at = 7;
        if (frame.Length < at + 6 || frame[at] >> 2 != 26) return false;
        at += 6; // MCS type, initiator, channel id, priority and segmentation
        if (frame.Length <= at) return false;
        at += (frame[at] & 0x80) != 0 ? 2 : 1; // PER length
        if (frame.Length < at + 4) return false;
        var type = frame[at + 2] | frame[at + 3] << 8;
        return (type & 0x0F) == 1;
    }

    // Copies the whole desktop image when it changed since the given version.
    public bool CopyTo(ref byte[] target, ref long seen, out int width, out int height)
    {
        lock (stage)
        {
            width = Width;
            height = Height;
            var current = Interlocked.Read(ref version);
            if (current == seen && target.Length == width * height * 4) return false;
            if (target.Length != width * height * 4) target = new byte[width * height * 4];
            image.FillData(target);
            seen = current;
            return true;
        }
    }

    public void MouseMove(int x, int y) =>
        Apply(MousePosition.New((ushort)Math.Clamp(x,0,Width - 1),(ushort)Math.Clamp(y,0,Height - 1)).AsMoveOperation());

    // button: 1 left, 2 middle, 3 right, 8 back, 9 forward (X11 numbering, as GTK reports it).
    public void MouseButton(int button, bool pressed)
    {
        MouseButtonType? type = button switch
        {
            1 => MouseButtonType.Left, 2 => MouseButtonType.Middle, 3 => MouseButtonType.Right,
            8 => MouseButtonType.X1, 9 => MouseButtonType.X2, _ => null
        };
        if (type is not { } known) return;
        lock (heldKeys) _ = pressed ? heldButtons.Add(button) : heldButtons.Remove(button);
        var mouse = Devolutions.IronRdp.MouseButton.New(known);
        Apply(pressed ? mouse.AsOperationMouseButtonPressed() : mouse.AsOperationMouseButtonReleased());
    }

    // units: 120 per notch, positive away from the user (up) or to the right.
    public void Wheel(int units, bool vertical) =>
        Apply(WheelRotations.New(vertical,(short)Math.Clamp(units,short.MinValue,short.MaxValue)).AsOperation());

    // PC/AT set 1 scan code; extended keys carry 0xE0 in the high byte (for example 0xE048 for Up).
    public void Key(ushort scancode, bool pressed)
    {
        lock (heldKeys) _ = pressed ? heldKeys.Add(scancode) : heldKeys.Remove(scancode);
        var code = Scancode.FromU16(scancode);
        Apply(pressed ? code.AsOperationKeyPressed() : code.AsOperationKeyReleased());
    }

    // Releases every key and button still held, for example when the view loses focus.
    public void ReleaseAll()
    {
        ushort[] keys;
        int[] buttons;
        lock (heldKeys)
        {
            keys = [.. heldKeys];
            buttons = [.. heldButtons];
        }
        foreach (var key in keys) Key(key,false);
        foreach (var button in buttons) MouseButton(button,false);
    }

    private readonly HashSet<ushort> heldKeys = [];
    private readonly HashSet<int> heldButtons = [];

    private void Apply(Operation operation)
    {
        FastPathInputEventIterator events;
        lock (stage) events = input.Apply(operation);
        Write(events);
    }

    private void Write(FastPathInputEventIterator events)
    {
        {
            if (softwarePointer)
            {
                // The pointer is drawn into the image, so the stage moves it before the frame is sent.
                ActiveStageOutputIterator outputs;
                lock (stage) outputs = active.ProcessFastpathInput(image,events);
                _ = Handle(outputs,lifetime.Token).ContinueWith(_ => { },TaskScheduler.Default);
                return;
            }
            using var frame = events.Encode();
            _ = Send(frame);
        }
    }

    // Asks the server to change the desktop size (Display Control channel); it answers by reactivating.
    public void Resize(int width, int height)
    {
        ActiveStageOutputIterator? outputs;
        lock (stage) outputs = active.EncodedResize((uint)Math.Clamp(width & ~1,200,8192),(uint)Math.Clamp(height,200,8192));
        if (outputs != null) _ = Handle(outputs,lifetime.Token).ContinueWith(_ => { },TaskScheduler.Default);
    }

    private async Task Send(VecU8 frame)
    {
        var bytes = new byte[frame.Size];
        frame.Fill(bytes);
        await writing.WaitAsync();
        try { await framed.Write(bytes); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        finally { writing.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (lifetime.IsCancellationRequested) return;
        try
        {
            ActiveStageOutputIterator outputs;
            lock (stage) outputs = active.GracefulShutdown();
            using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await Handle(outputs,quick.Token);
        }
        catch (Exception) { }
        lifetime.Cancel();
        try { framed.GetInner().Item1.Dispose(); }
        catch (Exception) { }
        lock (stage)
        {
            active.Dispose();
            image.Dispose();
        }
        clipboard?.Dispose();
    }
}
