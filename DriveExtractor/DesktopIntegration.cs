using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Security.Principal;
using System.Windows.Shell;
using Forms = System.Windows.Forms;

namespace DriveExtractor;

internal sealed class SingleInstance : IDisposable
{
    private readonly string channel = $"DriveExtractor-{WindowsIdentity.GetCurrent().User}-{System.Diagnostics.Process.GetCurrentProcess().SessionId}";
    private Mutex? mutex;
    private readonly CancellationTokenSource stop = new();
    public static event Action<string[]>? Received;
    private static readonly System.Collections.Concurrent.ConcurrentQueue<string[]> inbox = new();

    public static void DeliverPending()
    {
        while (inbox.TryDequeue(out var args)) Received?.Invoke(args);
    }

    public bool Forward(string[] args)
    {
        mutex = new Mutex(true, @"Local\" + channel, out bool first);
        if (first) { _ = Listen(stop.Token); return false; }
        using var pipe = new NamedPipeClientStream(".", channel, PipeDirection.Out, PipeOptions.CurrentUserOnly);
        pipe.Connect(5000);
        JsonSerializer.Serialize(pipe, args);
        return true;
    }

    private async Task Listen(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(channel, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                var args = await JsonSerializer.DeserializeAsync<string[]>(pipe, cancellationToken: token).ConfigureAwait(false);
                if (args == null) continue;
                inbox.Enqueue(args);
                if (Received != null) DeliverPending();
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); await Task.Delay(250); }
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        mutex?.Dispose();
        stop.Dispose();
    }
}

internal sealed class DesktopIntegration(IntPtr hwnd, Action restore) : IDisposable
{
    private Forms.NotifyIcon? tray;
    private ITaskbarList3? taskbar;
    private bool unavailable;
    private Action? pause, cancel;
    private ThumbWindow? hook;
    public void Controls(Action toggle, Action stop)
    {
        pause = toggle;
        cancel = stop;
        if (Program.IsTest) return;
        try { hook = new ThumbWindow(hwnd, () => Buttons(true), toggle, stop); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    public void TrayProgress(string title)
    {
        if (tray != null) tray.Text = title[..Math.Min(120,title.Length)];
    }

    private sealed class ThumbWindow : Forms.NativeWindow
    {
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string name);
        private readonly int ready = RegisterWindowMessage("TaskbarButtonCreated");
        private readonly Action init, toggle, stop;
        public ThumbWindow(IntPtr handle,Action created,Action pause,Action cancel)
        {
            init = created; toggle = pause; stop = cancel;
            AssignHandle(handle);
        }
        protected override void WndProc(ref Forms.Message m)
        {
            if (m.Msg == ready) init();
            if (m.Msg == 0x111 && ((m.WParam.ToInt64() >> 16) & 0xFFFF) == 0x1800)
            {
                if ((m.WParam.ToInt64() & 65535) == 401) toggle();
                if ((m.WParam.ToInt64() & 65535) == 402) stop();
            }
            base.WndProc(ref m);
        }
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Thumb
    {
        public uint Mask,Id,Bitmap;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=260)] public string Tip;
        public uint Flags;
    }
    private bool buttonsAdded, showing, paused;
    private readonly Dictionary<char, System.Drawing.Icon> glyphs = [];
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);

    // Taskbar previews are dark in both Windows themes.
    private IntPtr Glyph(char symbol)
    {
        if (glyphs.TryGetValue(symbol, out var icon)) return icon.Handle;
        using var image = new System.Drawing.Bitmap(32, 32);
        using (var canvas = System.Drawing.Graphics.FromImage(image))
        using (var font = new System.Drawing.Font("Segoe MDL2 Assets", 22, System.Drawing.GraphicsUnit.Pixel))
        using (var format = new System.Drawing.StringFormat { Alignment = System.Drawing.StringAlignment.Center, LineAlignment = System.Drawing.StringAlignment.Center })
        {
            canvas.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            canvas.DrawString(symbol.ToString(), font, System.Drawing.Brushes.White, new System.Drawing.RectangleF(0, 0, 32, 32), format);
        }
        return (glyphs[symbol] = System.Drawing.Icon.FromHandle(image.GetHicon())).Handle;
    }
    private void Buttons(bool reset)
    {
        if (reset) buttonsAdded = false;
        if (taskbar == null) return;
        try
        {
            uint flags = showing ? 0u : 8u;
            Thumb[] buttons =
            [
                new() { Mask=14, Id=401, Icon=Glyph(paused ? '\uE768' : '\uE769'), Tip=Localizer.L(paused ? "Resume" : "Pause"), Flags=flags },
                new() { Mask=14, Id=402, Icon=Glyph('\uE71A'), Tip=Localizer.L("Cancel extraction"), Flags=flags }
            ];
            if (!buttonsAdded) taskbar.ThumbBarAddButtons(hwnd,2,buttons);
            else taskbar.ThumbBarUpdateButtons(hwnd,2,buttons);
            buttonsAdded = true;
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    public static void Awake(bool value)
    {
        if (!Program.IsTest) SetThreadExecutionState(value ? 0x80000001u : 0x80000000u);
    }

    public void HideToTray()
    {
        if (tray == null)
        {
            tray = new Forms.NotifyIcon
            {
                Text = Localizer.L("Google Drive Extractor · Click to restore"),
                Icon = new System.Drawing.Icon(Path.Combine(AppContext.BaseDirectory, "DriveExtractor.ico"))
            };
            tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Restore(); };
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add(Localizer.L("Open"),null,(_,_) => Restore());
            menu.Items.Add(Localizer.L("Pause / Resume"),null,(_,_) => pause?.Invoke());
            menu.Items.Add(Localizer.L("Cancel extraction"),null,(_,_) => cancel?.Invoke());
            tray.ContextMenuStrip = menu;
        }
        tray.Visible = true;
    }

    public void Restore()
    {
        if (tray != null) tray.Visible = false;
        restore();
    }

    public static void Power(int choice)
    {
        if (Program.IsTest) return;
        if (choice == 3)
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/s /t 0") { UseShellExecute = false, CreateNoWindow = true });
        else if (!Forms.Application.SetSuspendState(choice == 1 ? Forms.PowerState.Suspend : Forms.PowerState.Hibernate, false, false))
            throw new IOException("Windows could not enter that power state.");
    }

    public static void Publish(IEnumerable<(string Name, string Id)> recents, bool enabled)
    {
        if (Program.IsTest) return;
        var list = new JumpList();
        void Add(string name, string command) => list.JumpItems.Add(new JumpTask
        {
            Title = name, ApplicationPath = Environment.ProcessPath!, Arguments = command, IconResourcePath = Environment.ProcessPath!
        });
        if (enabled)
        {
            Add(Localizer.L("New extraction"), "--new");
            Add(Localizer.L("Queue"), "--queue");
            foreach (var item in recents) Add(item.Name, "--recent " + item.Id);
        }
        list.Apply();
    }

    public void Progress(double value, bool pause)
    {
        if (Program.IsTest || unavailable) return;
        try
        {
            if (taskbar == null)
            {
                var type = Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"))!;
                taskbar = (ITaskbarList3)Activator.CreateInstance(type)!;
                taskbar.HrInit();
            }
            if (showing != (value > 0) || paused != pause || !buttonsAdded) { showing = value > 0; paused = pause; Buttons(false); }
            if (value == 0) TrayProgress(Localizer.L("Google Drive Extractor · Click to restore"));
            taskbar.SetProgressState(hwnd, value == 0 ? 0u : pause ? 8u : 2u);
            if (value > 0) taskbar.SetProgressValue(hwnd, (ulong)(value * 10000), 10000);
        }
        catch (Exception ex) { unavailable = true; System.Diagnostics.Debug.WriteLine(ex); }
    }

    [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEA84"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        void HrInit();
        void AddTab(IntPtr window);
        void DeleteTab(IntPtr window);
        void ActivateTab(IntPtr window);
        void SetActiveAlt(IntPtr window);
        void MarkFullscreenWindow(IntPtr window, bool fullscreen);
        void SetProgressValue(IntPtr window, ulong completed, ulong total);
        void SetProgressState(IntPtr window, uint state);
        void RegisterTab(IntPtr tab,IntPtr parent);
        void UnregisterTab(IntPtr tab);
        void SetTabOrder(IntPtr tab,IntPtr before);
        void SetTabActive(IntPtr tab,IntPtr parent,uint reserved);
        void ThumbBarAddButtons(IntPtr window,uint count,[In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex=1)] Thumb[] buttons);
        void ThumbBarUpdateButtons(IntPtr window,uint count,[In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex=1)] Thumb[] buttons);
    }

    public void Dispose()
    {
        hook?.ReleaseHandle();
        foreach (var icon in glyphs.Values) DestroyIcon(icon.Handle);
        tray?.ContextMenuStrip?.Dispose();
        tray?.Icon?.Dispose();
        tray?.Dispose();
    }
}
