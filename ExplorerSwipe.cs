// ExplorerSwipe - two-finger touchpad swipe to go back/forward in Windows File Explorer.
// Builds with the C# 5 compiler that ships with Windows (see build.cmd).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("ExplorerSwipe")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace ExplorerSwipe
{
    struct Contact
    {
        public uint Id;
        public double X, Y; // millimeters
    }

    // Recognizes the two-finger horizontal swipe. No Windows dependencies: test it with --selftest.
    class SwipeRecognizer
    {
        const double LockMm = 4;       // travel after which the gesture is classified as horizontal or not
        const double AxisRatio = 1.7;  // how much horizontal travel must dominate vertical
        const long StaleMs = 300;      // no data for this long: the gesture is over
        const long MaxMs = 900;        // anything slower than this is a scroll, not a swipe

        enum State { Idle, Tracking, Locked, Dead }

        public double TriggerMm = 16;
        public event Action<int> Locked;  // -1 fingers moving left, +1 moving right
        public event Action<int> Swiped;

        State state = State.Idle;
        Contact a0, b0;
        long startMs, lastMs;
        int direction;

        public void Frame(List<Contact> c, long now)
        {
            if (now - lastMs > StaleMs) state = State.Idle;
            lastMs = now;

            if (c.Count == 0) { state = State.Idle; return; }
            if (c.Count > 2) { state = State.Dead; return; } // 3 and 4 finger gestures belong to Windows
            if (c.Count == 1)
            {
                if (state != State.Idle) state = State.Dead;
                return;
            }
            if (state == State.Dead) return;
            if (state == State.Idle)
            {
                a0 = c[0]; b0 = c[1];
                startMs = now;
                state = State.Tracking;
                return;
            }

            Contact a = c[0], b = c[1];
            if (a.Id == b0.Id && b.Id == a0.Id) { Contact t = a; a = b; b = t; }
            if (a.Id != a0.Id || b.Id != b0.Id) { state = State.Dead; return; }

            double ax = a.X - a0.X, bx = b.X - b0.X;
            double dx = (ax + bx) / 2, dy = ((a.Y - a0.Y) + (b.Y - b0.Y)) / 2;

            if (state == State.Tracking)
            {
                // Resting the fingers before swiping does not use up the time limit.
                if (Math.Abs(ax) < 1 && Math.Abs(bx) < 1 && Math.Abs(dy) < 1) startMs = now;
                // Pinch: the fingers move in opposite directions.
                if (ax * bx < 0 && Math.Abs(ax - bx) > LockMm) { state = State.Dead; return; }
                if (Math.Max(Math.Abs(dx), Math.Abs(dy)) < LockMm) return;
                if (Math.Abs(dx) < AxisRatio * Math.Abs(dy)) { state = State.Dead; return; }
                direction = Math.Sign(dx);
                state = State.Locked;
                if (Locked != null) Locked(direction);
            }

            if (now - startMs > MaxMs || Math.Abs(dx) < AxisRatio * Math.Abs(dy)) { state = State.Dead; return; }
            // Both fingers must swipe, not just one.
            if (dx * direction >= TriggerMm && Math.Min(ax * direction, bx * direction) >= TriggerMm * 0.5)
            {
                state = State.Dead; // navigate only once until the fingers are lifted
                if (Swiped != null) Swiped(direction);
            }
        }
    }

    // Parses the HID reports of a precision touchpad.
    class TouchpadDevice
    {
        struct Axis { public int Min, Max; public double Mm; }
        struct Finger { public ushort Link; public Axis X, Y; }

        const ushort Generic = 0x01, Digitizer = 0x0D;
        readonly byte[] preparsed;
        readonly List<Finger> fingers = new List<Finger>();
        readonly Dictionary<uint, Contact> frame = new Dictionary<uint, Contact>();
        int remaining;

        public bool Usable { get { return fingers.Count > 0; } }

        public TouchpadDevice(IntPtr device)
        {
            uint size = 0;
            Native.GetRawInputDeviceInfo(device, Native.RIDI_PREPARSEDDATA, null, ref size);
            preparsed = new byte[size];
            if (size == 0 || Native.GetRawInputDeviceInfo(device, Native.RIDI_PREPARSEDDATA, preparsed, ref size) == uint.MaxValue)
                return;

            byte[] caps = new byte[64];
            if (Native.HidP_GetCaps(preparsed, caps) != Native.HIDP_SUCCESS) return;
            ushort count = BitConverter.ToUInt16(caps, 48); // NumberInputValueCaps
            const int CapSize = 72;                         // sizeof(HIDP_VALUE_CAPS)
            byte[] v = new byte[count * CapSize];
            if (count == 0 || Native.HidP_GetValueCaps(0, v, ref count, preparsed) != Native.HIDP_SUCCESS) return;

            Dictionary<ushort, Axis> xs = new Dictionary<ushort, Axis>(), ys = new Dictionary<ushort, Axis>();
            HashSet<ushort> ids = new HashSet<ushort>();
            List<ushort> order = new List<ushort>();
            for (int i = 0; i < count; i++)
            {
                int o = i * CapSize;
                ushort page = BitConverter.ToUInt16(v, o), link = BitConverter.ToUInt16(v, o + 6), usage = BitConverter.ToUInt16(v, o + 56);
                if (page == Digitizer && usage == 0x51) { if (ids.Add(link)) order.Add(link); }
                else if (page == Generic && usage == 0x30) xs[link] = ReadAxis(v, o, 100);
                else if (page == Generic && usage == 0x31) ys[link] = ReadAxis(v, o, 60);
            }
            order.Sort();
            foreach (ushort link in order)
                if (xs.ContainsKey(link) && ys.ContainsKey(link))
                    fingers.Add(new Finger { Link = link, X = xs[link], Y = ys[link] });
        }

        static Axis ReadAxis(byte[] v, int o, double fallbackMm)
        {
            int exp = BitConverter.ToInt32(v, o + 32) & 0xF;
            if (exp > 7) exp -= 16;
            uint unit = BitConverter.ToUInt32(v, o + 36);
            double toMm = unit == 0x11 ? 10 : unit == 0x13 ? 25.4 : 0; // cm or inches
            double mm = (BitConverter.ToInt32(v, o + 52) - (double)BitConverter.ToInt32(v, o + 48)) * Math.Pow(10, exp) * toMm;
            if (mm < 25 || mm > 300) mm = fallbackMm; // the descriptor has no plausible size
            return new Axis { Min = BitConverter.ToInt32(v, o + 40), Max = BitConverter.ToInt32(v, o + 44), Mm = mm };
        }

        static double ToMm(uint raw, Axis a)
        {
            return a.Max <= a.Min ? 0 : ((double)raw - a.Min) / (a.Max - (double)a.Min) * a.Mm;
        }

        public string Describe()
        {
            return Usable
                ? string.Format("{0} fingers per report, surface {1:0} x {2:0} mm", fingers.Count, fingers[0].X.Mm, fingers[0].Y.Mm)
                : "unrecognized format";
        }

        // Returns the contacts once the frame is complete, otherwise null.
        public List<Contact> Parse(byte[] report)
        {
            uint n;
            if (Value(report, Digitizer, 0, 0x54, out n) && n > 0)
            {
                frame.Clear();
                remaining = (int)n;
            }
            if (remaining <= 0) return null;

            foreach (Finger f in fingers)
            {
                if (remaining == 0) break;
                uint id, x, y;
                if (!Value(report, Digitizer, f.Link, 0x51, out id) || !Value(report, Generic, f.Link, 0x30, out x)
                    || !Value(report, Generic, f.Link, 0x31, out y)) continue;
                remaining--;
                if (TipDown(report, f.Link)) frame[id] = new Contact { Id = id, X = ToMm(x, f.X), Y = ToMm(y, f.Y) };
            }
            return remaining > 0 ? null : new List<Contact>(frame.Values);
        }

        bool Value(byte[] report, ushort page, ushort link, ushort usage, out uint value)
        {
            return Native.HidP_GetUsageValue(0, page, link, usage, out value, preparsed, report, (uint)report.Length) == Native.HIDP_SUCCESS;
        }

        bool TipDown(byte[] report, ushort link)
        {
            ushort[] usages = new ushort[32];
            uint len = 32;
            if (Native.HidP_GetUsages(0, Digitizer, link, usages, ref len, preparsed, report, (uint)report.Length) != Native.HIDP_SUCCESS) return false;
            return Array.IndexOf(usages, (ushort)0x42, 0, (int)len) >= 0;
        }
    }

    static class Explorer
    {
        public static bool IsUnderCursor(out Point cursor)
        {
            Native.GetCursorPos(out cursor);
            IntPtr root = Native.GetAncestor(Native.WindowFromPoint(cursor), 2);
            StringBuilder name = new StringBuilder(64);
            Native.GetClassName(root, name, name.Capacity);
            return name.ToString() == "CabinetWClass";
        }

        // Like in browsers: if the view can still scroll that way, the swipe is a scroll.
        public static bool CanScroll(Point p, bool towardsLeft)
        {
            try
            {
                AutomationElement e = AutomationElement.FromPoint(new System.Windows.Point(p.X, p.Y));
                for (int i = 0; e != null && i < 12; i++)
                {
                    object pattern;
                    if (e.TryGetCurrentPattern(ScrollPattern.Pattern, out pattern))
                    {
                        ScrollPattern.ScrollPatternInformation s = ((ScrollPattern)pattern).Current;
                        if (s.HorizontallyScrollable)
                            return towardsLeft ? s.HorizontalScrollPercent > 1 : s.HorizontalScrollPercent < 99;
                    }
                    e = TreeWalker.ControlViewWalker.GetParent(e);
                }
            }
            catch (Exception) { } // element gone or UIA unavailable: navigate anyway
            return false;
        }

        // Same as the mouse side buttons, which File Explorer handles natively.
        public static bool Navigate(bool back)
        {
            Native.INPUT[] i = new Native.INPUT[2];
            i[0].mouseData = i[1].mouseData = back ? 1u : 2u;
            i[0].flags = 0x0080; // XDOWN
            i[1].flags = 0x0100; // XUP
            return Native.SendInput(2, i, Marshal.SizeOf(typeof(Native.INPUT))) == 2;
        }
    }

    class Settings
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static readonly string FilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ExplorerSwipe.ini");
        public bool Invert, HideIcon;
        public double TriggerMm = 16;

        public static Settings Load()
        {
            Settings s = new Settings();
            try
            {
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    string[] kv = line.Split('=');
                    double mm;
                    if (kv.Length != 2) continue;
                    if (kv[0] == "reverse") s.Invert = kv[1] == "1";
                    else if (kv[0] == "hide_icon") s.HideIcon = kv[1] == "1";
                    else if (kv[0] == "distance_mm" && double.TryParse(kv[1], out mm) && mm >= 6 && mm <= 60) s.TriggerMm = mm;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return s;
        }

        public void Save()
        {
            try { File.WriteAllLines(FilePath, new[] { "reverse=" + (Invert ? "1" : "0"), "hide_icon=" + (HideIcon ? "1" : "0"), "distance_mm=" + (int)TriggerMm }); }
            catch (Exception e) { MessageBox.Show("Could not save settings: " + e.Message, "ExplorerSwipe"); }
        }

        static string Command { get { return "\"" + Application.ExecutablePath + "\""; } }

        public static bool AutoStart
        {
            get
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && string.Equals(k.GetValue("ExplorerSwipe") as string, Command, StringComparison.OrdinalIgnoreCase);
            }
            set
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue("ExplorerSwipe", Command);
                    else k.DeleteValue("ExplorerSwipe", false);
                }
            }
        }
    }

    class MainWindow : NativeWindow
    {
        readonly Dictionary<IntPtr, TouchpadDevice> devices = new Dictionary<IntPtr, TouchpadDevice>();
        readonly SwipeRecognizer recognizer = new SwipeRecognizer();
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly Settings settings = Settings.Load();
        readonly NotifyIcon tray = new NotifyIcon();
        Task<bool> scrollCheck; // null when the gesture is not over File Explorer
        bool enabled = true;
        const int ShowIconMessage = 0x8001; // WM_APP + 1
        readonly EventWaitHandle showIcon = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowIconEvent);

        public MainWindow()
        {
            CreateHandle(new CreateParams());
            recognizer.TriggerMm = settings.TriggerMm;
            recognizer.Locked += OnLocked;
            recognizer.Swiped += OnSwiped;
            BuildTray();
            // When the exe is opened again, the second instance signals this one to show the icon.
            IntPtr window = Handle;
            ThreadPool.RegisterWaitForSingleObject(showIcon, delegate { Native.PostMessage(window, ShowIconMessage, IntPtr.Zero, IntPtr.Zero); }, null, -1, false);

            Native.RAWINPUTDEVICE[] r = new Native.RAWINPUTDEVICE[1];
            r[0].page = 0x0D; r[0].usage = 0x05;
            r[0].flags = 0x100; // RIDEV_INPUTSINK: receive input in the background too
            r[0].hwnd = Handle;
            if (!Native.RegisterRawInputDevices(r, 1, (uint)Marshal.SizeOf(typeof(Native.RAWINPUTDEVICE))))
                throw new System.ComponentModel.Win32Exception();

            if (Program.FindTouchpads().Count == 0)
                tray.ShowBalloonTip(5000, "ExplorerSwipe", "No precision touchpad found.", ToolTipIcon.Warning);
        }

        bool IsBack(int direction) { return (direction > 0) != settings.Invert; }

        void OnLocked(int direction)
        {
            scrollCheck = null;
            Point p;
            if (!enabled || !Explorer.IsUnderCursor(out p)) return;
            // Fingers right = content moves right = scrolling towards the left edge.
            scrollCheck = Task.Run(() => Explorer.CanScroll(p, direction > 0));
        }

        void OnSwiped(int direction)
        {
            Task<bool> check = scrollCheck;
            scrollCheck = null;
            if (check == null) return;
            bool back = IsBack(direction);
            Task.Run(() =>
            {
                if (check.Wait(400) && check.Result) { Program.Log("swipe ignored: the view can scroll"); return; }
                Point p;
                if (!Explorer.IsUnderCursor(out p)) return;
                bool ok = Explorer.Navigate(back);
                Program.Log((back ? "back" : "forward") + (ok ? "" : " (send failed)"));
            });
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x00FF) OnRawInput(m.LParam);
            else if (m.Msg == ShowIconMessage) SetIconHidden(false);
            base.WndProc(ref m);
        }

        void OnRawInput(IntPtr handle)
        {
            const int Header = 24; // sizeof(RAWINPUTHEADER) on 64-bit
            uint size = 0;
            Native.GetRawInputData(handle, 0x10000003, null, ref size, Header);
            if (size < Header + 8) return;
            byte[] buffer = new byte[size];
            if (Native.GetRawInputData(handle, 0x10000003, buffer, ref size, Header) != size) return;
            if (BitConverter.ToInt32(buffer, 0) != 2) return; // HID only

            IntPtr device = new IntPtr(BitConverter.ToInt64(buffer, 8));
            TouchpadDevice pad;
            if (!devices.TryGetValue(device, out pad)) devices[device] = pad = new TouchpadDevice(device);
            if (!pad.Usable) return;

            int reportSize = BitConverter.ToInt32(buffer, Header), count = BitConverter.ToInt32(buffer, Header + 4);
            for (int i = 0; i < count; i++)
            {
                byte[] report = new byte[reportSize];
                Buffer.BlockCopy(buffer, Header + 8 + i * reportSize, report, 0, reportSize);
                List<Contact> contacts = pad.Parse(report);
                if (contacts != null) recognizer.Frame(contacts, clock.ElapsedMilliseconds);
            }
        }

        void SetIconHidden(bool hidden)
        {
            tray.Visible = !hidden;
            if (settings.HideIcon != hidden) { settings.HideIcon = hidden; settings.Save(); }
            Program.Log(hidden ? "icon hidden" : "icon visible");
        }

        void BuildTray()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem on = new ToolStripMenuItem("Enabled") { Checked = true, CheckOnClick = true };
            on.CheckedChanged += delegate { enabled = on.Checked; };
            ToolStripMenuItem invert = new ToolStripMenuItem("Reverse direction") { Checked = settings.Invert, CheckOnClick = true };
            invert.CheckedChanged += delegate { settings.Invert = invert.Checked; settings.Save(); };

            ToolStripMenuItem sensitivity = new ToolStripMenuItem("Sensitivity");
            AddSensitivity(sensitivity, "High (short swipe)", 10);
            AddSensitivity(sensitivity, "Medium", 16);
            AddSensitivity(sensitivity, "Low (long swipe)", 26);

            ToolStripMenuItem auto = new ToolStripMenuItem("Start with Windows");
            auto.Click += delegate
            {
                try { Settings.AutoStart = !Settings.AutoStart; }
                catch (Exception e) { MessageBox.Show(e.Message, "ExplorerSwipe"); }
            };
            menu.Opening += delegate { auto.Checked = Settings.AutoStart; };

            ToolStripMenuItem hide = new ToolStripMenuItem("Hide icon");
            hide.Click += delegate
            {
                if (MessageBox.Show("ExplorerSwipe keeps running without its icon.\n\nTo bring the icon back, open ExplorerSwipe.exe again.",
                    "ExplorerSwipe", MessageBoxButtons.OKCancel) == DialogResult.OK) SetIconHidden(true);
            };

            ToolStripMenuItem exit = new ToolStripMenuItem("Exit");
            exit.Click += delegate { tray.Visible = false; Application.Exit(); };

            menu.Items.AddRange(new ToolStripItem[] { on, invert, sensitivity, auto, hide, new ToolStripSeparator(), exit });
            tray.Icon = DrawIcon();
            tray.Text = "ExplorerSwipe: two-finger swipe in File Explorer";
            tray.ContextMenuStrip = menu;
            tray.Visible = !settings.HideIcon;
        }

        void AddSensitivity(ToolStripMenuItem parent, string text, double mm)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(text) { Checked = settings.TriggerMm == mm };
            item.Click += delegate
            {
                foreach (ToolStripMenuItem other in parent.DropDownItems) other.Checked = other == item;
                recognizer.TriggerMm = settings.TriggerMm = mm;
                settings.Save();
            };
            parent.DropDownItems.Add(item);
        }

        static Icon DrawIcon()
        {
            using (Bitmap b = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(b))
            using (Pen pen = new Pen(Color.White, 4) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillEllipse(Brushes.DodgerBlue, 0, 0, 31, 31);
                g.DrawLines(pen, new[] { new Point(12, 10), new Point(6, 16), new Point(12, 22) });
                g.DrawLines(pen, new[] { new Point(20, 10), new Point(26, 16), new Point(20, 22) });
                return Icon.FromHandle(b.GetHicon());
            }
        }
    }

    static class Program
    {
        public const string ShowIconEvent = "ExplorerSwipe.ShowIcon";
        static string logPath;

        public static void Log(string text)
        {
            if (logPath == null) return;
            try { File.AppendAllText(logPath, DateTime.Now.ToString("HH:mm:ss.fff ") + text + Environment.NewLine); }
            catch (IOException) { }
        }

        [STAThread]
        static int Main(string[] args)
        {
            Native.SetProcessDpiAwarenessContext(new IntPtr(-4));
            string mode = args.Length > 0 ? args[0] : "";
            if (mode == "--selftest") return SelfTest();
            if (mode == "--info")
            {
                List<IntPtr> pads = FindTouchpads();
                Console.WriteLine("Precision touchpads: " + pads.Count);
                foreach (IntPtr p in pads) Console.WriteLine(" - " + new TouchpadDevice(p).Describe());
                return pads.Count > 0 ? 0 : 1;
            }
            if (mode == "--log") logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ExplorerSwipe.log");

            bool first;
            using (Mutex mutex = new Mutex(true, "ExplorerSwipe.SingleInstance", out first))
            {
                if (!first)
                {
                    using (EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowIconEvent)) show.Set();
                    return 0;
                }
                Application.EnableVisualStyles();
                MainWindow w = new MainWindow();
                Log("started");
                Application.Run();
                GC.KeepAlive(w);
            }
            return 0;
        }

        public static List<IntPtr> FindTouchpads()
        {
            List<IntPtr> found = new List<IntPtr>();
            uint n = 0;
            Native.GetRawInputDeviceList(null, ref n, 16);
            byte[] list = new byte[n * 16];
            uint got = Native.GetRawInputDeviceList(list, ref n, 16);
            if (got == uint.MaxValue) return found;
            for (int i = 0; i < got; i++)
            {
                IntPtr h = new IntPtr(BitConverter.ToInt64(list, i * 16));
                byte[] info = new byte[32];
                BitConverter.GetBytes(32).CopyTo(info, 0);
                uint size = 32;
                if (Native.GetRawInputDeviceInfo(h, 0x2000000b, info, ref size) == uint.MaxValue) continue;
                if (BitConverter.ToInt32(info, 4) == 2 && BitConverter.ToUInt16(info, 20) == 0x0D && BitConverter.ToUInt16(info, 22) == 0x05)
                    found.Add(h);
            }
            return found;
        }

        // Simulates fingers: total travel (dx, dy) in mm for each, duration in ms.
        static int Simulate(double dx1, double dy1, double dx2, double dy2, int ms, int fingers)
        {
            SwipeRecognizer r = new SwipeRecognizer();
            int result = 0, fired = 0;
            r.Swiped += d => { result = d; fired++; };
            for (int t = 0; t <= ms; t += 8)
            {
                double k = (double)t / ms;
                List<Contact> c = new List<Contact>();
                c.Add(new Contact { Id = 1, X = 40 + dx1 * k, Y = 30 + dy1 * k });
                if (fingers > 1) c.Add(new Contact { Id = 2, X = 60 + dx2 * k, Y = 30 + dy2 * k });
                if (fingers > 2) c.Add(new Contact { Id = 3, X = 80 + dx2 * k, Y = 30 + dy2 * k });
                if (t % 16 == 0) c.Reverse(); // contact order is not guaranteed
                r.Frame(c, 1000 + t);
            }
            r.Frame(new List<Contact>(), 1008 + ms);
            return fired > 1 ? 99 : result;
        }

        static int SelfTest()
        {
            int failed = 0;
            Action<string, int, int> check = (name, expected, actual) =>
            {
                if (expected != actual) failed++;
                Console.WriteLine((expected == actual ? "OK   " : "FAIL ") + name + " -> " + actual);
            };
            check("swipe right", 1, Simulate(30, 2, 30, 2, 200, 2));
            check("swipe left", -1, Simulate(-30, 3, -28, 3, 200, 2));
            check("long swipe fires once", 1, Simulate(60, 0, 60, 0, 300, 2));
            check("vertical scroll", 0, Simulate(3, 40, 3, 40, 200, 2));
            check("diagonal", 0, Simulate(25, 25, 25, 25, 200, 2));
            check("pinch", 0, Simulate(-25, 0, 25, 0, 200, 2));
            check("one finger", 0, Simulate(40, 0, 0, 0, 200, 1));
            check("three fingers", 0, Simulate(40, 0, 40, 0, 200, 3));
            check("too short", 0, Simulate(9, 0, 9, 0, 150, 2));
            check("slow scroll", 0, Simulate(30, 0, 30, 0, 3000, 2));
            return failed;
        }
    }

    static class Native
    {
        public const uint RIDI_PREPARSEDDATA = 0x20000005;
        public const int HIDP_SUCCESS = 0x00110000;

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICE { public ushort page, usage; public uint flags; public IntPtr hwnd; }

        [StructLayout(LayoutKind.Explicit, Size = 40)] // 64-bit INPUT, mouse part only (type = 0)
        public struct INPUT
        {
            [FieldOffset(0)] public uint type;
            [FieldOffset(16)] public uint mouseData;
            [FieldOffset(20)] public uint flags;
        }

        [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, uint n, uint size);
        [DllImport("user32.dll")] public static extern uint GetRawInputData(IntPtr h, uint cmd, byte[] data, ref uint size, uint header);
        [DllImport("user32.dll")] public static extern uint GetRawInputDeviceList(byte[] list, ref uint n, uint size);
        [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")] public static extern uint GetRawInputDeviceInfo(IntPtr h, uint cmd, byte[] data, ref uint size);
        [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] i, int size);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point p);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int max);
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
        [DllImport("hid.dll")] public static extern int HidP_GetCaps(byte[] preparsed, byte[] caps);
        [DllImport("hid.dll")] public static extern int HidP_GetValueCaps(int type, byte[] caps, ref ushort n, byte[] preparsed);
        [DllImport("hid.dll")] public static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint value, byte[] preparsed, byte[] report, uint len);
        [DllImport("hid.dll")] public static extern int HidP_GetUsages(int type, ushort page, ushort link, [Out] ushort[] usages, ref uint n, byte[] preparsed, byte[] report, uint len);
    }
}
