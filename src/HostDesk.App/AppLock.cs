using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HostDesk.Core;
using Microsoft.Win32;

namespace HostDesk.App;

internal sealed class AppLock(Grid root, FrameworkElement browser, EmbeddedRdp rdp, PasswordSafe safe,
    Store store, Func<string,string> translate, System.Text.Json.JsonElement palette)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct InputInfo { public uint Size,Time; }
    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref InputInfo input);
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private Grid? overlay;
    private int generation;
    public bool IsLocked => overlay != null;
#if WINDOWS_SMOKE
    public async Task VerifyLock()
    {
        var credential = Guid.NewGuid().ToString();
        await Task.Run(() => safe.Configure("",credential));
        Lock();
        if (!IsLocked || !safe.Locked || browser.IsVisible || !rdp.Locked) throw new InvalidOperationException("Lock failed.");
        var panel = (StackPanel)overlay!.Children[0];
        var field = panel.Children.OfType<PasswordBox>().Single();
        var button = panel.Children.OfType<Button>().Single();
        field.Password = credential;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 100 && IsLocked; i++) await Task.Delay(100);
        if (IsLocked || safe.Locked || !browser.IsVisible || rdp.Locked) throw new InvalidOperationException("Unlock failed.");
    }
#endif

    public void Start()
    {
        timer.Tick += (_,_) =>
        {
            var input = new InputInfo { Size = (uint)Marshal.SizeOf<InputInfo>() };
            if (store.Current.LockMinutes > 0 && GetLastInputInfo(ref input) &&
                unchecked((uint)Environment.TickCount - input.Time) >= store.Current.LockMinutes * 60000 && !IsLocked) Lock();
        };
        SystemEvents.SessionSwitch += SessionSwitch;
        timer.Start();
    }

    private void SessionSwitch(object sender,SessionSwitchEventArgs args)
    {
        if (args.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect)
            root.Dispatcher.InvokeAsync(Lock);
    }

    public event Action? Locking;
    public void Lock()
    {
        generation++;
        if (IsLocked || !safe.Configured) return;
        browser.Visibility = Visibility.Hidden;
        rdp.Locked = true;
        rdp.Refresh();
        byte[]? ticket = null;
        try
        {
            if (store.Current.Preferences.GetValueOrDefault("hello") == "true") ticket = safe.Suspend();
        }
        catch (System.Security.Cryptography.CryptographicException) { }
        finally { safe.Dispose(); }
        Locking?.Invoke();
        var field = new PasswordBox { Height = 36, Padding = new Thickness(8), MaxLength = 1024 };
        System.Windows.Automation.AutomationProperties.SetName(field,translate("master"));
        var submit = new Button { Content = translate("unlock"), Margin = new Thickness(0,12,0,0), IsDefault = true };
        submit.SetResourceReference(Control.BackgroundProperty,"button.primary.bg");
        submit.SetResourceReference(Control.ForegroundProperty,"button.primary.text");
        submit.BorderBrush = Brushes.Transparent;
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,8,0,0) };
        var panel = new StackPanel { Width = 280, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = "HostDesk", FontWeight = FontWeights.SemiBold, FontSize = 28 };
        title.SetResourceReference(TextBlock.ForegroundProperty,"accent");
        var prompt = new TextBlock { Text = translate("master"), Margin = new Thickness(0,20,0,6) };
        prompt.SetResourceReference(TextBlock.ForegroundProperty,"text.primary");
        error.SetResourceReference(TextBlock.ForegroundProperty,"error");
        panel.Children.Add(title);
        panel.Children.Add(prompt);
        panel.Children.Add(field);
        panel.Children.Add(submit);
        panel.Children.Add(error);
        var close = new Button { Content = translate("close"), HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12), Padding = new Thickness(12,5,12,5) };
        close.Click += (_,_) => Application.Current.MainWindow.Close();
        overlay = new Grid { Children = { panel,close } };
        AppDialog.ApplyPalette(overlay,palette.GetProperty(store.Current.Theme));
        overlay.SetResourceReference(Panel.BackgroundProperty,"surface.1");
        root.Children.Add(overlay);
        field.Focus();
        submit.Click += async (_,_) => await Unlock(false);
        if (ticket != null)
        {
            var hello = new Button { Content="Windows Hello", Margin=new Thickness(0,8,0,0) };
            hello.Click += async (_,_) => await Unlock(true);
            panel.Children.Add(hello);
        }
        async Task Unlock(bool useHello)
        {
            if (!submit.IsEnabled) return;
            submit.IsEnabled = field.IsEnabled = false;
            error.Text = translate("busy");
            var attempt = generation;
            var value = field.Password;
            field.Clear();
            try
            {
                if (useHello)
                {
                    if (!await Hello.Verify(Application.Current.MainWindow)) throw new UnauthorizedAccessException();
                    await Task.Run(() => safe.Resume(ticket!));
                }
                else await Task.Run(() => safe.Unlock(value));
                if (attempt != generation)
                {
                    safe.Dispose();
                    error.Text = "";
                    field.IsEnabled = submit.IsEnabled = true;
                    return;
                }
                if (ticket != null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(ticket);
                root.Children.Remove(overlay);
                overlay = null;
                browser.Visibility = Visibility.Visible;
                rdp.Locked = false;
                rdp.Refresh();
                browser.Focus();
            }
            catch
            {
                error.Text = translate(useHello ? "helloFailed" : "wrongMaster");
                await Task.Delay(750);
                field.IsEnabled = submit.IsEnabled = true;
                Keyboard.Focus(field);
            }
        }
    }
}
