// To-Do: a small always-on-top, foldable to-do list for Windows.
// Written in C# 5 so it builds with the csc.exe that ships inside Windows (see build.ps1).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TodoOverlay
{
    class TaskItem
    {
        public string Text;
        public bool Done;
        public bool Held; // on hold: still to do, but waiting on something

        // Groups in the list, top to bottom: open, on hold, done.
        public int Group { get { return Done ? 2 : Held ? 1 : 0; } }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            string defaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TodoOverlay");
            string dataDir = defaultDir;
            string snapshot = null, settingsSnapshot = null; // dev aids: render to PNG and quit
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--data") dataDir = Path.GetFullPath(args[i + 1]);
                if (args[i] == "--snapshot") snapshot = Path.GetFullPath(args[i + 1]);
                if (args[i] == "--snapshot-settings") settingsSnapshot = Path.GetFullPath(args[i + 1]);
            }
            bool isMain = snapshot == null && string.Equals(dataDir, defaultDir, StringComparison.OrdinalIgnoreCase);

            AppLog.Init(dataDir);
            AppLog.Write("START  " + AppLog.Describe(args));
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                AppLog.Write("CRASH" + (e.IsTerminating ? " (the app will close)" : "") + ": " + e.ExceptionObject);
            AppDomain.CurrentDomain.ProcessExit += (s, e) => AppLog.Write("END  process exit");

            // One window per data folder: launching it again does nothing.
            string mutexName = "Local\\TodoOverlay_" + dataDir.ToLowerInvariant().Replace('\\', '_').Replace(':', '_');
            bool isNew;
            using (new Mutex(false, mutexName, out isNew))
            {
                if (!isNew)
                {
                    AppLog.Write("another copy is already running for this folder, so this one quits");
                    return;
                }
                try
                {
                    var app = new Application();
                    app.DispatcherUnhandledException += (s, e) =>
                    {
                        Log(dataDir, e.Exception);
                        AppLog.Write("error (kept running): " + e.Exception.GetType().Name + ": " + e.Exception.Message);
                        e.Handled = true;
                    };
                    var todo = new TodoApp(dataDir, isMain);
                    app.SessionEnding += (s, e) => todo.Flush("Windows " + e.ReasonSessionEnding); // sign-out / shutdown
                    app.Exit += (s, e) => { todo.Flush("app exit"); AppLog.Write("app exit, code " + e.ApplicationExitCode); };
                    if (snapshot != null) todo.Window.ContentRendered += (s, e) => todo.Snapshot(snapshot, settingsSnapshot);
                    app.Run(todo.Window);
                }
                catch (Exception ex)
                {
                    Log(dataDir, ex);
                    AppLog.Write("could not start: " + ex);
                    MessageBox.Show(ex.Message, "To-Do could not start");
                }
            }
        }

        public static void Log(string dir, Exception ex)
        {
            try
            {
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "error.log"), DateTime.Now + "  " + ex + Environment.NewLine);
            }
            catch { }
        }
    }

    // app.log: one line per event (start, load, every save, actions, closing), so a lost change can be traced.
    // If the data folder can't be written, lines go to %LOCALAPPDATA%\TodoOverlay\app.log instead.
    static class AppLog
    {
        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();

        const long MaxSize = 512 * 1024;
        static readonly object gate = new object();
        static readonly int pid = Process.GetCurrentProcess().Id;
        static string mainPath, backupPath;

        public static void Init(string dataDir)
        {
            mainPath = Path.Combine(dataDir, "app.log");
            backupPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TodoOverlay", "app.log");
            Roll(mainPath);
            Roll(backupPath);
        }

        // Keep the log small: past 512 KB the old lines move to app.log.old.
        static void Roll(string path)
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length < MaxSize) return;
                string old = path + ".old";
                if (File.Exists(old)) File.Delete(old);
                File.Move(path, old);
            }
            catch { }
        }

        public static string Describe(string[] args)
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            var screen = SystemParameters.WorkArea;
            return "build " + File.GetLastWriteTime(exe).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) +
                   " | args: " + (args.Length == 0 ? "none" : string.Join(" ", args)) +
                   " | folder: " + Environment.CurrentDirectory +
                   " | Windows up " + (int)(GetTickCount64() / 60000) + " min" +
                   " | screen " + (int)screen.Width + "x" + (int)screen.Height;
        }

        public static void Write(string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) +
                          "  [" + pid + "]  " + message + Environment.NewLine;
            lock (gate)
            {
                string error = Append(mainPath, line);
                if (error != null) Append(backupPath, line.TrimEnd() + "  (main log failed: " + error + ")" + Environment.NewLine);
            }
        }

        static string Append(string path, string text)
        {
            if (path == null) return "no path";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.AppendAllText(path, text, new UTF8Encoding(false));
                return null;
            }
            catch (Exception ex) { return ex.GetType().Name + ": " + ex.Message; }
        }
    }

    class TodoApp
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        const int HotkeyId = 0xB001, WM_HOTKEY = 0x0312;
        const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000, VK_T = 0x54;
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "TodoOverlay";

        // Colors you can pick in settings (name, hex). The first one is the default.
        static readonly string[][] AccentColors =
        {
            new[] { "Blue",   "#5B9BF8" },
            new[] { "Purple", "#9B87F5" },
            new[] { "Pink",   "#EC6FA8" },
            new[] { "Orange", "#F08D49" },
            new[] { "Green",  "#4CC38A" },
            new[] { "Teal",   "#3CBFC9" }
        };

        public readonly Window Window;
        readonly bool isMain;
        readonly string tasksPath, settingsPath, wordsPath;
        readonly List<TaskItem> tasks = new List<TaskItem>();
        readonly DispatcherTimer resortTimer, hoverTimer, leaveTimer, aliveTimer;

        bool folded, autoFold, editing, dragging, moving, settingAccent, spellCheck = true;
        double opacity = 1.0;
        string accent = AccentColors[0][1];
        TaskItem nextTask;
        Action<bool> currentEdit; // set while a task is being edited
        TextBox editBox;
        string lastSavedTasks;
        Border pendingRow, dragRow;
        Point downPoint;
        DateTime popupClosedAt;
        IntPtr hwnd;

        readonly Grid header, footer, nextRow;
        readonly StackPanel titleRow, body, list;
        readonly Panel colorRow;
        readonly ScrollViewer scroller;
        readonly TextBox input;
        readonly TextBlock placeholder, countText, nextText, nextCount, emptyText, doneText, opacityText, hotkeyText;
        readonly CheckBox nextCheck, autoFoldSwitch, startupSwitch, spellSwitch;
        readonly Slider opacitySlider;
        readonly Popup settingsPopup;
        readonly Button settingsButton, foldButton, closeButton, clearButton;
        readonly Brush textBrush, mutedBrush, heldBrush, holdBrush, hoverBrush, dragBrush;
        readonly Style checkStyle, deleteStyle, holdStyle, editStyle, swatchStyle, menuStyle, menuItemStyle, menuLineStyle;
        readonly FontFamily iconFont;

        public TodoApp(string dataDir, bool isMain)
        {
            this.isMain = isMain;
            Directory.CreateDirectory(dataDir);
            tasksPath = Path.Combine(dataDir, "tasks.txt");
            settingsPath = Path.Combine(dataDir, "settings.txt");
            wordsPath = Path.Combine(dataDir, "words.lex"); // your own words for spell check (names, brands)

            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ui.xaml"))
                Window = (Window)XamlReader.Load(stream);

            header         = (Grid)Find("Header");
            footer         = (Grid)Find("Footer");
            nextRow        = (Grid)Find("NextRow");
            titleRow       = (StackPanel)Find("TitleRow");
            body           = (StackPanel)Find("Body");
            list           = (StackPanel)Find("List");
            colorRow       = (Panel)Find("ColorRow");
            scroller       = (ScrollViewer)Find("Scroller");
            input          = (TextBox)Find("Input");
            placeholder    = (TextBlock)Find("Placeholder");
            countText      = (TextBlock)Find("CountText");
            nextText       = (TextBlock)Find("NextText");
            nextCount      = (TextBlock)Find("NextCount");
            emptyText      = (TextBlock)Find("EmptyText");
            doneText       = (TextBlock)Find("DoneText");
            opacityText    = (TextBlock)Find("OpacityText");
            hotkeyText     = (TextBlock)Find("HotkeyText");
            nextCheck      = (CheckBox)Find("NextCheck");
            autoFoldSwitch = (CheckBox)Find("AutoFoldSwitch");
            startupSwitch  = (CheckBox)Find("StartupSwitch");
            spellSwitch    = (CheckBox)Find("SpellSwitch");
            opacitySlider  = (Slider)Find("OpacitySlider");
            settingsPopup  = (Popup)Find("SettingsPopup");
            settingsButton = (Button)Find("SettingsButton");
            foldButton     = (Button)Find("FoldButton");
            closeButton    = (Button)Find("CloseButton");
            clearButton    = (Button)Find("ClearButton");

            textBrush   = (Brush)Window.FindResource("Text");
            mutedBrush  = (Brush)Window.FindResource("Faint");
            heldBrush   = (Brush)Window.FindResource("Muted");
            holdBrush   = (Brush)Window.FindResource("Hold");
            hoverBrush  = (Brush)Window.FindResource("Hover");
            dragBrush   = (Brush)Window.FindResource("Drag");
            checkStyle  = (Style)Window.FindResource("RoundCheck");
            deleteStyle = (Style)Window.FindResource("DangerButton");
            holdStyle   = (Style)Window.FindResource("HoldButton");
            editStyle   = (Style)Window.FindResource("InlineEdit");
            swatchStyle = (Style)Window.FindResource("Swatch");
            menuStyle     = (Style)Window.FindResource("DarkMenu");
            menuItemStyle = (Style)Window.FindResource("DarkMenuItem");
            menuLineStyle = (Style)Window.FindResource("MenuLine");
            iconFont    = (FontFamily)Window.FindResource("Icons");

            // Tooltips live in their own popup, so give the app the dark tooltip style too.
            var tipStyle = Window.TryFindResource(typeof(ToolTip));
            if (tipStyle != null) Application.Current.Resources[typeof(ToolTip)] = tipStyle;

            settingsPopup.PlacementTarget = header;

            // Short pause after ticking a task so you see the check before it moves down.
            resortTimer = NewTimer(350, () => Render());
            hoverTimer  = NewTimer(200, () => { if (autoFold && folded && !moving && Window.IsMouseOver) SetFolded(false, false); });
            leaveTimer  = NewTimer(700, TryAutoFold);

            // Keep the "Start with Windows" entry pointing at this exe, even if the folder moved.
            if (isMain && IsStartupOn()) SetStartup(true);

            WireEvents();
            BuildColorRow();
            LoadTasks();
            LoadSettings();
            Render();
            UpdateOpacity();

            // A line every 30 minutes shows roughly when the app stopped, if it ever stops without closing.
            aliveTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
            aliveTimer.Tick += (s, e) => AppLog.Write("still running, " + Counts());
            aliveTimer.Start();
            AppLog.Write("ready: " + Counts() + " | window at " + (int)Window.Left + "," + (int)Window.Top +
                         (folded ? ", folded" : "") + (autoFold ? ", auto-fold on" : ""));
        }

        string Counts()
        {
            return tasks.Count + " tasks (" + tasks.Count(x => x.Group == 0) + " open, " +
                   tasks.Count(x => x.Group == 1) + " on hold, " + tasks.Count(x => x.Done) + " done)";
        }

        object Find(string name)
        {
            var element = Window.FindName(name);
            if (element == null) throw new InvalidOperationException("Missing UI element: " + name);
            return element;
        }

        static DispatcherTimer NewTimer(int ms, Action tick)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (s, e) => { timer.Stop(); tick(); };
            return timer;
        }

        static void Restart(DispatcherTimer timer)
        {
            timer.Stop();
            timer.Start();
        }

        void WireEvents()
        {
            // Header: drag to move, double-click to fold.
            header.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2) { SetFolded(!folded); return; }
                moving = true;
                hoverTimer.Stop();
                try { Window.DragMove(); } catch (InvalidOperationException) { }
                moving = false;
                SaveSettings();
            };
            foldButton.Click  += (s, e) => SetFolded(!folded);
            closeButton.Click += (s, e) => { AppLog.Write("close button pressed"); Window.Close(); };
            clearButton.Click += (s, e) =>
            {
                int removed = tasks.RemoveAll(t => t.Done);
                AppLog.Write("cleared " + removed + " done tasks");
                SaveTasks();
                Render();
            };
            nextCheck.Click   += (s, e) =>
            {
                if (nextTask == null) return;
                nextTask.Done = true;
                AppLog.Write("ticked a task (from the folded bar)");
                SaveTasks();
                Restart(resortTimer);
            };

            // Add box
            input.TextChanged += (s, e) =>
            {
                placeholder.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
                input.FlowDirection = IsRtl(input.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
                MatchSpellLanguage(input);
            };
            SetupSpelling(input);
            input.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { AddTask(input.Text); e.Handled = true; }
                else if (e.Key == Key.Escape) { input.Clear(); e.Handled = true; }
            };

            // Drag to reorder: the list holds the mouse while a row is moving.
            list.MouseMove += (s, e) =>
            {
                if (!dragging) return;
                double y = e.GetPosition(scroller).Y;
                if (y < 24) scroller.LineUp();
                else if (y > scroller.ActualHeight - 24) scroller.LineDown();
                DragTo(e.GetPosition(list).Y);
            };
            list.MouseLeftButtonUp += (s, e) => EndDrag();
            list.LostMouseCapture  += (s, e) => EndDrag();

            // Settings menu
            settingsButton.Click += (s, e) =>
            {
                // Clicking the button while the menu is open closes it; don't pop it straight back up.
                if ((DateTime.Now - popupClosedAt).TotalMilliseconds > 250) settingsPopup.IsOpen = true;
            };
            settingsPopup.Opened += (s, e) => UpdateOpacity();
            settingsPopup.Closed += (s, e) =>
            {
                popupClosedAt = DateTime.Now;
                SaveSettings();
                UpdateOpacity();
                Restart(leaveTimer);
            };
            autoFoldSwitch.Click += (s, e) => { autoFold = autoFoldSwitch.IsChecked == true; SaveSettings(); };
            spellSwitch.Click += (s, e) =>
            {
                spellCheck = spellSwitch.IsChecked == true;
                SpellCheck.SetIsEnabled(input, spellCheck);
                if (editBox != null) SpellCheck.SetIsEnabled(editBox, spellCheck);
                AppLog.Write("spell check " + (spellCheck ? "on" : "off"));
                SaveSettings();
            };
            startupSwitch.Click  += (s, e) =>
            {
                SetStartup(startupSwitch.IsChecked == true);
                startupSwitch.IsChecked = IsStartupOn();
            };
            opacitySlider.ValueChanged += (s, e) =>
            {
                opacity = Math.Round(opacitySlider.Value, 2);
                opacityText.Text = (int)Math.Round(opacity * 100) + "%";
                UpdateOpacity();
            };

            // Hover / leave drive auto-fold and the see-through look.
            Window.MouseEnter += (s, e) => { leaveTimer.Stop(); if (autoFold && folded) Restart(hoverTimer); UpdateOpacity(); };
            Window.MouseLeave += (s, e) => { hoverTimer.Stop(); Restart(leaveTimer); UpdateOpacity(); };
            Window.Activated   += (s, e) => UpdateOpacity();
            Window.Deactivated += (s, e) => { UpdateOpacity(); Restart(leaveTimer); };

            Window.SourceInitialized += (s, e) => { if (isMain) RegisterFoldHotkey(); };
            // Clicking anywhere outside the edit box saves the task you're editing.
            Window.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (currentEdit == null || editBox == null) return;
                var hit = e.OriginalSource as DependencyObject;
                while (hit != null && hit != editBox) hit = VisualTreeHelper.GetParent(hit);
                if (hit == null) currentEdit(true);
            };
            Window.ContentRendered += (s, e) => AppLog.Write("window shown");
            Window.Closing += (s, e) => Flush("window closing");
            Window.Closed  += (s, e) =>
            {
                if (hwnd != IntPtr.Zero) UnregisterHotKey(hwnd, HotkeyId);
                AppLog.Write("window closed");
            };

            // Sleep, wake, lock and unlock, so the log shows what the PC was doing around a problem.
            SystemEvents.PowerModeChanged += (s, e) => AppLog.Write("power: " + e.Mode);
            SystemEvents.SessionSwitch    += (s, e) => AppLog.Write("session: " + e.Reason);
        }

        // ---------- Tasks ----------

        void AddTask(string raw)
        {
            string text = Clean(raw);
            if (text.Length == 0) return;
            var item = new TaskItem { Text = text };
            tasks.Add(item);
            input.Clear();
            AppLog.Write("added a task");
            SaveTasks();
            Render(item);
        }

        void Render(TaskItem reveal = null)
        {
            resortTimer.Stop();
            pendingRow = null;
            list.Children.Clear();

            FrameworkElement revealRow = null;
            int held = tasks.Count(x => x.Group == 1);
            for (int group = 0; group <= 2; group++)
            {
                if (group == 1 && held > 0) list.Children.Add(MakeHoldLabel(held));
                foreach (var t in tasks.Where(x => x.Group == group))
                {
                    var row = MakeRow(t);
                    list.Children.Add(row);
                    if (t == reveal) revealRow = row;
                }
            }

            int left = tasks.Count(x => x.Group == 0);
            int done = tasks.Count(x => x.Done);
            bool empty = tasks.Count == 0;

            countText.Text = left + " left";
            nextCount.Text = left + " left";
            doneText.Text = done + " done";
            emptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            scroller.Visibility  = empty ? Visibility.Collapsed : Visibility.Visible;
            footer.Visibility    = done > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateHeader();

            if (revealRow != null)
                Window.Dispatcher.BeginInvoke(new Action(() => revealRow.BringIntoView()), DispatcherPriority.Loaded);
        }

        FrameworkElement MakeRow(TaskItem t)
        {
            var row = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 7, 4, 7),
                Background = Brushes.Transparent,
                Tag = t
            };

            var grid = new Grid { FlowDirection = IsRtl(t.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var check = new CheckBox
            {
                Style = checkStyle,
                IsChecked = t.Done,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 0, 10, 0)
            };
            var label = new TextBlock
            {
                Text = t.Text,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Top,
                Background = Brushes.Transparent
            };
            var delete = new Button
            {
                Style = deleteStyle,
                Content = "",
                Width = 24,
                Height = 24,
                Opacity = 0,
                ToolTip = "Delete",
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -3, 0, -3)
            };
            // Pause = put on hold, play = back to the open list. Done tasks can't be held.
            string holdTip = t.Held ? "Resume" : "Put on hold";
            var hold = new Button
            {
                Style = holdStyle,
                Content = t.Held ? "" : "",
                Width = 24,
                Height = 24,
                Opacity = 0,
                ToolTip = holdTip,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(4, -3, 0, -3),
                Visibility = t.Done ? Visibility.Collapsed : Visibility.Visible
            };
            System.Windows.Automation.AutomationProperties.SetName(hold, holdTip);
            System.Windows.Automation.AutomationProperties.SetName(delete, "Delete");
            Grid.SetColumn(label, 1);
            Grid.SetColumn(hold, 2);
            Grid.SetColumn(delete, 3);
            grid.Children.Add(check);
            grid.Children.Add(label);
            grid.Children.Add(hold);
            grid.Children.Add(delete);
            row.Child = grid;
            StyleLabel(label, t);

            row.MouseEnter += (s, e) => { if (dragging) return; row.Background = hoverBrush; delete.Opacity = 1; hold.Opacity = 1; };
            row.MouseLeave += (s, e) => { delete.Opacity = 0; hold.Opacity = 0; if (row != dragRow) row.Background = Brushes.Transparent; };

            check.Click += (s, e) =>
            {
                t.Done = check.IsChecked == true;
                if (t.Done) t.Held = false; // finishing a held task takes it off hold
                StyleLabel(label, t);
                AppLog.Write(t.Done ? "ticked a task" : "unticked a task");
                SaveTasks();
                Restart(resortTimer);
            };
            hold.Click += (s, e) =>
            {
                t.Held = !t.Held;
                AppLog.Write(t.Held ? "put a task on hold" : "resumed a task");
                SaveTasks();
                Render(t);
            };
            delete.Click += (s, e) => { tasks.Remove(t); AppLog.Write("deleted a task"); SaveTasks(); Render(); };

            // Double-click the text to edit it.
            label.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2) { BeginEdit(grid, label, t); e.Handled = true; }
            };

            // Press and move to start dragging the row.
            row.MouseLeftButtonDown += (s, e) =>
            {
                if (editing) return;
                pendingRow = row;
                downPoint = e.GetPosition(list);
            };
            row.MouseLeftButtonUp += (s, e) => { pendingRow = null; };
            row.MouseMove += (s, e) =>
            {
                if (pendingRow != row || dragging || e.LeftButton != MouseButtonState.Pressed) return;
                if (Math.Abs(e.GetPosition(list).Y - downPoint.Y) >= SystemParameters.MinimumVerticalDragDistance)
                    StartDrag(row);
            };

            return row;
        }

        void StyleLabel(TextBlock label, TaskItem t)
        {
            label.Foreground = t.Done ? mutedBrush : t.Held ? heldBrush : textBrush;
            label.TextDecorations = t.Done ? TextDecorations.Strikethrough : null;
        }

        // Small "On hold" heading above the held tasks. It has no task in its Tag, so drag skips it.
        FrameworkElement MakeHoldLabel(int count)
        {
            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(8, list.Children.Count == 0 ? 2 : 10, 0, 4),
                IsHitTestVisible = false
            };
            panel.Children.Add(new TextBlock
            {
                Text = "",
                FontFamily = iconFont,
                FontSize = 10,
                Foreground = holdBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });
            panel.Children.Add(new TextBlock
            {
                Text = "On hold · " + count,
                FontSize = 11,
                Foreground = mutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            return panel;
        }

        // ---------- Edit ----------

        void BeginEdit(Grid grid, TextBlock label, TaskItem t)
        {
            if (editing || dragging) return;
            editing = true;
            resortTimer.Stop();

            var box = new TextBox { Style = editStyle, Text = t.Text };
            SetupSpelling(box);
            Grid.SetColumn(box, 1);
            label.Visibility = Visibility.Collapsed;
            grid.Children.Add(box);

            bool finished = false;
            Action<bool> finish = keep =>
            {
                if (finished) return;
                finished = true;
                editing = false;
                currentEdit = null;
                editBox = null;
                string text = Clean(box.Text);
                if (keep && text.Length > 0 && text != t.Text) { t.Text = text; AppLog.Write("edited a task"); SaveTasks(); }
                Window.Dispatcher.BeginInvoke(new Action(() => Render()));
                Restart(leaveTimer);
            };

            box.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { finish(true); e.Handled = true; }
                else if (e.Key == Key.Escape) { finish(false); e.Handled = true; }
            };
            box.LostKeyboardFocus += (s, e) =>
            {
                // The right-click spelling menu takes focus for a moment; that isn't "leaving" the edit.
                if (box.ContextMenu != null && box.ContextMenu.IsOpen) return;
                finish(true);
            };
            box.TextChanged += (s, e) => MatchSpellLanguage(box);
            currentEdit = finish;
            editBox = box;

            Window.Dispatcher.BeginInvoke(new Action(() =>
            {
                Keyboard.Focus(box);
                box.SelectAll();
                if (!box.IsKeyboardFocused) finish(false);
            }), DispatcherPriority.Input);
        }

        // ---------- Drag to reorder ----------

        void StartDrag(Border row)
        {
            if (resortTimer.IsEnabled) return; // a ticked task is about to move; wait for it
            pendingRow = null;
            dragging = true;
            dragRow = row;
            row.Background = dragBrush;
            Mouse.OverrideCursor = Cursors.SizeNS;
            list.CaptureMouse();
        }

        void DragTo(double y)
        {
            // Swap with a neighbour once the mouse passes its middle. Open, held and done tasks stay in their own groups.
            for (int guard = 0; guard < list.Children.Count; guard++)
            {
                int i = list.Children.IndexOf(dragRow);
                int group = ((TaskItem)dragRow.Tag).Group;
                var prev = i > 0 ? (FrameworkElement)list.Children[i - 1] : null;
                var next = i < list.Children.Count - 1 ? (FrameworkElement)list.Children[i + 1] : null;

                if (SameGroup(prev, group) && y < Middle(prev))
                {
                    list.Children.RemoveAt(i);
                    list.Children.Insert(i - 1, dragRow);
                }
                else if (SameGroup(next, group) && y > Middle(next))
                {
                    list.Children.RemoveAt(i);
                    list.Children.Insert(i + 1, dragRow);
                }
                else break;
                list.UpdateLayout();
            }
        }

        static bool SameGroup(FrameworkElement row, int group)
        {
            var t = row == null ? null : row.Tag as TaskItem;
            return t != null && t.Group == group;
        }

        double Middle(FrameworkElement row)
        {
            return row.TranslatePoint(new Point(0, 0), list).Y + row.ActualHeight / 2;
        }

        void EndDrag()
        {
            if (!dragging) return;
            dragging = false;
            Mouse.OverrideCursor = null;
            if (list.IsMouseCaptured) list.ReleaseMouseCapture();

            var order = list.Children.Cast<FrameworkElement>().Select(r => r.Tag as TaskItem).Where(t => t != null).ToList();
            if (order.Count == tasks.Count)
            {
                bool moved = !order.SequenceEqual(tasks);
                tasks.Clear();
                tasks.AddRange(order);
                if (moved) AppLog.Write("moved a task");
                SaveTasks();
            }
            dragRow = null;
            Window.Dispatcher.BeginInvoke(new Action(() => Render()));
            Restart(leaveTimer);
        }

        // ---------- Fold ----------

        void SetFolded(bool value, bool save = true)
        {
            folded = value;
            if (value) settingsPopup.IsOpen = false;
            body.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            foldButton.Content = value ? "" : "";
            foldButton.ToolTip = value ? "Unfold" : "Fold";
            UpdateHeader();
            if (save) SaveSettings();
        }

        // Folded: show the next open task (not on hold) with its own check circle. Open: show the title.
        void UpdateHeader()
        {
            nextTask = tasks.FirstOrDefault(x => x.Group == 0);
            bool showNext = folded && nextTask != null;
            nextRow.Visibility  = showNext ? Visibility.Visible : Visibility.Collapsed;
            titleRow.Visibility = showNext ? Visibility.Collapsed : Visibility.Visible;
            settingsButton.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
            nextCheck.IsChecked = false;
            if (nextTask != null)
            {
                nextText.Text = nextTask.Text;
                nextText.ToolTip = nextTask.Text;
                nextRow.FlowDirection = IsRtl(nextTask.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            }
        }

        void TryAutoFold()
        {
            if (!autoFold || folded || moving || editing || dragging) return;
            if (Window.IsMouseOver || Window.IsActive || settingsPopup.IsOpen || MenuOpen()) return;
            SetFolded(true, false);
        }

        // ---------- See-through ----------

        void UpdateOpacity()
        {
            bool solid = (Window.IsMouseOver || Window.IsActive) && !settingsPopup.IsOpen;
            Window.Opacity = solid ? 1.0 : opacity;
        }

        // ---------- Spell check ----------
        // Windows' own spell checker draws a red line under typos; right-click a word to fix it.
        // English and Arabic both work when Windows has that language's spell checker.

        void SetupSpelling(TextBox box)
        {
            SpellCheck.SetIsEnabled(box, spellCheck);
            MatchSpellLanguage(box);
            LoadWords(box);
            box.ContextMenu = new ContextMenu { Style = menuStyle };
            box.ContextMenuOpening += (s, e) => FillSpellMenu(box, e);

            // Tab fixes every typo in the box with its best suggestion. Enter still adds the text as typed.
            box.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Tab) return;
                e.Handled = true; // Tab stays in the box instead of jumping away
                if (!spellCheck || Keyboard.Modifiers != ModifierKeys.None) return;
                // Lowest priority, so the spell checker has finished with the word you just typed.
                Window.Dispatcher.BeginInvoke(new Action(() => FixAllTypos(box)), DispatcherPriority.SystemIdle);
            };
        }

        void FixAllTypos(TextBox box)
        {
            // Find every typo first, then replace from the end so earlier positions don't shift.
            var fixes = new List<Tuple<int, int, string>>();
            int pos = 0;
            while (pos < box.Text.Length)
            {
                int i = box.GetNextSpellingErrorCharacterIndex(pos, System.Windows.Documents.LogicalDirection.Forward);
                if (i < pos) break; // -1 = no more typos
                var error = box.GetSpellingError(i);
                int start = box.GetSpellingErrorStart(i), length = box.GetSpellingErrorLength(i);
                if (error == null || length <= 0) { pos = i + 1; continue; }
                string best = error.Suggestions.FirstOrDefault();
                if (best != null) fixes.Add(Tuple.Create(start, length, best)); // no suggestion: leave it underlined
                pos = Math.Max(start + length, i + 1);
            }
            if (fixes.Count == 0) return;

            box.BeginChange(); // one Ctrl+Z undoes all of it
            try
            {
                for (int k = fixes.Count - 1; k >= 0; k--)
                {
                    box.Select(fixes[k].Item1, fixes[k].Item2);
                    box.SelectedText = fixes[k].Item3;
                }
            }
            finally { box.EndChange(); }
            box.CaretIndex = box.Text.Length;
            AppLog.Write("Tab fixed " + fixes.Count + (fixes.Count == 1 ? " typo" : " typos"));
        }

        // Check Arabic text with the Arabic dictionary and everything else with English.
        static void MatchSpellLanguage(TextBox box)
        {
            string tag = IsRtl(box.Text) ? "ar-SA" : "en-US";
            if (!string.Equals(box.Language.IetfLanguageTag, tag, StringComparison.OrdinalIgnoreCase))
                box.Language = XmlLanguage.GetLanguage(tag);
        }

        // Right-click menu: fixes for the word under the mouse, then Add to dictionary / Ignore, then Cut / Copy / Paste.
        void FillSpellMenu(TextBox box, ContextMenuEventArgs e)
        {
            var menu = box.ContextMenu;
            menu.Items.Clear();

            int index = e.CursorLeft >= 0 ? box.GetCharacterIndexFromPoint(Mouse.GetPosition(box), true) : box.CaretIndex;
            SpellingError error = null;
            int at = -1;
            if (spellCheck)
            {
                foreach (int i in new[] { index, index - 1 }) // also catch a typo just before the caret
                {
                    if (i < 0 || i >= box.Text.Length) continue;
                    error = box.GetSpellingError(i);
                    if (error != null) { at = i; break; }
                }
            }

            if (error != null)
            {
                string word = box.Text.Substring(box.GetSpellingErrorStart(at), box.GetSpellingErrorLength(at));
                var fixes = error.Suggestions.Take(5).ToList();
                foreach (string suggestion in fixes)
                {
                    string fix = suggestion;
                    menu.Items.Add(MenuEntry(fix, () => { error.Correct(fix); AppLog.Write("fixed a spelling"); }, true));
                }
                if (fixes.Count == 0) menu.Items.Add(MenuEntry("No suggestions", null));
                menu.Items.Add(new Separator { Style = menuLineStyle });
                menu.Items.Add(MenuEntry("Add “" + word + "” to dictionary", () => AddWord(word)));
                menu.Items.Add(MenuEntry("Ignore", () => error.IgnoreAll()));
                menu.Items.Add(new Separator { Style = menuLineStyle });
            }

            menu.Items.Add(new MenuItem { Header = "Cut",   Command = ApplicationCommands.Cut,   CommandTarget = box, Style = menuItemStyle });
            menu.Items.Add(new MenuItem { Header = "Copy",  Command = ApplicationCommands.Copy,  CommandTarget = box, Style = menuItemStyle });
            menu.Items.Add(new MenuItem { Header = "Paste", Command = ApplicationCommands.Paste, CommandTarget = box, Style = menuItemStyle });
        }

        MenuItem MenuEntry(string header, Action click, bool strong = false)
        {
            var item = new MenuItem { Header = header, Style = menuItemStyle };
            System.Windows.Automation.AutomationProperties.SetName(item, header);
            if (strong) item.FontWeight = FontWeights.SemiBold;
            if (click == null) item.IsEnabled = false;
            else item.Click += (s, e) => click();
            return item;
        }

        bool MenuOpen()
        {
            return (input.ContextMenu != null && input.ContextMenu.IsOpen) ||
                   (editBox != null && editBox.ContextMenu != null && editBox.ContextMenu.IsOpen);
        }

        // words.lex holds words you added (names, brands). One word per line.
        void AddWord(string word)
        {
            try
            {
                var words = File.Exists(wordsPath)
                    ? File.ReadAllLines(wordsPath).Select(w => w.Trim()).Where(w => w.Length > 0).ToList()
                    : new List<string>();
                if (!words.Contains(word)) words.Add(word);
                File.WriteAllLines(wordsPath, words, Encoding.Unicode);
                AppLog.Write("added a word to your dictionary (" + words.Count + " words)");
            }
            catch (Exception ex)
            {
                AppLog.Write("adding a word FAILED: " + ex.GetType().Name + ": " + ex.Message);
                return;
            }
            LoadWords(input);
            if (editBox != null) LoadWords(editBox);
        }

        void LoadWords(TextBox box)
        {
            try
            {
                var dictionaries = SpellCheck.GetCustomDictionaries(box);
                var uri = new Uri(wordsPath);
                dictionaries.Remove(uri); // remove + add makes it read the file again
                if (File.Exists(wordsPath)) dictionaries.Add(uri);
            }
            catch (Exception ex) { AppLog.Write("loading your dictionary FAILED: " + ex.GetType().Name + ": " + ex.Message); }
        }

        // ---------- Color ----------

        void BuildColorRow()
        {
            foreach (var c in AccentColors)
            {
                string hex = c[1];
                var swatch = new RadioButton
                {
                    Style = swatchStyle,
                    GroupName = "accent",
                    Background = new SolidColorBrush(ParseColor(hex)),
                    ToolTip = c[0],
                    Tag = hex
                };
                System.Windows.Automation.AutomationProperties.SetName(swatch, c[0]);
                swatch.Checked += (s, e) =>
                {
                    if (settingAccent) return; // ticked by SetAccent itself, not by you
                    SetAccent(hex);
                    SaveSettings();
                };
                colorRow.Children.Add(swatch);
            }
        }

        // Swaps the "Accent" brush; checks, switches, the slider and text selection all follow it.
        void SetAccent(string hex)
        {
            Color color;
            try { color = ParseColor(hex); }
            catch { hex = AccentColors[0][1]; color = ParseColor(hex); }
            accent = hex;
            Window.Resources["Accent"] = new SolidColorBrush(color);
            settingAccent = true;
            foreach (RadioButton swatch in colorRow.Children)
                swatch.IsChecked = string.Equals((string)swatch.Tag, hex, StringComparison.OrdinalIgnoreCase);
            settingAccent = false;
        }

        static Color ParseColor(string hex)
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }

        // ---------- Hotkey (Ctrl + Alt + T) ----------

        void RegisterFoldHotkey()
        {
            hwnd = new WindowInteropHelper(Window).Handle;
            HwndSource.FromHwnd(hwnd).AddHook(WndProc);
            if (!RegisterHotKey(hwnd, HotkeyId, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_T))
            {
                hotkeyText.Text = "Ctrl + Alt + T is taken";
                AppLog.Write("Ctrl + Alt + T is used by another app");
            }
        }

        IntPtr WndProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
            {
                handled = true;
                if (!folded) { SetFolded(true); return IntPtr.Zero; }
                SetFolded(false);
                Window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    Window.Activate();
                    Keyboard.Focus(input);
                }), DispatcherPriority.Input);
            }
            return IntPtr.Zero;
        }

        // ---------- Start with Windows ----------

        static bool IsStartupOn()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key != null && key.GetValue(RunName) != null;
            }
            catch { return false; }
        }

        void SetStartup(bool on)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) key.SetValue(RunName, "\"" + Assembly.GetExecutingAssembly().Location + "\"");
                    else key.DeleteValue(RunName, false);
                }
            }
            catch (Exception ex) { Program.Log(Path.GetDirectoryName(settingsPath), ex); }
        }

        // ---------- Saving ----------
        // Tasks are written to disk on every change. Flush() also runs when the app closes
        // or Windows signs out, so nothing half-typed is lost.

        public void Flush(string why)
        {
            AppLog.Write("saving before close (" + why + ")");
            if (currentEdit != null) currentEdit(true);   // keep a task you were editing
            string typed = Clean(input.Text);
            if (typed.Length > 0)                          // keep text you typed but didn't press Enter on
            {
                tasks.Add(new TaskItem { Text = typed });
                input.Clear();
                AppLog.Write("added the text left in the add box");
            }
            SaveTasks();
            SaveSettings();
        }

        void LoadTasks()
        {
            try
            {
                // If the main file is gone or broken, fall back to the copy kept from the save before.
                string path = File.Exists(tasksPath) ? tasksPath : tasksPath + ".bak";
                if (!File.Exists(path)) { AppLog.Write("no saved tasks yet"); return; }
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    if (line.Length < 3 || line[1] != '\t') continue;
                    string text = Clean(line.Substring(2));
                    if (text.Length > 0) tasks.Add(new TaskItem { Done = line[0] == '1', Held = line[0] == '2', Text = text });
                }
                if (path == tasksPath) lastSavedTasks = TasksText();
                AppLog.Write("loaded " + Counts() + " from " + Path.GetFileName(path) +
                             ", last saved " + File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                Program.Log(Path.GetDirectoryName(tasksPath), ex);
                AppLog.Write("loading tasks FAILED: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        string TasksText()
        {
            var sb = new StringBuilder();
            // 0 = open, 1 = done, 2 = on hold
            foreach (var t in tasks) sb.Append(t.Done ? '1' : t.Held ? '2' : '0').Append('\t').Append(t.Text).Append('\n');
            return sb.ToString();
        }

        // tasks.txt.bak keeps the version from before the last change.
        void SaveTasks()
        {
            string text = TasksText();
            if (text == lastSavedTasks) return;
            if (WriteSafe(tasksPath, text, tasksPath + ".bak"))
            {
                lastSavedTasks = text;
                AppLog.Write("saved " + Counts());
            }
            // If it failed, lastSavedTasks stays old, so the next change or the close tries again.
        }

        void LoadSettings()
        {
            double left = double.NaN, top = double.NaN, savedOpacity = 1.0;
            bool startFolded = false;
            try
            {
                if (File.Exists(settingsPath))
                {
                    foreach (var line in File.ReadAllLines(settingsPath))
                    {
                        int i = line.IndexOf('=');
                        if (i < 0) continue;
                        string key = line.Substring(0, i).Trim(), value = line.Substring(i + 1).Trim();
                        double d;
                        bool isNumber = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
                        if (key == "left" && isNumber) left = d;
                        else if (key == "top" && isNumber) top = d;
                        else if (key == "opacity" && isNumber) savedOpacity = Math.Max(0.3, Math.Min(1.0, d));
                        else if (key == "folded") startFolded = value == "1";
                        else if (key == "autofold") autoFold = value == "1";
                        else if (key == "accent" && value.Length > 0) accent = value;
                        else if (key == "spellcheck") spellCheck = value != "0";
                    }
                }
            }
            catch (Exception ex) { Program.Log(Path.GetDirectoryName(settingsPath), ex); }

            // Fall back to the top-right corner if there is no saved spot or it is off-screen now.
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                                  SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (double.IsNaN(left) || double.IsNaN(top) || !screen.Contains(new Point(left + 60, top + 30)))
            {
                if (!double.IsNaN(left)) AppLog.Write("saved window spot is off-screen now, moved it to the top-right corner");
                var work = SystemParameters.WorkArea;
                left = work.Right - Window.Width;
                top = work.Top + 40;
            }
            Window.Left = left;
            Window.Top = top;

            autoFoldSwitch.IsChecked = autoFold;
            startupSwitch.IsChecked = IsStartupOn();
            opacitySlider.Value = savedOpacity;
            opacity = savedOpacity;
            opacityText.Text = (int)Math.Round(opacity * 100) + "%";
            SetAccent(accent);
            spellSwitch.IsChecked = spellCheck;
            SpellCheck.SetIsEnabled(input, spellCheck);
            SetFolded(startFolded || autoFold, false);
        }

        void SaveSettings()
        {
            var c = CultureInfo.InvariantCulture;
            bool ok = WriteSafe(settingsPath,
                "left=" + Window.Left.ToString(c) + "\n" +
                "top=" + Window.Top.ToString(c) + "\n" +
                "folded=" + (folded ? "1" : "0") + "\n" +
                "autofold=" + (autoFold ? "1" : "0") + "\n" +
                "opacity=" + opacity.ToString(c) + "\n" +
                "accent=" + accent + "\n" +
                "spellcheck=" + (spellCheck ? "1" : "0") + "\n");
            if (ok) AppLog.Write("saved settings" + (folded ? " (folded)" : ""));
        }

        // Write to a temp file first, then swap it in, so a crash mid-save can't wipe the file.
        static bool WriteSafe(string path, string content, string backup = null)
        {
            try
            {
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, content, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, backup);
                else File.Move(tmp, path);
                return true;
            }
            catch (Exception ex)
            {
                Program.Log(Path.GetDirectoryName(path), ex);
                AppLog.Write("saving " + Path.GetFileName(path) + " FAILED: " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        // ---------- Dev aid: render to PNG ----------

        public void Snapshot(string windowPng, string settingsPng)
        {
            SavePng(Window, windowPng);
            if (settingsPng == null) { Window.Close(); return; }

            settingsPopup.PopupAnimation = PopupAnimation.None;
            settingsPopup.IsOpen = true;
            Window.Dispatcher.BeginInvoke(new Action(() =>
            {
                var root = (FrameworkElement)PresentationSource.FromVisual(settingsPopup.Child).RootVisual;
                SavePng(root, settingsPng);
                Window.Close();
            }), DispatcherPriority.ApplicationIdle);
        }

        static void SavePng(FrameworkElement element, string path)
        {
            const double scale = 2;
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * scale), (int)Math.Ceiling(element.ActualHeight * scale),
                                             96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bmp.Render(element);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using (var file = File.Create(path)) png.Save(file);
        }

        // ---------- Helpers ----------

        static string Clean(string s)
        {
            return (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        // True when the first real letter is Arabic/Hebrew, so the row reads right-to-left.
        static bool IsRtl(string s)
        {
            foreach (char c in s)
            {
                if ((c >= 0x0590 && c <= 0x08FF) || (c >= 0xFB1D && c <= 0xFDFF) || (c >= 0xFE70 && c <= 0xFEFF)) return true;
                if (char.IsLetter(c)) return false;
            }
            return false;
        }
    }
}
