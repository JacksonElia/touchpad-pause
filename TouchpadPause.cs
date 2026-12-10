using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

sealed class TouchpadPause : ApplicationContext
{
    const string Name = "Touchpad Pause";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly NotifyIcon tray = new NotifyIcon();
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly System.Windows.Forms.Timer idle = new System.Windows.Forms.Timer { Interval = 500 };
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly ToolStripMenuItem enabled = new ToolStripMenuItem("Enabled") { Checked = true };
    readonly ToolStripMenuItem quiet = new ToolStripMenuItem("Quiet mode");
    readonly SynapticsPad synaptics;
    readonly KeyboardActivity keyboard;
    long retryCaptureAfter;
    bool paused;

    [STAThread]
    static void Main()
    {
        bool first;
        using (var single = new Mutex(true, @"Local\TouchpadPause.Tray", out first))
        {
            if (!first) return;
            Application.EnableVisualStyles();
            try { using (var app = new TouchpadPause()) Application.Run(app); }
            catch (Exception error) { MessageBox.Show(error.Message, Name); }
        }
    }

    TouchpadPause()
    {
        if ((Pad.State() & 1) == 0)
            throw new InvalidOperationException("A Windows Precision Touchpad is required.");
        keyboard = new KeyboardActivity(OnTyping);
        idle.Tick += delegate { Restore(); };
        enabled.Click += delegate {
            enabled.Checked = !enabled.Checked;
            tray.Text = Name;
            if (!enabled.Checked) Restore();
        };
        menu.Items.Add(enabled);
        synaptics = SynapticsPad.Open();
        if (synaptics != null)
        {
            const string preferences = @"HKEY_CURRENT_USER\Software\TouchpadPause";
            quiet.Checked = Equals(Registry.GetValue(preferences, "QuietMode", 1) ?? 1, 1);
            quiet.Click += delegate {
                Restore();
                if (paused) return;
                quiet.Checked = !quiet.Checked;
                tray.Text = Name;
                Registry.SetValue(preferences, "QuietMode", quiet.Checked ? 1 : 0);
            };
            menu.Items.Add(quiet);
        }
        var startup = new ToolStripMenuItem("Start with Windows");
        menu.Items.Add(startup);
        string command = "\"" + Application.ExecutablePath + "\"";
        menu.Opening += delegate {
            startup.Checked = Equals(Registry.GetValue(@"HKEY_CURRENT_USER\" + RunKey, "TouchpadPause", null), command);
        };
        startup.Click += delegate {
            try {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                    if (startup.Checked) key.DeleteValue("TouchpadPause", false);
                    else key.SetValue("TouchpadPause", command);
            } catch (Exception e) { MessageBox.Show(e.Message, Name); }
        };
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, delegate { ExitThread(); });
        tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        tray.Text = Name;
        tray.ContextMenuStrip = menu;
        tray.Visible = true;
    }

    void OnTyping()
    {
        if (!enabled.Checked) return;
        if (!paused)
        {
            if (Pad.ShortcutHeld()) return;
            if (quiet.Checked)
            {
                if (clock.ElapsedMilliseconds < retryCaptureAfter || (Pad.State() & 8) == 0) return;
                try {
                    synaptics.Acquire();
                    paused = true;
                    tray.Text = Name;
                }
                catch (SystemException) {
                    // A busy driver can accept capture again on a later keystroke.
                    retryCaptureAfter = clock.ElapsedMilliseconds + 150;
                    tray.Text = Name + " (waiting for touchpad)";
                }
            }
            else paused = Pad.SetEnabled(false);
        }
        if (paused) { idle.Stop(); idle.Start(); }
    }

    void Restore()
    {
        idle.Stop();
        if (!paused) return;
        if (quiet.Checked)
        {
            try { synaptics.Release(); paused = false; }
            catch (SystemException) { idle.Start(); }
        }
        else if ((Pad.State() & 8) != 0 || Pad.SetEnabled(true)) paused = false;
        else idle.Start(); // Retry if Windows temporarily rejects the shortcut.
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            keyboard.DestroyHandle();
            Restore();
            if (synaptics != null) synaptics.Dispose();
            idle.Dispose();
            tray.Dispose();
            menu.Dispose();
        }
        base.Dispose(disposing);
    }

}

sealed class SynapticsPad : IDisposable
{
    dynamic api, device;

    public static SynapticsPad Open()
    {
        var pad = new SynapticsPad();
        try {
            var apiType = Type.GetTypeFromProgID("SynCtrl.SynAPICtrl");
            var deviceType = Type.GetTypeFromProgID("SynCtrl.SynDeviceCtrl");
            if (apiType == null || deviceType == null) return null;
            pad.api = Activator.CreateInstance(apiType);
            pad.api.Initialize();
            int handle = pad.api.FindDevice(0, 2, -1); // First Synaptics touchpad.
            if (handle >= 0)
            {
                pad.device = Activator.CreateInstance(deviceType);
                pad.device.Select(handle);
                pad.device.Activate();
                return pad;
            }
        } catch (SystemException) { }
        pad.Dispose();
        return null;
    }

    public void Acquire() { device.Acquire(0); }
    public void Release() { device.Unacquire(); }

    public void Dispose()
    {
        if (device != null)
        {
            try { device.Deactivate(); } catch (SystemException) { }
            Marshal.FinalReleaseComObject((object)device);
            device = null;
        }
        if (api != null) { Marshal.FinalReleaseComObject((object)api); api = null; }
    }
}

sealed class KeyboardActivity : NativeWindow
{
    readonly Action notify;
    public KeyboardActivity(Action notify)
    {
        this.notify = notify;
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // message-only window
        var device = new RawDevice { page = 1, usage = 6, flags = 0x100, target = Handle };
        if (!RegisterRawInputDevices(ref device, 1, Marshal.SizeOf(typeof(RawDevice))))
            throw new Win32Exception();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0xFF) // WM_INPUT
        {
            uint headerSize = (uint)Marshal.SizeOf(typeof(RawHeader));
            uint size = (uint)Marshal.SizeOf(typeof(RawKeyboard));
            RawKeyboard input;
            if (GetRawInputData(m.LParam, 0x10000003, out input, ref size, headerSize) == size
                && input.header.type == 1 && (input.flags & 1) == 0 && IsTypingKey(input.key))
                notify();
        }
        base.WndProc(ref m);
    }

    // Ignore media controls, modifier keys and the F24 used by the touchpad shortcut.
    static bool IsTypingKey(int key)
    {
        return (key >= 0x30 && key <= 0x5A) || (key >= 0x60 && key <= 0x6F)
            || (key >= 0xBA && key <= 0xE2) || key == 8 || key == 9 || key == 13 || key == 32;
    }

    struct RawKeyboard
    {
        public RawHeader header;
        public ushort scan, flags, reserved, key;
        public uint message, extra;
    }
    struct RawDevice { public ushort page, usage; public uint flags; public IntPtr target; }
    struct RawHeader { public uint type, size; public IntPtr device, param; }
    [DllImport("user32", SetLastError = true)]
    static extern bool RegisterRawInputDevices(ref RawDevice device, int count, int size);
    [DllImport("user32")]
    static extern uint GetRawInputData(IntPtr input, uint command, out RawKeyboard inputData, ref uint size, uint headerSize);
}

static class Pad
{
    // TOUCHPAD_PARAMETERS_V1 consists of eleven 32-bit fields. Field 3 contains status flags.
    public static int State()
    {
        int[] fields = new int[11];
        fields[0] = 1;
        return SystemParametersInfo(0xAE, fields.Length * 4, fields, 0) ? fields[3] : 0;
    }

    static bool Held(int key) { return GetAsyncKeyState(key) < 0; }
    public static bool ShortcutHeld() { return Held(0x11) || Held(0x12) || Held(0x5B) || Held(0x5C); }

    public static bool SetEnabled(bool enabled)
    {
        int state = State();
        if ((state & 1) == 0 || ((state & 8) != 0) == enabled) return false;
        var keys = new List<Input>();
        // Send one atomic Ctrl+Win+F24 chord and preserve any held modifiers.
        var lifted = new List<int>();
        foreach (int key in new[] { 0xA0, 0xA1, 0xA4, 0xA5 })
            if (Held(key)) { lifted.Add(key); keys.Add(new Input(key, true)); }
        bool addCtrl = !Held(0x11), addWin = !Held(0x5B) && !Held(0x5C);
        if (addCtrl) keys.Add(new Input(0xA2, false));
        if (addWin) keys.Add(new Input(0x5B, false));
        keys.Add(new Input(0x87, false));
        keys.Add(new Input(0x87, true));
        if (addWin) keys.Add(new Input(0x5B, true));
        if (addCtrl) keys.Add(new Input(0xA2, true));
        foreach (int key in lifted) keys.Add(new Input(key, false));
        if (SendInput(keys.Count, keys.ToArray(), Marshal.SizeOf(typeof(Input))) != keys.Count) return false;
        var wait = Stopwatch.StartNew();
        do {
            state = State();
            if ((state & 1) != 0 && ((state & 8) != 0) == enabled) return true;
            Thread.Sleep(5);
        } while (wait.ElapsedMilliseconds < 100);
        // A delayed disable still needs a restore attempt when typing stops.
        return !enabled;
    }

    // Native INPUT uses a union sized for MOUSEINPUT even for keyboard events.
    [StructLayout(LayoutKind.Sequential)]
    struct Input
    {
        int type;
        Payload data;
        public Input(int key, bool up) : this()
        {
            type = 1;
            data.keyboard.key = (ushort)key;
            data.keyboard.flags = (up ? 2u : 0u) | (key == 0x5B || key == 0xA5 ? 1u : 0u);
        }
    }

    [StructLayout(LayoutKind.Explicit)]
    struct Payload
    {
        [FieldOffset(0)] public Keyboard keyboard;
        [FieldOffset(0)] public Mouse mouse;
    }
    #pragma warning disable 0649 // Padding fields mirror the native input structures.
    struct Keyboard { public ushort key, scan; public uint flags, time; public UIntPtr extra; }
    struct Mouse { public int x, y; public uint data, flags, time; public UIntPtr extra; }
    #pragma warning restore 0649

    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] static extern uint SendInput(int count, Input[] inputs, int size);
    [DllImport("user32", EntryPoint = "SystemParametersInfoW")]
    static extern bool SystemParametersInfo(uint action, int size, [In, Out] int[] fields, int flags);
}
