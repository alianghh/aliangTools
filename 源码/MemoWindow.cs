using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Screen = System.Windows.Forms.Screen;
using DrawingPoint = System.Drawing.Point;

namespace AliangTools
{
    sealed class MemoWindow : Window
    {
        const double MinPaperWidth = 256, MaxPaperWidth = 544;
        readonly Border paper = new Border();
        readonly Grid sheet = new Grid(), header = new Grid();
        readonly TextBlock heading = new TextBlock(), hint = new TextBlock();
        readonly RichTextBox editor = new RichTextBox();
        readonly TextBlock widthProbe = new TextBlock();
        readonly Border picture = new Border();
        readonly Button settings = new Button();
        readonly DispatcherTimer saveTimer = new DispatcherTimer(), keyTimer = new DispatcherTimer();
        readonly string contentPath = Path.Combine(MemoConfig.DataFolder, "内容.xamlpkg");
        readonly string positionPath = Path.Combine(MemoConfig.DataFolder, "位置.txt");
        MemoConfig options;
        IntPtr hwnd;
        HwndSource source;
        bool dirty, finish, loadFailed, fitPending, moving;
        bool temporaryEdit, gesture, mayDrag, mayEdit;
        Point press;
        IntPtr desktopHost;
        int lastLayerCheck;
        string picturePath;
        Rect work;

        public MemoWindow(MemoConfig config)
        {
            Title = "备忘录";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Width = MinPaperWidth;
            SizeToContent = SizeToContent.Height;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            paper.CornerRadius = new CornerRadius(9);
            paper.BorderThickness = new Thickness(1);
            var layers = new Grid();
            picture.CornerRadius = new CornerRadius(8);
            picture.Opacity = 0.19;
            picture.IsHitTestVisible = false;
            layers.Children.Add(picture);
            layers.Children.Add(sheet);
            paper.Child = layers;
            Content = paper;

            sheet.Margin = new Thickness(14, 5, 12, 12);
            sheet.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            sheet.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            header.Height = 29;
            header.Background = Brushes.Transparent;
            header.Cursor = Cursors.SizeAll;
            heading.FontSize = 12;
            heading.FontWeight = FontWeights.SemiBold;
            heading.VerticalAlignment = VerticalAlignment.Center;
            heading.Opacity = 0.78;
            header.Children.Add(heading);
            settings.Content = "\uE713";
            settings.FontFamily = new FontFamily("Segoe MDL2 Assets");
            settings.FontSize = 14;
            settings.Background = Brushes.Transparent;
            settings.BorderThickness = new Thickness(0);
            settings.Cursor = Cursors.Hand;
            settings.Width = 28;
            settings.Height = 25;
            settings.HorizontalAlignment = HorizontalAlignment.Right;
            settings.ToolTip = "打开备忘录设置";
            System.Windows.Automation.AutomationProperties.SetName(settings, "打开备忘录设置");
            settings.Click += delegate
            {
                using (Process.Start(new ProcessStartInfo(App.ExePath, App.ConfigArg() + "--memo-settings") { UseShellExecute = false })) { }
            };
            header.Children.Add(settings);
            header.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (!e.Handled && !settings.IsMouseOver) MovePaper(e);
            };
            sheet.Children.Add(header);

            var body = new Grid();
            Grid.SetRow(body, 1);
            sheet.Children.Add(body);
            editor.Document = new FlowDocument(new Paragraph());
            editor.Document.PagePadding = new Thickness(0);
            var paragraphStyle = new Style(typeof(Paragraph));
            paragraphStyle.Setters.Add(new Setter(Block.MarginProperty, new Thickness(0, 0, 0, 2)));
            editor.Resources.Add(typeof(Paragraph), paragraphStyle);
            editor.FontSize = 16;
            widthProbe.FontSize = editor.FontSize;
            widthProbe.FontFamily = FontFamily;
            editor.MinHeight = 48;
            editor.Padding = new Thickness(0, 3, 0, 0);
            editor.Background = Brushes.Transparent;
            editor.BorderThickness = new Thickness(0);
            editor.FocusVisualStyle = null;
            editor.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            editor.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            editor.AllowDrop = false;
            editor.AcceptsTab = false;
            editor.IsDocumentEnabled = false;
            System.Windows.Automation.AutomationProperties.SetName(editor, "便签正文");
            body.Children.Add(editor);
            hint.Text = "写点什么，或粘贴图片…";
            hint.FontSize = 15;
            hint.Margin = new Thickness(4, 5, 0, 0);
            hint.Opacity = 0.62;
            hint.IsHitTestVisible = false;
            body.Children.Add(hint);

            editor.IsUndoEnabled = false;
            LoadContent();
            editor.IsUndoEnabled = true;
            editor.TextChanged += delegate
            {
                if (loadFailed) return;
                dirty = true;
                saveTimer.Stop();
                saveTimer.Start();
                ScheduleFit();
            };
            saveTimer.Interval = TimeSpan.FromMilliseconds(550);
            saveTimer.Tick += delegate { saveTimer.Stop(); SaveContent(); };
            keyTimer.Tick += delegate
            {
                UpdateDesktopLayer();
                // 有些浮窗接受点击但不激活，因而不会触发 Deactivated。
                if (temporaryEdit && Mouse.Captured == null && MouseButtonDownOutside()) EndTemporaryEdit();
                ApplyMouseStyle();
            };
            CommandManager.AddPreviewExecutedHandler(editor, PasteCommand);
            CommandManager.AddPreviewCanExecuteHandler(editor, delegate(object sender, CanExecuteRoutedEventArgs e)
            {
                if (e.Command == ApplicationCommands.Paste) { e.CanExecute = !editor.IsReadOnly; e.Handled = true; }
            });
            PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (settings.IsMouseOver) return;
                mayDrag = options.ShortcutDrag && ModifierDown();
                mayEdit = editor.IsMouseOver && (AltDown() || mayDrag);
                if (!mayDrag && !mayEdit) return;
                press = e.GetPosition(this);
                gesture = CaptureMouse();
                e.Handled = gesture;
            };
            PreviewMouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (!gesture || !mayDrag || e.LeftButton != MouseButtonState.Pressed) return;
                Point p = e.GetPosition(this);
                if (Math.Abs(p.X - press.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(p.Y - press.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                gesture = false;
                ReleaseMouseCapture();
                MovePaper();
                e.Handled = true;
            };
            PreviewMouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e)
            {
                if (!gesture) return;
                gesture = false;
                ReleaseMouseCapture();
                e.Handled = true;
                if (!mayEdit || loadFailed || !editor.IsMouseOver) return;
                temporaryEdit = options.ClickThrough;
                ApplyMouseStyle();
                editor.IsReadOnly = false;
                Activate();
                editor.Focus();
                TextPointer caret = editor.GetPositionFromPoint(e.GetPosition(editor), true);
                if (caret != null) editor.CaretPosition = caret;
            };
            LostMouseCapture += delegate { if (!IsMouseCaptured) gesture = false; };
            Deactivated += delegate { EndTemporaryEdit(); };
            SourceInitialized += delegate
            {
                hwnd = new WindowInteropHelper(this).Handle;
                source = HwndSource.FromHwnd(hwnd);
                source.AddHook(WindowMessage);
                RestorePosition();
                ApplyMouseStyle();
                ScheduleFit();
            };
            SizeChanged += delegate { if (!moving && source != null) ClampToWork(); };
            Apply(config);
        }

        public void Apply(MemoConfig config)
        {
            options = config;
            Topmost = options.Topmost;
            lastLayerCheck = unchecked(Environment.TickCount - 150);
            UpdateDesktopLayer();
            var c = options.Paper;
            var ink = MemoConfig.Ink(c);
            var text = new SolidColorBrush(Color.FromRgb(ink.R, ink.G, ink.B));
            paper.Background = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
            paper.BorderBrush = new SolidColorBrush(Color.FromArgb(70, ink.R, ink.G, ink.B));
            heading.Foreground = hint.Foreground = editor.Foreground = settings.Foreground = text;
            editor.CaretBrush = text;
            if (!options.ClickThrough) temporaryEdit = false;
            editor.IsReadOnly = loadFailed || (options.ClickThrough && !temporaryEdit);
            if (options.Picture != picturePath)
            {
                picture.Background = null;
                picturePath = options.Picture;
                if (picturePath.Length > 0)
                {
                    try { picture.Background = new ImageBrush(MemoImages.FromFile(picturePath, 1024)) { Stretch = Stretch.UniformToFill }; }
                    catch (Exception ex) { Log.Error(Log.Memo, "便签底图读取失败：" + ex.Message); picturePath = null; }
                }
            }
            keyTimer.Interval = TimeSpan.FromMilliseconds(options.ClickThrough ? 25 : 120);
            keyTimer.Start();
            ApplyMouseStyle();
        }

        void EndTemporaryEdit()
        {
            if (!temporaryEdit) return;
            temporaryEdit = false;
            editor.IsReadOnly = true;
            SaveContent();
            ApplyMouseStyle();
        }

        bool MouseButtonDownOutside()
        {
            if (GetAsyncKeyState(1) >= 0 && GetAsyncKeyState(2) >= 0 && GetAsyncKeyState(4) >= 0) return false;
            var cursor = System.Windows.Forms.Cursor.Position;
            Point p = PointFromScreen(new Point(cursor.X, cursor.Y));
            return p.X < 0 || p.Y < 0 || p.X >= ActualWidth || p.Y >= ActualHeight;
        }

        // 贴在桌面图标窗口正上方。单击壁纸也会让桌面获得焦点，
        // 此时屏幕上可能还有普通窗口，所以不能根据前台窗口决定是否全局置顶。
        void UpdateDesktopLayer()
        {
            if (hwnd == IntPtr.Zero) return;
            int now = Environment.TickCount;
            if (unchecked((uint)(now - lastLayerCheck)) < 150) return;
            lastLayerCheck = now;
            const uint keepBoundsAndFocus = 0x0213; // NOSIZE | NOMOVE | NOACTIVATE | NOOWNERZORDER
            bool topmost = (GetWindowLong(hwnd, ExStyle) & 8) != 0;
            if (options.Topmost)
            {
                if (!topmost) SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, keepBoundsAndFocus);
                return;
            }
            if (topmost) SetWindowPos(hwnd, new IntPtr(-2), 0, 0, 0, 0, keepBoundsAndFocus);
            if (desktopHost == IntPtr.Zero || !HasDesktopView(desktopHost))
            {
                desktopHost = GetShellWindow();
                if (desktopHost == IntPtr.Zero) return;
                if (!HasDesktopView(desktopHost))
                {
                    IntPtr worker = IntPtr.Zero;
                    while ((worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
                        if (HasDesktopView(worker)) { desktopHost = worker; break; }
                }
            }
            if (IsIconic(hwnd) && GetForegroundWindow() == desktopHost) ShowWindow(hwnd, 4);
            IntPtr above = GetWindow(desktopHost, 3); // GW_HWNDPREV
            if (above == hwnd) return;
            // 桌面上方只有置顶窗口时，HWND_TOP 仍处于普通窗口层。
            if (above != IntPtr.Zero && (GetWindowLong(above, ExStyle) & 8) != 0) above = IntPtr.Zero;
            SetWindowPos(hwnd, above, 0, 0, 0, 0, keepBoundsAndFocus);
        }

        static bool HasDesktopView(IntPtr window)
        {
            return FindWindowEx(window, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero;
        }

        void PasteCommand(object sender, ExecutedRoutedEventArgs e)
        {
            if (e.Command != ApplicationCommands.Paste) return;
            e.Handled = true;
            if (editor.IsReadOnly) return;
            try
            {
                var data = Clipboard.GetDataObject();
                if (data == null) return;
                var images = MemoImages.ForPaste(data);
                if (images.Count == 0)
                {
                    string value = data.GetData(DataFormats.UnicodeText) as string;
                    if (value != null) { editor.Selection.Text = value; editor.CaretPosition = editor.Selection.End; }
                    return;
                }
                editor.BeginChange();
                try
                {
                    editor.Selection.Text = "";
                    foreach (var bitmap in images)
                    {
                        double width = Math.Min(460, Math.Min(bitmap.Width, bitmap.Width * 480 / Math.Max(1, bitmap.Height)));
                        var image = new Image { Source = bitmap, Width = Math.Max(1, width), Stretch = Stretch.Uniform };
                        var inline = new InlineUIContainer(image, editor.CaretPosition);
                        editor.CaretPosition = inline.ElementEnd.GetInsertionPosition(LogicalDirection.Forward);
                    }
                }
                finally { editor.EndChange(); }
            }
            catch (Exception ex) { Log.Error(Log.Memo, "粘贴失败：" + ex.GetType().Name); MessageBox.Show(this, "粘贴失败：" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        }

        TextRange AllContent() { return new TextRange(editor.Document.ContentStart, editor.Document.ContentEnd); }

        void LoadContent()
        {
            if (!File.Exists(contentPath)) return;
            try
            {
                using (var stream = File.OpenRead(contentPath)) AllContent().Load(stream, DataFormats.XamlPackage);
                // 富文本包会把保存时的字色写进正文；还原继承关系后，旧文字也会跟随纸张颜色。
                editor.Document.ClearValue(TextElement.ForegroundProperty);
                for (TextPointer p = editor.Document.ContentStart; p != null; p = p.GetNextContextPosition(LogicalDirection.Forward))
                    if (p.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart)
                    {
                        var element = p.GetAdjacentElement(LogicalDirection.Forward) as TextElement;
                        if (element != null) element.ClearValue(TextElement.ForegroundProperty);
                    }
                editor.CaretPosition = editor.Document.ContentEnd;
            }
            catch (Exception ex)
            {
                loadFailed = true;
                ErrorStatus("正文读取失败", ex);
            }
        }

        static void WriteAtomic(string path, Action<FileStream> write)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            using (var stream = File.Create(tmp)) write(stream);
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }

        DateTime nextSaveLog;

        void SaveContent()
        {
            if (!dirty || loadFailed) return;
            try
            {
                WriteAtomic(contentPath, delegate(FileStream s) { AllContent().Save(s, DataFormats.XamlPackage); });
                dirty = false;
                if (!string.IsNullOrEmpty(heading.Text) || DateTime.UtcNow >= nextSaveLog)
                {
                    Log.Write(Log.Memo, "便签内容已保存");
                    nextSaveLog = DateTime.UtcNow.AddMinutes(1);
                }
                heading.Text = "";
                heading.ToolTip = null;
                saveTimer.Interval = TimeSpan.FromMilliseconds(550);
            }
            catch (Exception ex)
            {
                ErrorStatus("正文保存失败", ex);
                saveTimer.Interval = TimeSpan.FromSeconds(4);
                if (!finish) saveTimer.Start();
            }
        }

        void ErrorStatus(string message, Exception error)
        {
            string detail = error.Message;
            if (heading.Text != message || !object.Equals(heading.ToolTip, detail))
                Log.Error(Log.Memo, message + "：" + error.GetType().Name + " (0x" + error.HResult.ToString("X8") + ")");
            heading.Text = message;
            heading.ToolTip = detail;
        }

        void ScheduleFit()
        {
            if (fitPending || source == null) return;
            fitPending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate { fitPending = false; FitContent(); }));
        }

        void FitContent()
        {
            double limit = Math.Max(1, Math.Min(MaxPaperWidth, work.Width) - 52);
            double widest = 0;
            bool empty = editor.Document.Blocks.Count <= 1;
            foreach (Block block in editor.Document.Blocks)
            {
                var p = block as Paragraph;
                if (p == null) { widest = limit; empty = false; continue; }
                double line = 0;
                foreach (Inline item in p.Inlines)
                {
                    var container = item as InlineUIContainer;
                    var image = container == null ? null : container.Child as Image;
                    if (image != null)
                    {
                        empty = false;
                        image.MaxWidth = limit;
                        line += Math.Min(image.Width, limit);
                    }
                    else if (item is LineBreak) { empty = false; widest = Math.Max(widest, line); line = 0; }
                    else
                    {
                        string value = new TextRange(item.ContentStart, item.ContentEnd).Text;
                        if (value.Length == 0) continue;
                        empty = false;
                        if (line >= limit || widest >= limit || value.Length > 512) line = limit;
                        else
                        {
                            widthProbe.Text = value;
                            widthProbe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                            line += widthProbe.DesiredSize.Width;
                        }
                    }
                }
                widest = Math.Max(widest, line);
            }
            hint.Visibility = empty && !loadFailed ? Visibility.Visible : Visibility.Collapsed;
            Width = Math.Min(work.Width, Math.Max(MinPaperWidth, Math.Min(widest, limit) + 52));
            editor.MaxHeight = Math.Max(48, work.Height * 0.75 - 50);
            ClampToWork();
        }

        void RestorePosition()
        {
            DrawingPoint point = Screen.PrimaryScreen.WorkingArea.Location;
            bool restored = false;
            try
            {
                if (File.Exists(positionPath))
                {
                    string[] xy = File.ReadAllText(positionPath).Split(',');
                    int x, y;
                    if (xy.Length == 2 && int.TryParse(xy[0], out x) && int.TryParse(xy[1], out y))
                    {
                        point = new DrawingPoint(x, y);
                        restored = true;
                    }
                }
            }
            catch (IOException ex) { Log.Error(Log.Memo, "读取便签位置失败：" + ex.Message); }
            SetWork(point);
            Point dip = source.CompositionTarget.TransformFromDevice.Transform(new Point(point.X, point.Y));
            Left = restored ? dip.X : work.Right - Width - 32;
            Top = restored ? dip.Y : work.Top + 48;
            ClampToWork();
        }

        void SetWork(DrawingPoint pixel)
        {
            var bounds = Screen.FromPoint(pixel).WorkingArea;
            var fromPixels = source.CompositionTarget.TransformFromDevice;
            work = new Rect(fromPixels.Transform(new Point(bounds.Left, bounds.Top)), fromPixels.Transform(new Point(bounds.Right, bounds.Bottom)));
        }

        void ClampToWork()
        {
            if (work.Width <= 0 || moving) return;
            double x = Math.Max(work.Left, Math.Min(Left, work.Right - Width));
            double y = Math.Max(work.Top, Math.Min(Top, work.Bottom - Math.Max(80, ActualHeight)));
            if (Left != x) Left = x;
            if (Top != y) Top = y;
        }

        void MovePaper(MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || moving || Mouse.LeftButton != MouseButtonState.Pressed) return;
            e.Handled = true;
            MovePaper();
        }

        void MovePaper()
        {
            moving = true;
            try { DragMove(); }
            finally { moving = false; }
            SetWork(System.Windows.Forms.Cursor.Position);
            FitContent();
            RememberPosition();
        }

        void RememberPosition()
        {
            if (source == null || source.CompositionTarget == null) return;
            var pixel = source.CompositionTarget.TransformToDevice.Transform(new Point(Left, Top));
            string value = ((int)Math.Round(pixel.X)) + "," + ((int)Math.Round(pixel.Y));
            try { WriteAtomic(positionPath, delegate(FileStream s) { using (var w = new StreamWriter(s)) w.Write(value); }); }
            catch (Exception ex) { Log.Error(Log.Memo, "保存便签位置失败：" + ex.Message); }
        }

        bool ModifierDown()
        {
            int key = options.Modifier == "Ctrl" ? 0x11 : options.Modifier == "Shift" ? 0x10 : 0x12;
            return (GetAsyncKeyState(key) & 0x8000) != 0;
        }

        const int ExStyle = -20, Transparent = 0x20, NoActivate = 0x08000000, ToolWindow = 0x80;
        static bool AltDown() { return (GetAsyncKeyState(0x12) & 0x8000) != 0; }

        void ApplyMouseStyle()
        {
            if (hwnd == IntPtr.Zero || moving) return;
            int style = GetWindowLong(hwnd, ExStyle);
            int next = (style & ~(Transparent | NoActivate)) | ToolWindow;
            if (options.ClickThrough && !temporaryEdit)
            {
                if (!gesture && !AltDown() && !(options.ShortcutDrag && ModifierDown())) next |= Transparent | NoActivate;
            }
            if (next != style) SetWindowLong(hwnd, ExStyle, next);
        }

        IntPtr WindowMessage(IntPtr handle, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0011) SaveContent(); // WM_QUERYENDSESSION
            if (msg == 0x007E || (msg == 0x001A && wParam.ToInt64() == 47)) // 显示器或工作区变更
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (source.CompositionTarget == null) return;
                    var pixel = source.CompositionTarget.TransformToDevice.Transform(new Point(Left, Top));
                    SetWork(new DrawingPoint((int)pixel.X, (int)pixel.Y));
                    FitContent();
                }));
            return IntPtr.Zero;
        }

        public void Finish()
        {
            finish = true;
            keyTimer.Stop();
            saveTimer.Stop();
            SaveContent();
            Close();
            Dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (!finish) { SaveContent(); e.Cancel = true; }
        }

        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int style);
    }
}
