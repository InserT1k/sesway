// Experiment: how the Windows RDP ActiveX behaves against Linux RDP servers (xrdp and a
// FreeRDP-based server with NLA, the same stack as GNOME Remote Desktop). Loopback only.
using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Win32;

static class Program
{
    static readonly List<string> log = [];
    static string outDir = "";
    static void Log(string s) { lock (log) { log.Add(s); File.WriteAllLines(Path.Combine(outDir, "result.txt"), log); } }

    [STAThread]
    static void Main(string[] args)
    {
        outDir = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(outDir);
        var cases = File.ReadAllLines(args[0]).Where(l => l.Trim().Length > 0 && !l.StartsWith('#')).ToArray();
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        var form = new Form { Width = 1100, Height = 860, StartPosition = FormStartPosition.Manual, Location = new Point(20, 20), Text = "probe" };
        form.Shown += async (_, _) =>
        {
            foreach (var c in cases)
            {
                try { await Case(form, c.Split('|')); }
                catch (Exception e) { Log($"{c.Split('|')[0]}: probe error {e.GetType().Name} {e.Message}"); }
            }
            form.Close();
        };
        Application.Run(form);
    }

    sealed class Client(string clsid) : AxHost(clsid)
    {
        public object Instance => GetOcx() ?? throw new InvalidOperationException();
    }

    [ComImport, Guid("2F079C4C-87B2-4AFD-97AB-20CDB43038AE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface INonScriptable
    {
        [PreserveSig] int S1(IntPtr a); [PreserveSig] int S2(IntPtr a); [PreserveSig] int S3(IntPtr a);
        [PreserveSig] int S4(IntPtr a); [PreserveSig] int S5(IntPtr a); [PreserveSig] int S6(IntPtr a);
        [PreserveSig] int S7(IntPtr a); [PreserveSig] int S8(IntPtr a); [PreserveSig] int S9(IntPtr a);
        [PreserveSig] int ResetPassword();
        [PreserveSig] int NotifyRedirectDeviceChange(IntPtr w, IntPtr l);
        [PreserveSig] int SendKeys(int count, [MarshalAs(UnmanagedType.LPArray)] short[] up, [MarshalAs(UnmanagedType.LPArray)] int[] data);
    }

    [ComImport, Guid("B3378D90-0728-45C7-8ED7-B6159FB92219"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface INonScriptable3
    {
        [PreserveSig] int S1(IntPtr a); [PreserveSig] int S2(IntPtr a); [PreserveSig] int S3(IntPtr a);
        [PreserveSig] int S4(IntPtr a); [PreserveSig] int S5(IntPtr a); [PreserveSig] int S6(IntPtr a);
        [PreserveSig] int S7(IntPtr a); [PreserveSig] int S8(IntPtr a); [PreserveSig] int S9(IntPtr a);
        [PreserveSig] int S10(); [PreserveSig] int S11(IntPtr w, IntPtr l); [PreserveSig] int S12(int c, IntPtr u, IntPtr d);
        [PreserveSig] int S13(IntPtr a); [PreserveSig] int S14(IntPtr a);
        [PreserveSig] int PutShowRedirectionWarningDialog(short v); [PreserveSig] int GetShowRedirectionWarningDialog(out short v);
        [PreserveSig] int PutPromptForCredentials(short v); [PreserveSig] int GetPromptForCredentials(out short v);
        [PreserveSig] int PutNegotiateSecurityLayer(short v); [PreserveSig] int GetNegotiateSecurityLayer(out short v);
        [PreserveSig] int PutEnableCredSspSupport(short v); [PreserveSig] int GetEnableCredSspSupport(out short v);
    }

    [ComImport, Guid("4F6996D5-D7B1-412C-B0FF-063718566907"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface INonScriptable5
    {
        // 42 slots before AllowCredentialSaving (put = slot 43).
        [PreserveSig] int A01(); [PreserveSig] int A02(); [PreserveSig] int A03(); [PreserveSig] int A04(); [PreserveSig] int A05(); [PreserveSig] int A06();
        [PreserveSig] int A07(); [PreserveSig] int A08(); [PreserveSig] int A09(); [PreserveSig] int A10(); [PreserveSig] int A11(); [PreserveSig] int A12();
        [PreserveSig] int A13(); [PreserveSig] int A14(); [PreserveSig] int A15(); [PreserveSig] int A16(); [PreserveSig] int A17(); [PreserveSig] int A18();
        [PreserveSig] int A19(); [PreserveSig] int A20(); [PreserveSig] int A21(); [PreserveSig] int A22(); [PreserveSig] int A23(); [PreserveSig] int A24();
        [PreserveSig] int A25(); [PreserveSig] int A26(); [PreserveSig] int A27(); [PreserveSig] int A28(); [PreserveSig] int A29(); [PreserveSig] int A30();
        [PreserveSig] int A31(); [PreserveSig] int A32(); [PreserveSig] int A33(); [PreserveSig] int A34(); [PreserveSig] int A35(); [PreserveSig] int A36();
        [PreserveSig] int A37(); [PreserveSig] int A38(); [PreserveSig] int A39(); [PreserveSig] int A40(); [PreserveSig] int A41(); [PreserveSig] int A42();
        [PreserveSig] int PutAllowCredentialSaving(short v); [PreserveSig] int GetAllowCredentialSaving(out short v);
        [PreserveSig] int B45(); [PreserveSig] int B46(); [PreserveSig] int B47(); [PreserveSig] int B48(); [PreserveSig] int B49(); [PreserveSig] int B50();
        [PreserveSig] int B51(); [PreserveSig] int B52(); [PreserveSig] int B53(); [PreserveSig] int B54(); [PreserveSig] int B55(); [PreserveSig] int B56();
        [PreserveSig] int B57(); [PreserveSig] int B58(); [PreserveSig] int B59(); [PreserveSig] int B60();
        [PreserveSig] int PutAllowPromptingForCredentials(short v); [PreserveSig] int GetAllowPromptingForCredentials(out short v);
    }

    static readonly Guid Events = new("336d5562-efa8-482e-8cb3-c5c0fc7a7db6");

    static async Task<(string Hash, string Info)> Inspect(int port)
    {
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", port);
        var stream = client.GetStream();
        byte[] request = [3, 0, 0, 19, 14, 0xe0, 0, 0, 0, 0, 0, 1, 0, 8, 0, 11, 0, 0, 0];
        await stream.WriteAsync(request);
        var reply = new byte[19];
        await stream.ReadExactlyAsync(reply.AsMemory(0, 4));
        int length = BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(2));
        if (length != 19) return ("", $"reply length {length}");
        await stream.ReadExactlyAsync(reply.AsMemory(4));
        var info = $"type={reply[11]} flags=0x{reply[12]:x2} selected={BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(15))}";
        string hash = "";
        using var tls = new SslStream(stream, false, (_, cert, _, errors) =>
        {
            if (cert is X509Certificate2 leaf)
            {
                hash = leaf.GetCertHashString(HashAlgorithmName.SHA256);
                info += $" subject='{leaf.Subject}' issuer='{leaf.Issuer}' until={leaf.NotAfter:yyyy-MM-dd} errors={errors}";
            }
            return true;
        });
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "127.0.0.1" });
        return (hash, info);
    }

    delegate bool Visitor(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visitor visit, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr window, Visitor visit, IntPtr data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window, int message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

    static string Dialogs(bool close)
    {
        var found = new List<string>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            var cls = new StringBuilder(32);
            GetClassName(h, cls, 32);
            if (pid == Environment.ProcessId && IsWindowVisible(h) && cls.ToString() == "#32770")
            {
                var texts = new List<string>();
                EnumChildWindows(h, (c, _) =>
                {
                    var t = new StringBuilder(300);
                    GetWindowText(c, t, 300);
                    if (t.Length > 0) texts.Add(t.ToString().Replace("\r", " ").Replace("\n", " "));
                    return true;
                }, IntPtr.Zero);
                found.Add(string.Join(" | ", texts));
                if (close) PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero);
            }
            return true;
        }, IntPtr.Zero);
        return string.Join(" || ", found);
    }

    static string Shot(Control control, string name)
    {
        using var bmp = new Bitmap(Math.Max(1, control.Width), Math.Max(1, control.Height));
        using (var g = Graphics.FromImage(bmp))
            g.CopyFromScreen(control.PointToScreen(Point.Empty), Point.Empty, bmp.Size);
        bmp.Save(Path.Combine(outDir, name + ".png"), ImageFormat.Png);
        var colors = new HashSet<int>();
        long dark = 0, total = 0;
        for (int y = 0; y < bmp.Height; y += 7)
            for (int x = 0; x < bmp.Width; x += 7)
            {
                var p = bmp.GetPixel(x, y);
                colors.Add(p.ToArgb());
                if (p.R + p.G + p.B < 30) dark++;
                total++;
            }
        return $"colors={colors.Count} dark={100 * dark / Math.Max(1, total)}%";
    }

    static async Task Case(Form form, string[] f)
    {
        string label = f[0]; int port = int.Parse(f[1]); string user = f[2], password = f[3];
        bool credSsp = f[4] == "1"; int seconds = int.Parse(f[5]); bool keys = f.Length > 6 && f[6] == "1";
        bool xi = f.Length > 6 && f[6] == "xi"; string hashMode = f.Length > 7 ? f[7] : "right";
        var start = DateTime.UtcNow;
        string T() => $"{(DateTime.UtcNow - start).TotalSeconds,5:0.0}s";
        void L(string s) => Log($"{label} {T()} {s}");

        var (hash, info) = await Inspect(port);
        L("probe " + info);
        using (var entry = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Terminal Server Client\Servers\127.0.0.1"))
        {
            var bytes = Convert.FromHexString(hash);
            if (hashMode == "wrong") bytes[0] ^= 0xff;
            if (hashMode == "none") entry.DeleteValue("CertHash", false);
            else entry.SetValue("CertHash", bytes, RegistryValueKind.Binary);
        }
        L("hash " + hashMode);

        var type = Type.GetTypeFromProgID("MsRdpClient10NotSafeForScripting")
            ?? Type.GetTypeFromProgID("MsRdpClient9NotSafeForScripting")
            ?? Type.GetTypeFromCLSID(new Guid("A0C63C30-F08D-4AB4-907C-34905D770C7D"))
            ?? throw new InvalidOperationException("no client");
        L("client " + type.GUID);
        using var client = new Client(type.GUID.ToString()) { Dock = DockStyle.Fill };
        form.Controls.Add(client);
        client.CreateControl();
        var instance = client.Instance;
        dynamic rdp = instance;
        var ended = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool loggedIn = false, connected = false;
        Action c1 = () => L("event OnConnecting");
        Action c2 = () => { connected = true; L("event OnConnected"); };
        Action c3 = () => { loggedIn = true; L("event OnLoginComplete"); };
        Action<int> c4 = r => { L($"event OnDisconnected {r}"); ended.TrySetResult(r); };
        Action<int> c10 = r => { L($"event OnFatalError {r}"); ended.TrySetResult(-r); };
        Action<int> c11 = r => L($"event OnWarning {r}");
        Action<int, int> c12 = (w, h) => L($"event OnRemoteDesktopSizeChange {w}x{h}");
        Action c18 = () =>
        {
            L("event OnAuthenticationWarningDisplayed now='" + Dialogs(false) + "'");
            foreach (var ms in new[] { 30, 150, 600 })
                _ = Task.Delay(ms).ContinueWith(_ => form.BeginInvoke(() => L($"dialogs +{ms}ms='" + Dialogs(false) + "'")));
            _ = Task.Delay(2500).ContinueWith(_ => form.BeginInvoke(() => L("closed: '" + Dialogs(true) + "'")));
        };
        Action c19 = () => L("event OnAuthenticationWarningDismissed");
        Action<int> c17 = r => L($"event OnLogonError {r}");
        ComEventsHelper.Combine(instance, Events, 1, c1);
        ComEventsHelper.Combine(instance, Events, 2, c2);
        ComEventsHelper.Combine(instance, Events, 3, c3);
        ComEventsHelper.Combine(instance, Events, 4, c4);
        ComEventsHelper.Combine(instance, Events, 10, c10);
        ComEventsHelper.Combine(instance, Events, 11, c11);
        ComEventsHelper.Combine(instance, Events, 12, c12);
        ComEventsHelper.Combine(instance, Events, 18, c18);
        ComEventsHelper.Combine(instance, Events, 19, c19);
        try { ComEventsHelper.Combine(instance, Events, 23, c17); } catch (Exception e) { L("no OnLogonError " + e.GetType().Name); }

        rdp.Server = "127.0.0.1";
        rdp.UserName = user;
        rdp.DesktopWidth = 1024;
        rdp.DesktopHeight = 768;
        rdp.ColorDepth = 32;
        dynamic advanced = rdp.AdvancedSettings8;
        advanced.RDPPort = port;
        advanced.EnableCredSspSupport = credSsp;
        advanced.AuthenticationLevel = 2u;
        advanced.SmartSizing = true;
        advanced.RedirectClipboard = true;
        advanced.EnableAutoReconnect = false;
        advanced.singleConnectionTimeout = 30;
        advanced.overallConnectionTimeout = 45;
        try { rdp.SecuredSettings3.KeyboardHookMode = 1; L("KeyboardHookMode=1 ok"); } catch (Exception e) { L("KeyboardHookMode " + e.GetType().Name + " " + e.Message); }
        try
        {
            var n3 = (INonScriptable3)instance;
            n3.GetEnableCredSspSupport(out var ssp);
            n3.GetPromptForCredentials(out var prompt0);
            L($"ns3 credssp={ssp} (advanced={(bool)advanced.EnableCredSspSupport}) prompt={prompt0}");
            var n5 = (INonScriptable5)instance;
            n5.GetAllowCredentialSaving(out var saving0);
            n5.GetAllowPromptingForCredentials(out var allow0);
            L($"ns5 saving={saving0} allowPrompting={allow0}");
            if (f.Length > 6 && f[6] == "noprompt")
            {
                L($"ns5 put hr=0x{n5.PutAllowPromptingForCredentials(0):x} 0x{n5.PutAllowCredentialSaving(0):x}");
                n5.GetAllowCredentialSaving(out var saving1);
                n5.GetAllowPromptingForCredentials(out var allow1);
                L($"ns5 now saving={saving1} allowPrompting={allow1}");
            }
        }
        catch (Exception e) { L("ns3 " + e.GetType().Name + " " + e.Message); }
        if (password.Length > 0) advanced.ClearTextPassword = password;
        rdp.Connect();
        for (int i = 0; i < seconds && !ended.Task.IsCompleted; i++)
        {
            await Task.Delay(1000);
            if (i == 6) L("screen " + Shot(client, label + "-6s"));
            if (i == 8 && connected)
            {
                try { rdp.UpdateSessionDisplaySettings(1200u, 700u, 1200u, 700u, 0u, 100u, 100u); L("UpdateSessionDisplaySettings ok"); }
                catch (Exception e) { L("UpdateSessionDisplaySettings " + e.GetType().Name + " " + e.Message); }
            }
            if (i == 10 && keys && connected)
            {
                try
                {
                    client.Focus();
                    var ns = (INonScriptable)instance;
                    // Raw scan codes "ab", then WM_KEYDOWN lParam form "cd" and Enter.
                    L($"SendKeys raw hr=0x{ns.SendKeys(4, [0, -1, 0, -1], [0x1e, 0x1e, 0x30, 0x30]):x}");
                    int K(int sc, bool up) => 1 | sc << 16 | (up ? 3 << 30 : 0);
                    L($"SendKeys lparam hr=0x{ns.SendKeys(6, [0, -1, 0, -1, 0, -1], [K(0x2e,false), K(0x2e,true), K(0x20,false), K(0x20,true), K(0x1c,false), K(0x1c,true)]):x}");
                    int[] cad = [0x1d, 0x38, 0x53, 0x53, 0x38, 0x1d];
                    short[] cadUp = [0, 0, 0, -1, -1, -1];
                    L($"SendKeys ctrl-alt-del hr=0x{ns.SendKeys(cad.Length, cadUp, cad):x}");
                }
                catch (Exception e) { L("SendKeys " + e.GetType().Name + " " + e.Message); }
            }
            if (i == 6 && xi && connected)
            {
                client.Focus();
                var ns = (INonScriptable)instance;
                // Which encoding marks an extended key? Up arrow (E0 48) and left Win (E0 5B).
                (string Name, int Code)[] variants = [("plain48", 0x48), ("e048", 0xE048), ("x148", 0x148), ("bit24-48", 0x48 | 1 << 24),
                    ("plain5b", 0x5B), ("e05b", 0xE05B), ("x15b", 0x15B), ("bit24-5b", 0x5B | 1 << 24), ("plain53", 0x53), ("x153", 0x153)];
                foreach (var (name, code) in variants)
                {
                    L($"xi send {name} hr=0x{ns.SendKeys(2, [0, -1], [code, code]):x}");
                    await Task.Delay(700);
                }
            }
            if (i == 14) L("screen " + Shot(client, label + "-14s"));
        }
        L($"after wait connected={connected} login={loggedIn} Connected={(int)rdp.Connected} dialogs='{Dialogs(true)}'");
        if (!ended.Task.IsCompleted)
        {
            try { rdp.Disconnect(); } catch (Exception e) { L("Disconnect " + e.Message); }
            await Task.WhenAny(ended.Task, Task.Delay(8000));
        }
        if (ended.Task.IsCompleted)
        {
            int reason = ended.Task.Result;
            try
            {
                int ext = (int)rdp.ExtendedDisconnectReason;
                string text = reason > 0 ? (string)rdp.GetErrorDescription((uint)reason, (uint)ext) : "";
                L($"end reason={reason} extended={ext} '{text}'");
            }
            catch (Exception e) { L($"end reason={reason} ({e.GetType().Name})"); }
        }
        else L("never ended");
        form.Controls.Remove(client);
    }
}
