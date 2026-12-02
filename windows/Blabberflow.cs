using System;
using System.Drawing;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace Blabberflow {
    static class Program {
        [STAThread]
        static int Main(string[] args) {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length == 2 && args[0] == "--verify") return Verification.Run(args[1]);
            if (args.Length == 2 && args[0] == "--paste-fixture") return Verification.RunPasteFixture(args[1]);
            using (var instance = new Mutex(true, @"Local\Blabberflow.Windows", out var first)) {
                if (!first) return 0;
                Application.Run(new DictationWindow(false));
            }
            return 0;
        }
    }

    sealed class DictationWindow : Form {
        const int HotkeyId = 1;
        // Ctrl+Shift+Space; MOD_NOREPEAT prevents repeated starts while held.
        readonly bool test;
        readonly Button start = new Button(), finish = new Button(), cancel = new Button(), copy = new Button();
        readonly Label status = new Label(), hint = new Label();
        readonly ComboBox language = new ComboBox();
        readonly TextBox result = new TextBox();
        readonly ProgressBar level = new ProgressBar();
        readonly Timer poll = new Timer { Interval = 40 };
        readonly StringBuilder transcript = new StringBuilder();
        SpeechRecognitionEngine engine;
        Destination target;
        Destination pendingPaste;
        bool registered, hold, stopping, cancelled;
        long started, pasteExpires;

        public DictationWindow(bool testMode) {
            test = testMode;
            Text = "Blabberflow";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(550, 460); MinimumSize = new Size(480, 430);
            BackColor = Color.FromArgb(248, 250, 252);
            ForeColor = Color.FromArgb(19, 31, 48);
            Font = new Font("Segoe UI", 10);
            AutoScaleMode = AutoScaleMode.Dpi;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 8 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 8; i++) layout.RowStyles.Add(new RowStyle(i == 6 ? SizeType.Percent : SizeType.AutoSize, i == 6 ? 100 : 0));
            var title = new Label { Text = "Blabberflow", Font = new Font("Segoe UI Semibold", 23), AutoSize = true };
            hint.Text = "Click a text field, then hold Ctrl + Shift + Space and speak.";
            hint.AutoSize = true; hint.Margin = new Padding(3, 5, 3, 15);
            var choice = Row();
            choice.Controls.Add(new Label { Text = "Speech language", AutoSize = true, Margin = new Padding(3, 8, 10, 0) });
            language.DropDownStyle = ComboBoxStyle.DropDownList; language.Width = 230; language.AccessibleName = "Speech language";
            foreach (var item in SpeechRecognitionEngine.InstalledRecognizers()) language.Items.Add(new Language(item));
            if (language.Items.Count > 0) {
                var current = CultureInfo.CurrentUICulture.Name;
                var exact = Enumerable.Range(0, language.Items.Count).FirstOrDefault(i => ((Language)language.Items[i]).Info.Culture.Name == current);
                language.SelectedIndex = exact;
            }
            choice.Controls.Add(language);
            var buttons = Row();
            Configure(start, "Start", (s, e) => Start(false));
            Configure(finish, "Finish", (s, e) => Stop(false));
            Configure(cancel, "Cancel", (s, e) => Stop(true));
            foreach (var b in new[] { start, finish, cancel }) buttons.Controls.Add(b);
            status.AutoSize = true; status.AccessibleName = "Dictation status";
            status.Margin = new Padding(3, 8, 3, 4);
            level.Dock = DockStyle.Top; level.Height = 10; level.AccessibleName = "Microphone level";
            level.Margin = new Padding(3, 3, 3, 12);
            result.Dock = DockStyle.Fill; result.Multiline = true; result.ReadOnly = true;
            result.ScrollBars = ScrollBars.Vertical; result.AccessibleName = "Latest transcript";
            var actions = Row();
            Configure(copy, "Copy text", (s, e) => Copy()); actions.Controls.Add(copy);
            var footer = new Label { Text = "No audio or transcript is saved.", AutoSize = true, Margin = new Padding(8, 8, 3, 0) };
            actions.Controls.Add(footer);
            Control[] rows = { title, hint, choice, buttons, status, level, result, actions };
            for (int i = 0; i < rows.Length; i++) layout.Controls.Add(rows[i], 0, i);
            Controls.Add(layout);
            FormClosing += (s, e) => { if (engine != null) try { engine.RecognizeAsyncCancel(); } catch (InvalidOperationException) {} };
            FormClosed += (s, e) => { poll.Dispose(); if (engine != null) engine.Dispose(); };
            poll.Tick += (s, e) => Tick();
            UpdateControls();
            SetStatus(language.Items.Count == 0 ? "Install a Windows desktop speech language to begin." : "Ready to dictate.");
        }

        static FlowLayoutPanel Row() {
            return new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, WrapContents = false };
        }
        static void Configure(Button b, string label, EventHandler action) {
            b.Text = label; b.AccessibleName = label; b.AutoSize = true; b.MinimumSize = new Size(82, 32); b.Click += action;
        }
        void SetStatus(string message) { status.Text = message; }
        void UpdateControls() {
            bool active = engine != null;
            start.Enabled = !active && language.SelectedItem != null;
            finish.Enabled = cancel.Enabled = active && !stopping;
            language.Enabled = !active;
            copy.Enabled = result.TextLength > 0;
        }
        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            if (!test) {
                registered = Native.RegisterHotKey(Handle, HotkeyId, 0x4006, 0x20);
                if (!registered) hint.Text = "The shortcut is unavailable. Use Start and Finish to dictate.";
                poll.Start();
            }
        }
        protected override void OnHandleDestroyed(EventArgs e) {
            if (registered) { Native.UnregisterHotKey(Handle, HotkeyId); registered = false; }
            base.OnHandleDestroyed(e);
        }
        protected override void WndProc(ref Message m) {
            if (m.Msg == 0x312 && m.WParam.ToInt32() == HotkeyId) { Start(true); return; }
            base.WndProc(ref m);
        }
        void Start(bool fromShortcut) {
            if (engine != null || language.SelectedItem == null) return;
            var selected = ((Language)language.SelectedItem).Info;
            pendingPaste = null;
            target = fromShortcut ? Destination.Capture(Handle) : null;
            if (fromShortcut && target == null) {
                SetStatus("No safe text field detected. Use Start to dictate and copy.");
                return;
            }
            hold = fromShortcut; stopping = cancelled = false; transcript.Clear();
            SpeechRecognitionEngine recognizer = null;
            try {
                recognizer = new SpeechRecognitionEngine(selected.Id);
                recognizer.LoadGrammar(new DictationGrammar());
                recognizer.SetInputToDefaultAudioDevice();
                engine = recognizer;
                recognizer.SpeechRecognized += (s, e) => {
                    if (ReferenceEquals(engine, recognizer) && !cancelled) {
                        if (transcript.Length > 0) transcript.Append(' ');
                        transcript.Append(e.Result.Text);
                    }
                };
                recognizer.AudioLevelUpdated += (s, e) => {
                    if (ReferenceEquals(engine, recognizer) && !stopping) level.Value = Math.Min(100, Math.Max(0, e.AudioLevel));
                };
                recognizer.RecognizeCompleted += (s, e) => {
                    if (!ReferenceEquals(engine, recognizer)) return;
                    engine = null; recognizer.Dispose(); level.Value = 0;
                    if (cancelled || e.Cancelled) SetStatus("Cancelled.");
                    else if (e.Error != null) SetStatus("Speech recognition stopped. Check the microphone and Windows speech settings.");
                    else Present(transcript.ToString(), target);
                    UpdateControls();
                };
                started = Environment.TickCount64Compat();
                recognizer.RecognizeAsync(RecognizeMode.Multiple);
                SetStatus("Listening…");
            } catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException || ex is COMException || ex is PlatformNotSupportedException) {
                engine = null; if (recognizer != null) recognizer.Dispose();
                SetStatus("Could not start speech recognition. Check microphone access and your Windows speech language.");
            }
            UpdateControls();
        }
        void Stop(bool discard) {
            if (engine == null || stopping) return;
            stopping = true; cancelled = discard;
            SetStatus(discard ? "Cancelling…" : "Finishing…");
            try { if (discard) engine.RecognizeAsyncCancel(); else engine.RecognizeAsyncStop(); }
            catch (InvalidOperationException) { /* Completion may already be queued. */ }
            UpdateControls();
        }
        void Tick() {
            var now = Environment.TickCount64Compat();
            if (engine != null && !stopping && ((hold && !Native.Held(0x20)) || now - started >= 55000)) Stop(false);
            if (pendingPaste == null) return;
            if (now >= pasteExpires) { pendingPaste = null; return; }
            if (Native.Held(0x11) || Native.Held(0x10) || Native.Held(0x20) || Native.Held(0x12) ||
                Native.Held(0x5B) || Native.Held(0x5C)) return;
            var dest = pendingPaste; pendingPaste = null;
            if (dest.TryPaste(result.Text)) SetStatus("Paste sent. Check the destination for your text.");
        }
        void Present(string text, Destination destination) {
            if (String.IsNullOrWhiteSpace(text)) {
                SetStatus(result.TextLength > 0 ? "No speech recognized. Previous transcript kept." : "No speech recognized. Try again.");
                return;
            }
            result.Text = text.Trim();
            SetStatus("Transcript ready. Use Copy text if it wasn’t pasted.");
            pendingPaste = destination;
            pasteExpires = Environment.TickCount64Compat() + 1800;
            UpdateControls();
        }
        void Copy() {
            try { Clipboard.SetText(result.Text); SetStatus("Copied."); }
            catch (ExternalException) { SetStatus("The clipboard is busy. Try Copy text again."); }
        }
        internal void VerifyUi() {
            if (!IsHandleCreated || !start.Visible || !result.Visible || !level.Visible || !copy.Visible || !result.ReadOnly)
                throw new Exception("Core UI controls are missing or inaccessible.");
            if (copy.Enabled || finish.Enabled || cancel.Enabled) throw new Exception("Invalid initial button state.");
            Present("hello blabberflow", null);
            if (result.Text != "hello blabberflow" || !copy.Enabled || !status.Text.Contains("Transcript ready"))
                throw new Exception("Transcript UI did not update.");
            var previous = Clipboard.GetDataObject();
            try {
                copy.PerformClick();
                if (Clipboard.GetText() != result.Text || status.Text != "Copied.") throw new Exception("Copy button failed.");
            } finally { if (previous != null) Clipboard.SetDataObject(previous); else Clipboard.Clear(); }
            Present("", null);
            if (!status.Text.StartsWith("No speech")) throw new Exception("Missing no-speech feedback.");
            Present("hello blabberflow", null);
            if (!GetChildAtPoint(new Point(24, 24)).Visible || status.Right > ClientSize.Width ||
                result.Bottom > ClientSize.Height || copy.Bottom > copy.Parent.Height)
                throw new Exception("Controls do not fit in the default window.");
        }
        sealed class Language {
            public readonly RecognizerInfo Info;
            public Language(RecognizerInfo info) { Info = info; }
            public override string ToString() { return Info.Culture.DisplayName; }
        }
    }

    static class Environment {
        public static long TickCount64Compat() { return (long)Native.GetTickCount64(); }
    }

    sealed class Destination {
        readonly IntPtr window;
        readonly int process;
        readonly int[] runtimeId;
        Destination(IntPtr window, int process, int[] runtimeId) { this.window = window; this.process = process; this.runtimeId = runtimeId; }

        static AutomationElement SafeFocus(IntPtr window) {
            if (window == IntPtr.Zero || Native.GetForegroundWindow() != window) return null;
            uint pid; Native.GetWindowThreadProcessId(window, out pid);
            var focus = AutomationElement.FocusedElement;
            if (focus == null || focus.Current.ProcessId != pid || !focus.Current.IsEnabled || !focus.Current.IsKeyboardFocusable)
                return null;
            if (focus.Current.ControlType != ControlType.Edit && focus.Current.ControlType != ControlType.Document) return null;
            object value;
            if (focus.TryGetCurrentPattern(ValuePattern.Pattern, out value) && ((ValuePattern)value).Current.IsReadOnly) return null;
            for (AutomationElement current = focus; current != null; current = TreeWalker.RawViewWalker.GetParent(current)) {
                if (current.Current.IsPassword) return null;
                if (unchecked((uint)current.Current.NativeWindowHandle) == unchecked((uint)window.ToInt64())) return focus;
            }
            return null;
        }

        public static Destination Capture(IntPtr own) {
            try {
                var win = Native.GetForegroundWindow();
                if (win == own) return null;
                var focus = SafeFocus(win);
                return focus == null ? null : new Destination(win, focus.Current.ProcessId, focus.GetRuntimeId());
            } catch (Exception ex) when (ex is ElementNotAvailableException || ex is InvalidOperationException || ex is COMException || ex is UnauthorizedAccessException) { return null; }
        }
        bool SameFocus() {
            var focus = SafeFocus(window);
            return focus != null && focus.Current.ProcessId == process && runtimeId != null && focus.GetRuntimeId() != null && runtimeId.SequenceEqual(focus.GetRuntimeId());
        }
        public bool TryPaste(string text) {
            try {
                if (!SameFocus()) return false;
                Clipboard.SetText(text);
                if (!SameFocus()) return false;
                return Native.Paste();
            } catch (Exception ex) when (ex is ElementNotAvailableException || ex is InvalidOperationException || ex is ExternalException || ex is UnauthorizedAccessException) { return false; }
        }
    }

    static class Native {
        [DllImport("user32.dll", SetLastError = true)] internal static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] data, int size);
        [DllImport("kernel32.dll")] internal static extern ulong GetTickCount64();
        [DllImport("winmm.dll")] internal static extern uint waveInGetNumDevs();
        internal static bool Held(int key) { return (GetAsyncKeyState(key) & 0x8000) != 0; }
        [StructLayout(LayoutKind.Sequential)] struct KeyboardInput { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)] struct MouseInput { public int X, Y; public uint MouseData, Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Explicit)] struct InputUnion {
            [FieldOffset(0)] public KeyboardInput Keyboard;
            [FieldOffset(0)] public MouseInput Mouse;
        }
        [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public InputUnion Data; }
        static Input Key(ushort key, bool up) {
            return new Input { Type = 1, Data = new InputUnion { Keyboard = new KeyboardInput { Key = key, Flags = up ? 2u : 0u } } };
        }
        internal static bool Paste() {
            var data = new[] { Key(0x11, false), Key(0x56, false), Key(0x56, true), Key(0x11, true) };
            var size = Marshal.SizeOf(typeof(Input));
            var sent = SendInput(4, data, size);
            if (sent > 0 && sent < 4) SendInput(2, new[] { Key(0x56, true), Key(0x11, true) }, size);
            return sent == 4;
        }
    }

    static class Verification {
        const string Fixture = "Blabberflow Windows paste check";
        internal static int RunPasteFixture(string output) {
            using (var target = new Form { Text = "Blabberflow verification editor", TopMost = true,
                StartPosition = FormStartPosition.CenterScreen, Size = new Size(450, 160) }) {
                var editor = new TextBox { Dock = DockStyle.Top, AccessibleName = "Verification editor" };
                target.Controls.Add(editor);
                target.Shown += (s, e) => { target.Activate(); editor.Focus(); };
                editor.TextChanged += (s, e) => File.WriteAllText(output, editor.Text);
                Application.Run(target);
            }
            return 0;
        }

        static void VerifyExternalPaste(string report, StringBuilder log) {
            string receipt = report + ".paste";
            if (File.Exists(receipt)) File.Delete(receipt);
            using (var target = Process.Start(new ProcessStartInfo(Application.ExecutablePath,
                "--paste-fixture \"" + receipt + "\"") { UseShellExecute = false })) {
                try {
                    Destination destination = null;
                    long until = Environment.TickCount64Compat() + 4500;
                    while (Environment.TickCount64Compat() < until && !target.HasExited) {
                        var foreground = Native.GetForegroundWindow();
                        uint pid; Native.GetWindowThreadProcessId(foreground, out pid);
                        if (pid == (uint)target.Id) {
                            destination = Destination.Capture(IntPtr.Zero);
                            if (destination != null) break;
                        }
                        Thread.Sleep(80);
                    }
                    if (destination == null) {
                        log.AppendLine("NOT TESTED: external editor paste. Runner did not expose focus on the fixture.");
                        return;
                    }
                    var previous = Clipboard.GetDataObject();
                    try {
                        if (!destination.TryPaste(Fixture)) throw new Exception("Unable to dispatch paste to the isolated editor.");
                        until = Environment.TickCount64Compat() + 4000;
                        while (Environment.TickCount64Compat() < until && !File.Exists(receipt)) Thread.Sleep(60);
                        if (!File.Exists(receipt) || File.ReadAllText(receipt) != Fixture)
                            throw new Exception("The isolated editor did not receive the exact text once.");
                        log.AppendLine("PASS: automatic insertion reached a separate Windows editor process exactly once.");
                    } finally { if (previous != null) Clipboard.SetDataObject(previous); else Clipboard.Clear(); }
                } finally {
                    if (!target.HasExited && (!target.CloseMainWindow() || !target.WaitForExit(1500))) target.Kill();
                    if (File.Exists(receipt)) File.Delete(receipt);
                }
            }
        }
        internal static int Run(string report) {
            var log = new StringBuilder();
            int exit = 0;
            try {
                using (var app = new DictationWindow(true)) {
                    app.Show(); Application.DoEvents();
                    app.VerifyUi();
                    using (var bmp = new Bitmap(app.Width, app.Height)) {
                        app.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                        bmp.Save(Path.ChangeExtension(report, ".png"));
                    }
                }
                log.AppendLine("PASS: launched UI, controls/layout, transcript, clipboard copy, and no-speech feedback.");
                VerifyExternalPaste(report, log);
                var recognizers = SpeechRecognitionEngine.InstalledRecognizers();
                var en = recognizers.FirstOrDefault(r => r.Culture.Name == "en-US");
                if (en == null) throw new Exception("No en-US Windows Desktop Speech recognizer found.");
                using (var spoken = new MemoryStream())
                using (var voice = new SpeechSynthesizer())
                using (var engine = new SpeechRecognitionEngine(en.Id)) {
                    var options = voice.GetInstalledVoices(CultureInfo.GetCultureInfo("en-US"));
                    var english = options.FirstOrDefault(v => v.Enabled);
                    if (english == null) throw new Exception("No Windows en-US text-to-speech voice found.");
                    voice.SelectVoice(english.VoiceInfo.Name);
                    voice.SetOutputToWaveStream(spoken);
                    voice.Speak("the weather is nice today");
                    voice.SetOutputToNull();
                    spoken.Position = 0;
                    engine.LoadGrammar(new DictationGrammar());
                    engine.SetInputToWaveStream(spoken);
                    var result = engine.Recognize(TimeSpan.FromSeconds(12));
                    if (result == null || !result.Text.ToLowerInvariant().Contains("weather"))
                        throw new Exception("Windows dictation did not recognize its audio fixture.");
                    log.AppendLine("PASS: Windows Speech recognized synthesized WAV using its dictation grammar.");
                }
                var count = Native.waveInGetNumDevs();
                log.AppendLine("Windows recording devices visible: " + count);
                if (count > 0) {
                    using (var engine = new SpeechRecognitionEngine(en.Id)) {
                        engine.LoadGrammar(new DictationGrammar());
                        engine.SetInputToDefaultAudioDevice();
                        engine.Recognize(TimeSpan.FromSeconds(3));
                        log.AppendLine("PASS: default microphone opened and capture ran; live speech was not injected.");
                    }
                } else log.AppendLine("NOT TESTED: live microphone. This runner has no recording device.");
            } catch (Exception ex) {
                log.AppendLine("FAIL: " + ex.GetType().Name + ": " + ex.Message);
                exit = 1;
            }
            File.WriteAllText(report, log.ToString());
            return exit;
        }
    }
}
