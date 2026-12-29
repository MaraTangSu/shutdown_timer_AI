using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Wpf = System.Windows.Media;
using WpfImaging = System.Windows.Media.Imaging;

namespace ShutdownTimer
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 알림 전용 모드: 창 없이 백그라운드에서 대기하다가 종료 10초 전에 알림을 띄운다
            long ticks;
            if (args.Length == 2 && args[0] == "--alert" && long.TryParse(args[1], out ticks))
            {
                AlertWatcher.Run(new DateTime(ticks));
                return;
            }

            Application.Run(new MainForm());
        }
    }

    // 예약 시각과 배경 이미지를 %LOCALAPPDATA%\ShutdownTimer 에 저장
    static class Storage
    {
        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShutdownTimer");
        static readonly string ScheduleFile = Path.Combine(Dir, "schedule.txt");
        public static readonly string BackgroundFile = Path.Combine(Dir, "background.png");

        public static DateTime? LoadSchedule()
        {
            try
            {
                long ticks;
                if (File.Exists(ScheduleFile) && long.TryParse(File.ReadAllText(ScheduleFile).Trim(), out ticks)
                    && ticks > 0 && ticks <= DateTime.MaxValue.Ticks) // 손상된 값은 무시
                    return new DateTime(ticks);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return null;
        }

        public static void SaveSchedule(DateTime target)
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(ScheduleFile, target.Ticks.ToString());
        }

        public static void ClearSchedule()
        {
            try { File.Delete(ScheduleFile); } catch (IOException) { }
        }
    }

    static class AlertWatcher
    {
        const int WarnSeconds = 10;

        static string MutexName(DateTime target)
        {
            return @"Local\ShutdownTimer.Alert." + target.Ticks;
        }

        // 이 예약의 알림 프로세스가 살아 있는지 (재부팅·로그오프하면 사라진다)
        public static bool IsRunning(DateTime target)
        {
            Mutex m;
            if (!Mutex.TryOpenExisting(MutexName(target), out m)) return false;
            m.Dispose();
            return true;
        }

        public static void Run(DateTime target)
        {
            using (var mutex = new Mutex(false, MutexName(target)))
            {
                // 같은 예약의 알림이 이미 있으면 중복으로 띄우지 않는다
                try { if (!mutex.WaitOne(3000)) return; }
                catch (AbandonedMutexException) { }

                if (WaitUntilWarning(target)) ShowWarning();
                mutex.ReleaseMutex();
            }
        }

        // 알림을 띄울 때가 되면 true, 예약이 취소되거나 바뀌면 false
        static bool WaitUntilWarning(DateTime target)
        {
            int misses = 0;
            while (true)
            {
                // 파일이 잠깐 잠겨서 못 읽은 것일 수 있으므로 연속 3번 다를 때만 끝낸다
                DateTime? current = Storage.LoadSchedule();
                bool match = current != null && current.Value == target;
                misses = match ? 0 : misses + 1;
                if (misses >= 3) return false;

                if (match && DateTime.Now >= target.AddSeconds(-WarnSeconds)) return true;
                Thread.Sleep(500);
            }
        }

        static void ShowWarning()
        {
            // DefaultDesktopOnly 옵션은 최신 Windows에서 창이 안 보이는 경우가 있어서,
            // 보이지 않는 TopMost 창을 주인으로 삼아 맨 위에 띄운다
            using (var owner = new Form())
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                owner.FormBorderStyle = FormBorderStyle.None;
                owner.ShowInTaskbar = false;
                owner.StartPosition = FormStartPosition.Manual;
                owner.Bounds = new Rectangle(wa.Left + wa.Width / 2, wa.Top + wa.Height / 2, 1, 1);
                owner.Opacity = 0;
                owner.TopMost = true;
                owner.Show();
                owner.Activate();
                MessageBox.Show(owner,
                    WarnSeconds + "초 후 PC가 종료됩니다!\n작업 중인 파일을 저장하세요.",
                    "종료 알림", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    // 위/아래로 드래그하거나 마우스 휠로 값을 바꾸는 숫자 라벨
    class DragNumber : Label
    {
        const int PixelsPerStep = 12;

        public int Value { get; private set; }
        public int Modulo { get; set; }
        public int Step { get; set; }
        public event EventHandler ValueChanged;
        // 최댓값을 넘어 0으로 돌아가면 +1, 0 아래로 내려가면 -1 (예: 분 50→00 이면 시 +1)
        public event Action<int> Carry;

        bool dragging;
        int startY;
        int appliedSteps;

        public DragNumber(int modulo, int step, int initial)
        {
            Modulo = modulo;
            Step = step;
            Cursor = Cursors.SizeNS;
            TextAlign = ContentAlignment.MiddleCenter;
            SetValue(initial);
        }

        public void SetValue(int v)
        {
            v = ((v % Modulo) + Modulo) % Modulo;
            Value = v;
            Text = v.ToString("00");
            if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
        }

        void StepBy(int direction)
        {
            int raw = Value + direction * Step;
            int carry = raw >= Modulo ? 1 : raw < 0 ? -1 : 0;
            SetValue(raw);
            if (carry != 0 && Carry != null) Carry(carry);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            dragging = true;
            startY = Cursor.Position.Y;
            appliedSteps = 0;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            int steps = (startY - Cursor.Position.Y) / PixelsPerStep; // 위로 끌면 증가
            // 한 칸씩 움직여야 지나가는 50→00 경계마다 시가 바뀐다
            while (appliedSteps < steps) { StepBy(1); appliedSteps++; }
            while (appliedSteps > steps) { StepBy(-1); appliedSteps--; }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            dragging = false;
            Capture = false;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            // 휠 한 칸(120) = 한 단계. 터치패드처럼 작은 값이 여러 번 오면 모아서 처리
            wheelAccum += e.Delta;
            while (wheelAccum >= 120) { StepBy(1); wheelAccum -= 120; }
            while (wheelAccum <= -120) { StepBy(-1); wheelAccum += 120; }
        }

        int wheelAccum;

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            Focus(); // 휠 이벤트를 받기 위해
        }
    }

    // 글자 주위에 흰 테두리를 둘러서 밝은 배경·어두운 배경 모두에서 잘 보이는 라벨
    class OutlineLabel : Label
    {
        public Color OutlineColor { get; set; }

        public OutlineLabel()
        {
            OutlineColor = Color.White;
            BackColor = Color.Transparent;
            TextAlign = ContentAlignment.MiddleCenter;
            DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (string.IsNullOrEmpty(Text)) return;

            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float emSize = Font.SizeInPoints * g.DpiY / 72f;
            float outline = Math.Max(3f, emSize / 7f);

            using (var path = new GraphicsPath())
            using (var format = MakeFormat(TextAlign))
            using (var pen = new Pen(OutlineColor, outline) { LineJoin = LineJoin.Round })
            using (var fill = new SolidBrush(ForeColor))
            {
                var rect = new RectangleF(outline / 2, 0, Width - outline, Height);
                path.AddString(Text, Font.FontFamily, (int)Font.Style, emSize, rect, format);
                g.DrawPath(pen, path);
                g.FillPath(fill, path);
            }
        }

        static StringFormat MakeFormat(ContentAlignment align)
        {
            var f = new StringFormat(StringFormatFlags.NoWrap);
            string name = align.ToString(); // 예: MiddleCenter
            f.LineAlignment = name.StartsWith("Top") ? StringAlignment.Near
                            : name.StartsWith("Bottom") ? StringAlignment.Far : StringAlignment.Center;
            f.Alignment = name.EndsWith("Left") ? StringAlignment.Near
                        : name.EndsWith("Right") ? StringAlignment.Far : StringAlignment.Center;
            return f;
        }
    }

    class MainForm : Form
    {
        static readonly Color SubTextColor = Color.FromArgb(55, 55, 55);

        readonly Label currentTimeLabel;
        readonly Label statusLabel;
        readonly DragNumber hourBox;
        readonly DragNumber minuteBox;
        readonly System.Windows.Forms.Timer clock;

        public MainForm()
        {
            Text = "잘가요 타이머";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); // exe에 넣은 아이콘을 창에도 사용
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(400, 396);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            BackgroundImageLayout = ImageLayout.Stretch;
            DoubleBuffered = true;
            Font = new Font("Malgun Gothic", 9f);

            var currentCaption = MakeLabel("현재 시간", 10f, FontStyle.Regular, SubTextColor);
            currentCaption.SetBounds(0, 14, 400, 22);

            currentTimeLabel = MakeLabel("", 30f, FontStyle.Bold, Color.Black);
            currentTimeLabel.SetBounds(0, 36, 400, 54);

            var targetCaption = MakeLabel("지정할 시간  (위/아래로 드래그 · 휠)", 10f, FontStyle.Regular, SubTextColor);
            targetCaption.SetBounds(0, 100, 400, 22);

            hourBox = new DragNumber(24, 1, 18);
            StyleNumber(hourBox);
            hourBox.SetBounds(105, 124, 80, 60);

            var colon = MakeLabel(":", 28f, FontStyle.Bold, Color.Black);
            colon.SetBounds(185, 124, 30, 60);

            minuteBox = new DragNumber(60, 10, 0);
            StyleNumber(minuteBox);
            minuteBox.SetBounds(215, 124, 80, 60);
            minuteBox.Carry += delegate(int carry) { hourBox.SetValue(hourBox.Value + carry); };

            var hourHint = MakeLabel("시 (1시간)", 8f, FontStyle.Regular, SubTextColor);
            hourHint.SetBounds(95, 186, 100, 18);
            var minuteHint = MakeLabel("분 (10분)", 8f, FontStyle.Regular, SubTextColor);
            minuteHint.SetBounds(205, 186, 100, 18);

            var scheduleButton = new Button { Text = "지정시간에 종료" };
            scheduleButton.SetBounds(95, 212, 130, 30);
            scheduleButton.Click += delegate { Schedule(hourBox.Value, minuteBox.Value); };

            var cancelButton = new Button { Text = "예약 취소" };
            cancelButton.SetBounds(231, 212, 74, 30);
            cancelButton.Click += delegate { CancelShutdown(); };

            var leaveButton = new Button
            {
                Text = "6시에 퇴근",
                Font = new Font("Malgun Gothic", 16f, FontStyle.Bold),
                BackColor = Color.FromArgb(230, 70, 50),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            leaveButton.FlatAppearance.BorderSize = 0;
            leaveButton.SetBounds(60, 256, 280, 60);
            leaveButton.Click += delegate { Schedule(18, 0); };

            statusLabel = MakeLabel("예약 없음", 9f, FontStyle.Bold, SubTextColor);
            statusLabel.SetBounds(0, 322, 400, 20);

            var supportLabel = MakeLabel("support by claude", 8f, FontStyle.Regular, SubTextColor);
            supportLabel.TextAlign = ContentAlignment.MiddleLeft;
            supportLabel.SetBounds(6, 368, 180, 20);

            var authorLabel = MakeLabel("by 마라탕수육", 8f, FontStyle.Regular, SubTextColor);
            authorLabel.TextAlign = ContentAlignment.MiddleRight;
            authorLabel.SetBounds(200, 348, 182, 20);

            var versionLabel = MakeLabel("ver 1.2", 8f, FontStyle.Regular, SubTextColor);
            versionLabel.TextAlign = ContentAlignment.MiddleRight;
            versionLabel.SetBounds(200, 368, 182, 20);

            // 우측 하단 구석의 보이지 않는 버튼: 클릭하면 배경 이미지 메뉴
            var hiddenButton = new Label { BackColor = Color.Transparent };
            hiddenButton.SetBounds(384, 380, 16, 16);
            var bgMenu = new ContextMenuStrip();
            bgMenu.Items.Add("배경 이미지 선택...", null, delegate { ChooseBackground(); });
            bgMenu.Items.Add("복사한 이미지 붙여넣기 (Ctrl+V)", null, delegate { PasteBackground(); });
            bgMenu.Items.Add("기본 배경으로", null, delegate { ResetBackground(); });
            hiddenButton.Click += delegate { bgMenu.Show(hiddenButton, new Point(0, 0), ToolStripDropDownDirection.AboveLeft); };

            Controls.AddRange(new Control[] {
                hiddenButton,
                currentCaption, currentTimeLabel, targetCaption,
                hourBox, colon, minuteBox, hourHint, minuteHint,
                scheduleButton, cancelButton, leaveButton, statusLabel,
                supportLabel, authorLabel, versionLabel
            });

            LoadBackground();
            RestoreSchedule();

            clock = new System.Windows.Forms.Timer { Interval = 500 };
            clock.Tick += delegate { UpdateClock(); };
            clock.Start();
            UpdateClock();
        }

        static Label MakeLabel(string text, float size, FontStyle style, Color color)
        {
            return new OutlineLabel
            {
                Text = text,
                Font = new Font("Malgun Gothic", size, style),
                ForeColor = color
            };
        }

        static void StyleNumber(DragNumber box)
        {
            box.Font = new Font("Malgun Gothic", 28f, FontStyle.Bold);
            box.BackColor = Color.FromArgb(242, 244, 247);
            box.ForeColor = Color.FromArgb(30, 60, 120);
        }

        void UpdateClock()
        {
            currentTimeLabel.Text = DateTime.Now.ToString("HH:mm:ss");
            RefreshStatus();
        }

        // 예약 파일에 맞춰 상태 문구를 갱신 (예약이 사라지거나 자정이 지나도 맞게 표시)
        void RefreshStatus()
        {
            DateTime? target = Storage.LoadSchedule();
            string text = target == null || target.Value <= DateTime.Now
                ? "예약 없음" : Describe(target.Value) + " 종료 예약됨";
            if (statusLabel.Text != text) statusLabel.Text = text;
        }

        // 프로그램을 다시 켰을 때, 파일에 남은 예약이 Windows에도 실제로 걸려 있는지 확인
        void RestoreSchedule()
        {
            DateTime? target = Storage.LoadSchedule();
            if (target == null) return;
            if (target.Value <= DateTime.Now)
            {
                Storage.ClearSchedule();
                return;
            }
            if (AlertWatcher.IsRunning(target.Value)) return;

            // 알림 프로세스가 없다 = 재부팅이나 로그오프를 했다.
            // Windows에는 예약을 조회하는 명령이 없어서, 취소가 되는지로 확인하고 되면 다시 건다
            int code = RunShutdown("/a");
            if (code == NoShutdownInProgress)
                Storage.ClearSchedule();
            else if (code != 0 || Register(target.Value))
                StartAlert(target.Value);
            else
                Storage.ClearSchedule();
        }

        static string Describe(DateTime target)
        {
            return DescribeDay(target) + target.ToString("HH:mm");
        }

        static string DescribeDay(DateTime target)
        {
            return target.Date == DateTime.Today ? "오늘 " : "내일 ";
        }

        void Schedule(int hour, int minute)
        {
            DateTime now = DateTime.Now;
            DateTime target = now.Date.AddHours(hour).AddMinutes(minute);
            if (target <= now) target = target.AddDays(1); // 이미 지난 시간이면 내일

            string when = Describe(target);

            DateTime? existing = Storage.LoadSchedule();
            if (existing != null && existing.Value <= now) existing = null;
            bool same = existing != null && Describe(existing.Value) == when;

            if (same)
            {
                // 다른 곳에서 취소됐을 수도 있으므로 아래에서 다시 걸고 안내한다
                target = existing.Value;
            }
            else if (existing != null)
            {
                var change = MessageBox.Show(
                    "이미 " + Describe(existing.Value) + "에 종료 예약이 되어 있습니다.\n" + when + "(으)로 변경할까요?",
                    "종료 예약", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (change != DialogResult.Yes) return;
            }
            else
            {
                var answer = MessageBox.Show(
                    when + "에 컴퓨터를 종료할까요?\n(남은 시간: " + FormatSpan(SecondsUntil(target)) + ")",
                    "종료 예약", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) return;
            }

            // 확인 창을 열어 둔 사이에 지정한 시간이 지난 경우
            if (target <= DateTime.Now)
            {
                MessageBox.Show("지정한 시간이 이미 지났습니다. 다시 예약해 주세요.", "종료 예약",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            int code = RunShutdown("/a"); // 기존 예약이 있으면 먼저 취소
            if (code != 0 && code != NoShutdownInProgress)
            {
                MessageBox.Show("종료 예약에 실패했습니다. (오류 " + code + ")", "오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (!Register(target))
            {
                // 방금 취소한 기존 예약을 되살린다
                bool restored = existing != null && existing.Value > DateTime.Now && Register(existing.Value);
                if (!restored) Storage.ClearSchedule();
                RefreshStatus();
                MessageBox.Show("종료 예약에 실패했습니다.\n" + (restored
                    ? "기존 예약(" + Describe(existing.Value) + ")은 그대로 유지됩니다."
                    : "현재 걸려 있는 종료 예약이 없습니다."), "오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // 예약 파일이 바뀌면 이전 알림 프로세스는 스스로 종료됨
            Storage.SaveSchedule(target);
            StartAlert(target); // 같은 예약의 알림이 이미 있으면 새 프로세스가 스스로 끝난다
            RefreshStatus();

            if (same)
                MessageBox.Show("이미 " + when + "에 종료 예약이 되어 있습니다.", "종료 예약",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void CancelShutdown()
        {
            int code = RunShutdown("/a");
            if (code != 0 && code != NoShutdownInProgress)
            {
                MessageBox.Show("종료 예약을 취소하지 못했습니다. (오류 " + code + ")\n예약된 시각에 PC가 종료될 수 있습니다.",
                    "오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            Storage.ClearSchedule();
            RefreshStatus();
            MessageBox.Show(code == 0 ? "종료 예약을 취소했습니다." : "취소할 종료 예약이 없습니다.",
                "종료 예약", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        const int NoShutdownInProgress = 1116; // shutdown /a: 걸려 있는 예약이 없음

        static int SecondsUntil(DateTime target)
        {
            return Math.Max(0, (int)Math.Ceiling((target - DateTime.Now).TotalSeconds));
        }

        // 남은 시간은 실제로 거는 순간에 계산한다
        static bool Register(DateTime target)
        {
            return RunShutdown("/s /t " + SecondsUntil(target)) == 0;
        }

        static void StartAlert(DateTime target)
        {
            Process.Start(Application.ExecutablePath, "--alert " + target.Ticks);
        }

        static string FormatSpan(int seconds)
        {
            int h = seconds / 3600;
            int m = (seconds % 3600 + 59) / 60;
            if (m == 60) { h++; m = 0; }
            return h > 0 ? h + "시간 " + m + "분" : m + "분";
        }

        static int RunShutdown(string args)
        {
            var psi = new ProcessStartInfo("shutdown", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false
            };
            using (var p = Process.Start(psi))
            {
                p.WaitForExit();
                return p.ExitCode;
            }
        }

        void ChooseBackground()
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = "배경 이미지 선택";
                dialog.Filter = "이미지 파일|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|모든 파일|*.*";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                PreviewAndApply(LoadCoverFromFile(dialog.FileName));
            }
        }

        void PasteBackground()
        {
            Bitmap cover = null;
            string file = null;
            try
            {
                if (Clipboard.ContainsImage())
                {
                    using (var src = Clipboard.GetImage())
                        if (src != null) cover = MakeCover(src, ClientSize);
                }
                else if (Clipboard.ContainsFileDropList() && Clipboard.GetFileDropList().Count > 0)
                {
                    file = Clipboard.GetFileDropList()[0]; // 탐색기에서 이미지 파일을 복사한 경우
                }
            }
            catch (ExternalException)
            {
                MessageBox.Show("다른 프로그램이 클립보드를 사용 중입니다.\n잠시 후 다시 시도하세요.", "붙여넣기",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (file != null) cover = LoadCoverFromFile(file);
            else if (cover == null)
                MessageBox.Show("클립보드에 이미지가 없습니다.\n이미지를 복사한 뒤 다시 시도하세요.", "붙여넣기",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            PreviewAndApply(cover);
        }

        Bitmap LoadCoverFromFile(string path)
        {
            try
            {
                using (var src = LoadImage(path))
                {
                    return MakeCover(src, ClientSize);
                }
            }
            catch (NotSupportedException) // Windows에 이 형식의 코덱이 없음
            {
                MessageBox.Show("지원하지 않는 이미지 형식이거나 손상된 파일입니다.\nPNG, JPG, BMP, GIF, WEBP 파일을 사용하세요.", "오류",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return null;
            }
            catch (Exception ex)
            {
                MessageBox.Show("이미지를 불러올 수 없습니다.\n" + ex.Message, "오류",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return null;
            }
        }

        static Image LoadImage(string path)
        {
            try
            {
                Image image = Image.FromFile(path);
                ApplyExifRotation(image);
                return image;
            }
            catch (OutOfMemoryException) // GDI+는 모르는 형식일 때 이 예외를 던진다
            {
                return LoadWithWindowsCodec(path);
            }
        }

        // GDI+가 못 읽는 형식(webp 등)은 Windows에 설치된 이미지 코덱으로 읽는다
        static Bitmap LoadWithWindowsCodec(string path)
        {
            WpfImaging.BitmapFrame frame;
            using (var stream = File.OpenRead(path))
            {
                try
                {
                    frame = WpfImaging.BitmapFrame.Create(stream,
                        WpfImaging.BitmapCreateOptions.IgnoreColorProfile, WpfImaging.BitmapCacheOption.OnLoad);
                }
                catch (Exception ex) // 손상된 파일은 코덱마다 다른 예외를 던진다
                {
                    throw new NotSupportedException(ex.Message, ex);
                }
            }

            var source = new WpfImaging.FormatConvertedBitmap(frame, Wpf.PixelFormats.Bgra32, null, 0);
            var result = new Bitmap(source.PixelWidth, source.PixelHeight, PixelFormat.Format32bppArgb);
            BitmapData data = result.LockBits(new Rectangle(Point.Empty, result.Size),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            source.CopyPixels(System.Windows.Int32Rect.Empty, data.Scan0, data.Stride * data.Height, data.Stride);
            result.UnlockBits(data);

            try
            {
                var metadata = frame.Metadata as WpfImaging.BitmapMetadata;
                object value = metadata == null ? null : metadata.GetQuery("System.Photo.Orientation");
                if (value != null) Rotate(result, Convert.ToInt32(value));
            }
            catch (Exception) { } // 회전 정보가 없거나 읽을 수 없는 형식
            return result;
        }

        // 휴대폰 사진은 회전 정보를 따로 저장하므로 그만큼 돌려서 바로 세운다
        static void ApplyExifRotation(Image image)
        {
            const int OrientationId = 0x0112;
            if (Array.IndexOf(image.PropertyIdList, OrientationId) < 0) return;
            byte[] value = image.GetPropertyItem(OrientationId).Value;
            if (value == null || value.Length < 2) return;
            Rotate(image, BitConverter.ToUInt16(value, 0));
        }

        static void Rotate(Image image, int orientation)
        {
            switch (orientation)
            {
                case 2: image.RotateFlip(RotateFlipType.RotateNoneFlipX); break;
                case 3: image.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
                case 4: image.RotateFlip(RotateFlipType.RotateNoneFlipY); break;
                case 5: image.RotateFlip(RotateFlipType.Rotate90FlipX); break;
                case 6: image.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
                case 7: image.RotateFlip(RotateFlipType.Rotate270FlipX); break;
                case 8: image.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
            }
        }

        // 적용했을 때의 창 모습을 미리 보여주고, 확인을 누르면 배경으로 저장
        void PreviewAndApply(Bitmap cover)
        {
            if (cover == null) return;

            Bitmap snapshot = RenderWithBackground(cover);
            using (var preview = new PreviewForm(snapshot))
            {
                if (preview.ShowDialog(this) != DialogResult.OK)
                {
                    cover.Dispose();
                    return;
                }
            }

            try
            {
                Directory.CreateDirectory(Storage.Dir);
                cover.Save(Storage.BackgroundFile, ImageFormat.Png);
            }
            catch (Exception ex)
            {
                MessageBox.Show("배경을 저장하지 못했습니다. (이번 실행에만 적용됩니다)\n" + ex.Message, "오류",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            SetBackground(cover);
        }

        // 배경을 잠깐 바꿔서 창 전체를 이미지로 그린 뒤 원래대로 되돌린다
        Bitmap RenderWithBackground(Image background)
        {
            var old = BackgroundImage;
            BackgroundImage = background;
            var bmp = new Bitmap(Width, Height);
            DrawToBitmap(bmp, new Rectangle(Point.Empty, Size));
            BackgroundImage = old;
            return bmp;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.V))
            {
                PasteBackground();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void ResetBackground()
        {
            SetBackground(null);
            try { File.Delete(Storage.BackgroundFile); } catch (IOException) { }
        }

        void LoadBackground()
        {
            if (!File.Exists(Storage.BackgroundFile)) return;
            try
            {
                // 파일이 잠기지 않도록 복사본을 사용
                using (var img = Image.FromFile(Storage.BackgroundFile))
                    SetBackground(new Bitmap(img));
            }
            catch (Exception) { }
        }

        void SetBackground(Image image)
        {
            var old = BackgroundImage;
            BackgroundImage = image;
            if (old != null) old.Dispose();
        }

        // 비율을 유지한 채 창을 가득 채우도록 가운데를 잘라낸다
        static Bitmap MakeCover(Image src, Size size)
        {
            float scale = Math.Max((float)size.Width / src.Width, (float)size.Height / src.Height);
            float w = size.Width / scale;
            float h = size.Height / scale;
            var srcRect = new RectangleF((src.Width - w) / 2, (src.Height - h) / 2, w, h);

            var result = new Bitmap(size.Width, size.Height);
            using (var g = Graphics.FromImage(result))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, new Rectangle(Point.Empty, size), srcRect, GraphicsUnit.Pixel);
            }
            return result;
        }
    }

    class PreviewForm : Form
    {
        public PreviewForm(Bitmap snapshot)
        {
            Text = "배경 미리보기";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Malgun Gothic", 9f);

            const int pad = 12;
            var picture = new PictureBox
            {
                Image = snapshot,
                SizeMode = PictureBoxSizeMode.AutoSize,
                Location = new Point(pad, pad),
                BorderStyle = BorderStyle.FixedSingle
            };

            var ok = new Button { Text = "확인", DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel };
            int buttonsTop = pad + snapshot.Height + 2 + pad;
            int right = pad + snapshot.Width + 2;
            cancel.SetBounds(right - 80, buttonsTop, 80, 30);
            ok.SetBounds(right - 168, buttonsTop, 80, 30);

            AcceptButton = ok;
            CancelButton = cancel;
            ClientSize = new Size(right + pad, buttonsTop + 30 + pad);
            Controls.AddRange(new Control[] { picture, ok, cancel });

            FormClosed += delegate { snapshot.Dispose(); };
        }
    }
}
