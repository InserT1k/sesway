using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Sesway.App;

// Compiled exclusively in the separate Windows CI smoke build.
public partial class App
{
    private static string Report => Path.GetFullPath("artifacts/smoke");

    private async Task TestSignedUpdate(string signedPackage)
    {
        Directory.CreateDirectory(Report);
        Directory.CreateDirectory(Local);
        int exit = 1;
        try
        {
            var prompted = false;
            var result = await OfflineInstaller.Prepare(signedPackage,Local,(version,publisher) =>
            {
                var current = typeof(App).Assembly.GetName().Version!;
                if (version != $"{current.Major}.{current.Minor}.{current.Build+1}" || publisher != "CN=Sesway CI Fixture")
                    throw new InvalidDataException("Unexpected signed update metadata.");
                prompted = true;
                return Task.FromResult(false);
            },default);
            if (result || !prompted) throw new InvalidOperationException("Expected a validated and cancelled update.");
            var unsigned = Environment.GetEnvironmentVariable("SESWAY_SMOKE_UNSIGNED")!;
            try
            {
                await OfflineInstaller.Prepare(unsigned,Local,
                    (_,_) => throw new InvalidOperationException("Unsigned packages must not request installation."),default);
                throw new InvalidOperationException("Unsigned MSI was accepted.");
            }
            catch (IOException error) when (error.Message == "updateSigned") { }
            File.WriteAllText(Path.Combine(Report,"update-passed.txt"),
                "Validated signed MSI metadata, cancelled installation and refused unsigned MSI.");
            exit = 0;
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(Report,"update-error.txt"),error.Message + " " + error.Data["verification"] + "\n" + error);
        }
        finally
        {
            Directory.Delete(Local,true);
            Shutdown(exit);
        }
    }

    private async Task Smoke(CoreWebView2 web)
    {
        Directory.CreateDirectory(Report);
        var step = "Loading the native window";
        async Task WaitFor(string condition)
        {
            for (int attempt = 0; attempt < 100; attempt++)
            {
                if (await web.ExecuteScriptAsync($"Boolean({condition})") == "true") return;
                await Task.Delay(200);
            }
            throw new TimeoutException(step);
        }
        try
        {
            using (var browser = System.Diagnostics.Process.GetProcessById((int)web.BrowserProcessId))
            {
                var expected = Path.Combine(AppContext.BaseDirectory,"WebView2Runtime","msedgewebview2.exe");
                if (!string.Equals(browser.MainModule?.FileName,expected,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("WebView2 did not start from the bundled folder.");
                // Single-file publish: .NET is linked into Sesway.App.exe, so no separate runtime may be loaded.
                var runtime = System.Diagnostics.Process.GetCurrentProcess().Modules
                    .Cast<System.Diagnostics.ProcessModule>().FirstOrDefault(module => module.ModuleName is "coreclr.dll" or "hostfxr.dll");
                if (runtime != null || typeof(object).Assembly.Location.Length != 0)
                    throw new InvalidOperationException(".NET did not start from the single-file executable.");
            }
            await WaitFor("document.querySelector('#empty h1') && !document.body.hidden");
            step = "Offline CodeMirror and native resource counters";
            await WaitFor("typeof SeswayEditor?.EditorView === 'function' && document.querySelectorAll('footer .metric').length === 4");
            step = "WSL discovery and selection";
            var installed = WslDiscovery.Read();
            await WaitFor("document.querySelector('.wslLauncher .launcher')");
            await web.ExecuteScriptAsync("document.querySelector('.wslLauncher .icon').click()");
            await WaitFor(installed.Names.Length == 0
                ? "document.querySelector('dialog pre')?.textContent.includes('wsl --list')"
                : "document.querySelector('dialog select option')");
            await web.ExecuteScriptAsync("document.querySelector('dialog .buttons button').click()");
            await WaitFor("!document.querySelector('dialog')");
            File.WriteAllText(Path.Combine(Report,"wsl.txt"),$"Launcher and discovery OK. Registered distributions: {installed.Names.Length}.");
            step = "Embedded RDP control, settings and event bindings";
            rdp.Position("test",300,110,640,480);
            await rdp.Run("test",new Sesway.Core.Profile("test","localhost","fixture",3389,
                Rdp:new Sesway.Core.Rdp(Gateway:"gateway.example.test")),Sesway.Core.RdpCredential.Stored(Guid.NewGuid().ToString()),() => {},default,() => Task.CompletedTask,true);
            step = "RDP control reaches a loopback listener and reports a failed handshake";
            using (var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0))
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(18)))
            {
                // The connection animation is in WebView2 until login completes.
                rdp.Position("",0,0,0,0);
                listener.Start();
                var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
                var connect = rdp.Run("test",new Sesway.Core.Profile("test","127.0.0.1","fixture",port,
                    Rdp:new Sesway.Core.Rdp()),Sesway.Core.RdpCredential.Entered(Guid.NewGuid().ToString(),false,true),() => {},deadline.Token,() => Task.CompletedTask);
                var accepted = listener.AcceptTcpClientAsync(deadline.Token).AsTask();
                if (await Task.WhenAny(connect,accepted)==connect) await connect;
                using (var client = await accepted)
                {
                    await client.GetStream().ReadExactlyAsync(new byte[1],deadline.Token);
                    rdp.Position("test",300,110,640,480);
                    listener.Stop();
                }
                try { await connect; throw new InvalidOperationException("Unauthenticated desktop accepted."); }
                catch (RdpFailure failure) when (!failure.Timeout) { }
            }
            step = "ActiveX offers a choice for a private RDP certificate";
            await RdpPrompt.Verify(rdp,Report);
            step = "Confirmed RDP certificate passes, any other is refused without a Windows prompt";
            await RdpTrust.Run(rdp,Report);
            step = "New profile";
            await web.ExecuteScriptAsync("document.querySelector('#empty .primary').click()");
            await WaitFor("document.querySelector('dialog select')");
            await web.ExecuteScriptAsync("""
                const protocol = document.querySelector('dialog select');
                protocol.value = 'localPS';
                protocol.dispatchEvent(new Event('change'));
                document.querySelector('dialog input').value = 'Windows PowerShell';
                document.querySelector('dialog button[value=save]').click();
                """);
            step = "Saving the local profile";
            await WaitFor("document.querySelector('#tree .item') && !document.querySelector('dialog')");
            await web.ExecuteScriptAsync("document.querySelector('#tree .item').dispatchEvent(new MouseEvent('dblclick'))");
            step = "PowerShell prompt via ConPTY";
            await WaitFor("document.querySelector('.xterm-rows')?.textContent.includes('PS ')");
            step = "Ctrl+C copies the selected terminal text to the Windows clipboard";
            System.Windows.Clipboard.Clear();
            await web.ExecuteScriptAsync("""
                void import('./sessions.js').then(m => {
                  m.active.term.selectAll();
                  m.active.term.textarea.dispatchEvent(new KeyboardEvent('keydown',
                    { key:'c',code:'KeyC',keyCode:67,ctrlKey:true,bubbles:true,cancelable:true }));
                });
                """);
            await WaitFor("document.querySelector('.terminalToast')");
            if (!System.Windows.Clipboard.GetText().Contains("PS ")) throw new InvalidOperationException("Terminal text was not copied.");
            step = "Detaching and docking PowerShell without restarting the session";
            await web.ExecuteScriptAsync("void import('./sessions.js').then(m => m.detach())");
            await WaitFor("!document.querySelector('#panes .pane')");
            if (terminalWindow?.IsVisible != true) throw new InvalidOperationException("Missing terminal window");
            terminalWindow.Close();
            await WaitFor("document.querySelector('#panes .xterm-rows')?.textContent.includes('PS ')");
            foreach (var width in new[] { 1280, 768, 390 })
            {
                MainWindow.Width = width;
                MainWindow.Height = width == 390 ? 480 : 800;
                foreach (var theme in new[] { "dark", "light" })
                {
                    step = $"{theme}-{width}";
                    await web.ExecuteScriptAsync($"if (!document.body.classList.contains('{theme}')) document.querySelector('#bar button[title*=\"Ctrl+Shift+L\"]').click()");
                    await WaitFor($"document.body.classList.contains('{theme}') && innerWidth <= {width} && document.documentElement.scrollWidth <= innerWidth");
                    await Task.Delay(350);
                    if (width == 390)
                    {
                        step = "Cancel themed window close · " + theme;
                        var check = Dispatcher.InvokeAsync(() =>
                        {
                            var dialog = MainWindow.OwnedWindows.OfType<AppDialog>().Single();
                            try
                            {
                                if (dialog.Accept.IsDefault || !dialog.Cancel.IsCancel ||
                                    dialog.Heading.Text != Text("exitTitle") || dialog.Description.Text != Text("exitSessions") ||
                                    dialog.Width > MainWindow.ActualWidth || dialog.ActualHeight > MainWindow.ActualHeight)
                                    throw new InvalidOperationException("Invalid confirmation layout or action.");
                                var bg = (System.Windows.Media.SolidColorBrush)dialog.Accept.Background;
                                if (!bg.Color.ToString().EndsWith(palette.GetProperty(theme).GetProperty("button.danger.bg").GetString()![1..],
                                        StringComparison.OrdinalIgnoreCase))
                                    throw new InvalidOperationException("Unexpected dialog palette.");
                                var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)dialog.ActualWidth,
                                    (int)Math.Ceiling(dialog.ActualHeight),96,96,System.Windows.Media.PixelFormats.Pbgra32);
                                image.Render(dialog);
                                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
                                using var png = File.Create(Path.Combine(Report,"exit-"+theme+".png"));
                                encoder.Save(png);
                            }
                            finally { dialog.DialogResult = false; }
                        },System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        MainWindow.Close();
                        await check.Task;
                        if (exiting || !controller.Active) throw new InvalidOperationException("Close cancelled a live session.");
                        step = $"{theme}-{width}";
                    }
                    await using var output = File.Create(Path.Combine(Report,step + ".png"));
                    await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,output);
                }
            }
            step = "Locking and unlocking a live console with DPAPI and master password";
            await appLock.VerifyLock();
            step = "Offline updater rejects an unsigned Sesway process";
            try
            {
                await OfflineInstaller.Prepare(Path.Combine(Local,"untrusted.msi"),Local,
                    (_,_) => throw new InvalidOperationException("Rejected packages must not request installation."),default);
                throw new InvalidOperationException("Unsigned image was accepted.");
            }
            catch (IOException error) when (error.Message == "updateSigned") { }
            File.WriteAllText(Path.Combine(Report,"passed.txt"),"WPF, WebView2, embedded RDP setup, lock, unlock and PowerShell ran. Unsigned update was refused.");
            exiting = true;
            await controller.Stop();
            view.Dispose();
            Shutdown(0);
        }
        catch (Exception error)
        {
            var state = await web.ExecuteScriptAsync("({title:document.title, ready:document.readyState, notice:document.querySelector('#notice')?.textContent, tab:document.querySelector('.pane .row')?.textContent})");
            File.WriteAllText(Path.Combine(Report,"error.txt"),step + (error is RdpFailure failure ? $" ({failure.Reason}, {failure.Extended})" : "") + " " + error.GetType().Name + " " + error.Message + " " + error.StackTrace?.Split((char)10).FirstOrDefault(line => line.Contains("EmbeddedRdp")) + " " + state);
            exiting = true;
            Shutdown(1);
        }
    }
}
