using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Board_Burner
{
    /// <summary>หน้าจอหลัก (สร้าง Control ด้วยโค้ด ไม่ใช้ Designer)</summary>
    public sealed class MainForm : Form
    {
        private static readonly Color ColIdle = Color.FromArgb(0, 94, 184);
        private static readonly Color ColWaiting = Color.FromArgb(214, 137, 16);
        private static readonly Color ColBusy = Color.FromArgb(112, 48, 160);
        private static readonly Color ColOk = Color.FromArgb(22, 140, 60);
        private static readonly Color ColError = Color.FromArgb(200, 30, 45);
        private static readonly Color ColLampOn = Color.FromArgb(30, 190, 70);
        private static readonly Color ColLampOff = Color.FromArgb(210, 40, 40);

        // ---------------- อุปกรณ์ ----------------
        private AppSettings settings;
        private AppSettings editing;
        private readonly PlcClient plc = new PlcClient();
        private readonly BoardRtuClient rtu = new BoardRtuClient();
        private readonly KeyenceScanner keyence = new KeyenceScanner();
        private readonly SnInbox inbox = new SnInbox();
        private readonly BoardOperations board;

        private bool wantPlc, wantBoard, wantKeyence;      // ผู้ใช้ต้องการให้ต่อไว้ (watchdog ต่อใหม่ให้)
        private bool connectingPlc, connectingKeyence;
        private string lastPlcError, lastBoardError, lastKeyenceError;

        private CancellationTokenSource autoCts;
        private Task autoTask;
        private bool manualBusy;

        private DateTime countDate = DateTime.Today;
        private int countOk, countError;

        // ---------------- Control ----------------
        private readonly Label lblStep = new Label();
        private readonly Label lampPlc = Lamp(), lampBoard = Lamp(), lampKeyence = Lamp();
        private readonly Label lblPlcInfo = new Label(), lblBoardInfo = new Label(), lblKeyenceInfo = new Label();
        private readonly Button btnPlc = new Button(), btnBoard = new Button(), btnKeyence = new Button(), btnConnectAll = new Button();
        private readonly Button btnAuto = new Button();
        private readonly Label lblLastSn = new Label(), lblLastResult = new Label(), lblCount = new Label();
        private readonly Button btnCheck = new Button(), btnReadSn = new Button(), btnClear = new Button(), btnWriteSn = new Button();
        private readonly TextBox txtSn = new TextBox();
        private readonly Label lblManual = new Label();
        private readonly ListBox lstLog = new ListBox();
        private readonly PropertyGrid grid = new PropertyGrid();
        private readonly Button btnSave = new Button(), btnRevert = new Button(), btnDefault = new Button();
        private readonly Label lblSettingsNote = new Label();
        private readonly System.Windows.Forms.Timer watchdog = new System.Windows.Forms.Timer { Interval = 3000 };
        private readonly System.Windows.Forms.Timer statusTimer = new System.Windows.Forms.Timer { Interval = 500 };

        public MainForm()
        {
            settings = AppSettings.Load();
            try { settings.Save(); } catch { } // ไม่มีไฟล์ / ค่าเสีย → เขียนไฟล์ใหม่ด้วยค่าที่ใช้อยู่
            board = new BoardOperations(rtu, () => settings);

            Text = "Board Burner — Clear & Burn SN";
            Font = new Font("Segoe UI", 10f);
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(1000, 700);
            Size = new Size(1150, 780);

            BuildUi();

            keyence.BarcodeReceived += OnBarcode;
            keyence.Disconnected += () => AddLog("Keyence หลุดการเชื่อมต่อ");

            watchdog.Tick += async (s, e) => await WatchdogAsync();
            statusTimer.Tick += (s, e) => UpdateStatus();
            Shown += async (s, e) => await OnStartupAsync();
            FormClosing += OnClosingForm;
        }

        // =====================================================================
        // UI
        // =====================================================================

        private void BuildUi()
        {
            var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(16, 6) };
            var tabRun = new TabPage("การทำงาน");
            var tabSettings = new TabPage("ตั้งค่า");
            tabs.TabPages.Add(tabRun);
            tabs.TabPages.Add(tabSettings);
            Controls.Add(tabs);

            // ---------- Tab การทำงาน ----------
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(8) };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 90));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 250));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            tabRun.Controls.Add(root);

            lblStep.Dock = DockStyle.Fill;
            lblStep.TextAlign = ContentAlignment.MiddleCenter;
            lblStep.Font = new Font("Segoe UI", 22f, FontStyle.Bold);
            lblStep.ForeColor = Color.White;
            lblStep.Margin = new Padding(0, 0, 0, 6);
            SetStep("หยุดอยู่ — กด Start Auto", StepKind.Idle);
            root.Controls.Add(lblStep, 0, 0);

            var middle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0) };
            middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27));
            middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
            root.Controls.Add(middle, 0, 1);

            middle.Controls.Add(BuildConnectionGroup(), 0, 0);
            middle.Controls.Add(BuildAutoGroup(), 1, 0);
            middle.Controls.Add(BuildManualGroup(), 2, 0);

            var logBox = new GroupBox { Text = "Log", Dock = DockStyle.Fill, Padding = new Padding(8) };
            lstLog.Dock = DockStyle.Fill;
            lstLog.Font = new Font("Segoe UI", 9.5f); // Consolas ไม่มีภาษาไทย ตัวอักษรเล็กผิดปกติ
            lstLog.HorizontalScrollbar = true;
            lstLog.IntegralHeight = false;
            logBox.Controls.Add(lstLog);
            root.Controls.Add(logBox, 0, 2);

            // ---------- Tab ตั้งค่า ----------
            var settingsRoot = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(8) };
            settingsRoot.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            settingsRoot.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            tabSettings.Controls.Add(settingsRoot);

            grid.Dock = DockStyle.Fill;
            grid.PropertySort = PropertySort.Categorized;
            grid.ToolbarVisible = false;
            grid.HelpVisible = true;
            settingsRoot.Controls.Add(grid, 0, 0);

            var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(0, 8, 0, 0) };
            StyleButton(btnSave, "💾 Save", ColOk, 140);
            StyleButton(btnRevert, "ยกเลิกที่แก้", Color.Gray, 130);
            StyleButton(btnDefault, "คืนค่า Default", Color.DimGray, 140);
            lblSettingsNote.AutoSize = true;
            lblSettingsNote.Margin = new Padding(16, 10, 0, 0);
            lblSettingsNote.ForeColor = Color.DimGray;
            bar.Controls.AddRange(new Control[] { btnSave, btnRevert, btnDefault, lblSettingsNote });
            settingsRoot.Controls.Add(bar, 0, 1);

            btnSave.Click += (s, e) => SaveSettings();
            btnRevert.Click += (s, e) => LoadEditing(settings);
            btnDefault.Click += (s, e) =>
            {
                if (Confirm("คืนค่าทั้งหมดเป็นค่า Default? (ยังไม่บันทึกจนกว่าจะกด Save)"))
                    LoadEditing(new AppSettings());
            };
            LoadEditing(settings);
        }

        private Control BuildConnectionGroup()
        {
            var g = new GroupBox { Text = "การเชื่อมต่อ", Dock = DockStyle.Fill, Padding = new Padding(8) };
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 4 };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 32));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
            for (int i = 0; i < 4; i++) t.RowStyles.Add(new RowStyle(SizeType.Percent, 25));

            AddConnRow(t, 0, lampPlc, "PLC", lblPlcInfo, btnPlc);
            AddConnRow(t, 1, lampBoard, "Board", lblBoardInfo, btnBoard);
            AddConnRow(t, 2, lampKeyence, "Keyence", lblKeyenceInfo, btnKeyence);

            StyleButton(btnConnectAll, "Connect ทั้งหมด", ColIdle, 160);
            btnConnectAll.Anchor = AnchorStyles.Left;
            t.Controls.Add(btnConnectAll, 1, 3);
            t.SetColumnSpan(btnConnectAll, 3);

            btnPlc.Click += async (s, e) => { if (plc.IsConnected) DisconnectPlc(); else await ConnectPlcAsync(true); };
            btnBoard.Click += async (s, e) => { if (rtu.IsOpen) DisconnectBoard(); else await ConnectBoardAsync(true); };
            btnKeyence.Click += async (s, e) => { if (keyence.IsConnected) DisconnectKeyence(); else await ConnectKeyenceAsync(true); };
            btnConnectAll.Click += async (s, e) => await ConnectAllAsync(true);

            g.Controls.Add(t);
            return g;
        }

        private static void AddConnRow(TableLayoutPanel t, int row, Label lamp, string name, Label info, Button btn)
        {
            lamp.Anchor = AnchorStyles.None;
            t.Controls.Add(lamp, 0, row);
            t.Controls.Add(new Label { Text = name, AutoSize = true, Anchor = AnchorStyles.Left, Font = new Font("Segoe UI", 10f, FontStyle.Bold) }, 1, row);
            info.AutoSize = false;
            info.Dock = DockStyle.Fill;
            info.TextAlign = ContentAlignment.MiddleLeft;
            info.ForeColor = Color.DimGray;
            info.AutoEllipsis = true;
            t.Controls.Add(info, 2, row);
            StyleButton(btn, "Connect", ColIdle, 104);
            btn.Anchor = AnchorStyles.Right;
            t.Controls.Add(btn, 3, row);
        }

        private Control BuildAutoGroup()
        {
            var g = new GroupBox { Text = "Auto", Dock = DockStyle.Fill, Padding = new Padding(8) };
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 34));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 33));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 33));

            StyleButton(btnAuto, "▶ Start Auto", ColOk, 0);
            btnAuto.Dock = DockStyle.Fill;
            btnAuto.Font = new Font("Segoe UI", 14f, FontStyle.Bold);
            btnAuto.Click += async (s, e) => { if (IsAutoRunning) await StopAutoAsync(true); else StartAuto(); };
            t.Controls.Add(btnAuto, 0, 0);

            foreach (var l in new[] { lblLastSn, lblLastResult, lblCount })
            {
                l.Dock = DockStyle.Fill;
                l.TextAlign = ContentAlignment.MiddleLeft;
                l.AutoEllipsis = true;
            }
            lblLastSn.Text = "SN ล่าสุด: -";
            lblLastSn.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            lblLastResult.Text = "ผลล่าสุด: -";
            UpdateCount();
            t.Controls.Add(lblLastSn, 0, 1);
            t.Controls.Add(lblLastResult, 0, 2);
            t.Controls.Add(lblCount, 0, 3);

            g.Controls.Add(t);
            return g;
        }

        private Control BuildManualGroup()
        {
            var g = new GroupBox { Text = "Manual (ใช้ได้ตอนหยุด Auto) — ไม่สั่ง PLC", Dock = DockStyle.Fill, Padding = new Padding(8) };
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 4 };
            for (int i = 0; i < 3; i++) t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            StyleButton(btnCheck, "Check Board", ColIdle, 0);
            StyleButton(btnReadSn, "Read SN", ColIdle, 0);
            StyleButton(btnClear, "Clear Board", ColError, 0);
            StyleButton(btnWriteSn, "Write SN", ColWaiting, 0);
            foreach (var b in new[] { btnCheck, btnReadSn, btnClear, btnWriteSn }) b.Dock = DockStyle.Fill;

            t.Controls.Add(btnCheck, 0, 0);
            t.Controls.Add(btnReadSn, 1, 0);
            t.Controls.Add(btnClear, 2, 0);

            t.Controls.Add(new Label { Text = "SN ที่จะเขียน:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
            txtSn.Dock = DockStyle.Fill;
            txtSn.Font = new Font("Consolas", 11f);
            t.Controls.Add(txtSn, 0, 2);
            t.SetColumnSpan(txtSn, 2);
            t.Controls.Add(btnWriteSn, 2, 2);

            lblManual.Dock = DockStyle.Fill;
            lblManual.ForeColor = Color.DimGray;
            lblManual.AutoEllipsis = true;
            t.Controls.Add(lblManual, 0, 3);
            t.SetColumnSpan(lblManual, 3);

            btnCheck.Click += async (s, e) => await ManualAsync("Check Board", async () =>
            {
                ushort v = await board.CheckConnectionAsync();
                return $"board ตอบปกติ (register {settings.CheckRegister} = {v})";
            });
            btnReadSn.Click += async (s, e) => await ManualAsync("Read SN", async () =>
            {
                string sn = await board.ReadSnAsync();
                return sn.Length == 0 ? "SN บน board: (ว่าง)" : $"SN บน board: \"{sn}\" ({sn.Length} ตัว)";
            });
            btnClear.Click += async (s, e) =>
            {
                if (!Confirm("ล้างข้อมูลบน board ทั้งหมด (17 คำสั่ง)?\nข้อมูลจะถูกลบจริง")) return;
                await ManualAsync("Clear Board", async () =>
                {
                    await board.ClearAsync(AddLog);
                    return $"ล้าง board เสร็จ ({BoardOperations.ClearBlocks.Length} คำสั่ง)";
                });
            };
            btnWriteSn.Click += async (s, e) =>
            {
                string sn = txtSn.Text;
                string err = BoardOperations.ValidateSn(sn, settings.SnMaxLength);
                if (err != null) { MessageBox.Show(err, "SN ไม่ถูกต้อง", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                if (!Confirm($"เขียน SN \"{sn}\" ({sn.Length} ตัว) ลง board?")) return;
                await ManualAsync("Write SN", async () =>
                {
                    await board.WriteSnAsync(sn);
                    if (!settings.VerifyAfterWrite) return $"เขียน SN \"{sn}\" แล้ว";
                    string back = await board.ReadSnAsync();
                    if (back != sn) throw new BoardException($"อ่านกลับได้ \"{back}\" ไม่ตรงกับ \"{sn}\"");
                    return $"เขียน SN \"{sn}\" แล้ว อ่านกลับตรงกัน";
                });
            };

            g.Controls.Add(t);
            return g;
        }

        private static Label Lamp() => new Label { Text = "●", AutoSize = true, Font = new Font("Segoe UI", 16f), ForeColor = ColLampOff };

        private static void StyleButton(Button b, string text, Color color, int width)
        {
            b.Text = text;
            b.BackColor = color;
            b.ForeColor = Color.White;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            b.Height = 36;
            if (width > 0) b.Width = width;
            b.Cursor = Cursors.Hand;
            b.Margin = new Padding(3);
        }

        // =====================================================================
        // Startup / Closing
        // =====================================================================

        private async Task OnStartupAsync()
        {
            AddLog($"เปิดโปรแกรม — ค่าตั้ง: {AppSettings.FilePath}");
            statusTimer.Start();
            watchdog.Start();

            if (settings.AutoConnectOnStartup)
                await ConnectAllAsync(false);

            if (settings.ResumeAutoOnStartup && settings.LastAutoRunning)
            {
                AddLog("เริ่ม Auto ต่อจากครั้งก่อน");
                StartAuto();
            }
            UpdateStatus();
        }

        private void OnClosingForm(object sender, FormClosingEventArgs e)
        {
            if (IsAutoRunning)
            {
                if (!Confirm("Auto กำลังทำงานอยู่ ปิดโปรแกรม?\n(ถ้าตั้ง \"เริ่ม Auto ต่อจากครั้งก่อน\" ไว้ เปิดใหม่จะเริ่ม Auto ให้เอง)"))
                {
                    e.Cancel = true;
                    return;
                }
                autoCts?.Cancel();
                try { autoTask?.Wait(3000); } catch { }
                // ไม่แก้ LastAutoRunning → เปิดใหม่ทำงานต่อได้
            }
            watchdog.Stop();
            statusTimer.Stop();
            keyence.Dispose();
            plc.Dispose();
            rtu.Dispose();
        }

        // =====================================================================
        // การเชื่อมต่อ
        // =====================================================================

        private async Task ConnectAllAsync(bool showError)
        {
            await Task.WhenAll(ConnectPlcAsync(showError), ConnectBoardAsync(showError), ConnectKeyenceAsync(showError));
        }

        private async Task ConnectPlcAsync(bool showError)
        {
            wantPlc = true;
            if (connectingPlc) return;
            connectingPlc = true;
            AppSettings s = settings;
            try
            {
                await plc.ConnectAsync(s.PlcIp, s.PlcPort, s.PlcSlaveId);
                lastPlcError = null;
                AddLog($"ต่อ PLC {plc.Endpoint} แล้ว");
            }
            catch (Exception ex)
            {
                ReportConnectError(ref lastPlcError, "PLC", ex.Message, showError);
            }
            finally
            {
                connectingPlc = false;
                UpdateStatus();
            }
        }

        private void DisconnectPlc()
        {
            wantPlc = false;
            plc.Disconnect();
            AddLog("ตัดการเชื่อมต่อ PLC");
            UpdateStatus();
        }

        private async Task ConnectBoardAsync(bool showError)
        {
            wantBoard = true;
            try
            {
                await Task.Run(() => board.EnsureOpen());
                lastBoardError = null;
                AddLog($"เปิด {settings.ComPort} ({settings.BaudRate} {settings.DataBits}{settings.Parity.ToString()[0]}{(settings.StopBits == System.IO.Ports.StopBits.Two ? 2 : 1)}) แล้ว");
                if (!IsAutoRunning)
                {
                    try
                    {
                        ushort v = await board.CheckConnectionAsync();
                        AddLog($"board ตอบปกติ (register {settings.CheckRegister} = {v})");
                    }
                    catch (Exception ex)
                    {
                        AddLog("เปิดพอร์ตได้ แต่ board ยังไม่ตอบ: " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                ReportConnectError(ref lastBoardError, "Board", ex.Message, showError);
            }
            UpdateStatus();
        }

        private void DisconnectBoard()
        {
            wantBoard = false;
            rtu.Close();
            AddLog($"ปิด {settings.ComPort}");
            UpdateStatus();
        }

        private async Task ConnectKeyenceAsync(bool showError)
        {
            wantKeyence = true;
            if (connectingKeyence) return;
            connectingKeyence = true;
            AppSettings s = settings;
            try
            {
                await keyence.ConnectAsync(s.KeyenceIp, s.KeyencePort);
                lastKeyenceError = null;
                AddLog($"ต่อ Keyence {s.KeyenceIp}:{s.KeyencePort} แล้ว");
            }
            catch (Exception ex)
            {
                ReportConnectError(ref lastKeyenceError, "Keyence", ex.Message, showError);
            }
            finally
            {
                connectingKeyence = false;
                UpdateStatus();
            }
        }

        private void DisconnectKeyence()
        {
            wantKeyence = false;
            keyence.Disconnect();
            AddLog("ตัดการเชื่อมต่อ Keyence");
            UpdateStatus();
        }

        // Log ข้อผิดพลาดเฉพาะตอนข้อความเปลี่ยน (watchdog ลองทุก 3 วินาที ไม่ให้ Log ท่วม)
        private void ReportConnectError(ref string last, string device, string message, bool showError)
        {
            if (message != last) AddLog($"ต่อ {device} ไม่ได้: {message}");
            last = message;
            if (showError) MessageBox.Show(message, $"ต่อ {device} ไม่ได้", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private async Task WatchdogAsync()
        {
            if (!settings.AutoConnectOnStartup && !IsAutoRunning) return;
            var tasks = new System.Collections.Generic.List<Task>();
            if (wantPlc && !plc.IsConnected && !connectingPlc) tasks.Add(ConnectPlcAsync(false));
            if (wantKeyence && !keyence.IsConnected && !connectingKeyence) tasks.Add(ConnectKeyenceAsync(false));
            if (wantBoard && !rtu.IsOpen && !manualBusy)
            {
                tasks.Add(Task.Run(() =>
                {
                    try { board.EnsureOpen(); lastBoardError = null; AddLog($"เปิด {settings.ComPort} ใหม่แล้ว"); }
                    catch (Exception ex) { if (ex.Message != lastBoardError) AddLog("เปิด COM ไม่ได้: " + ex.Message); lastBoardError = ex.Message; }
                }));
            }
            if (tasks.Count > 0) await Task.WhenAll(tasks);
        }

        private void OnBarcode(string text)
        {
            // เรียกจาก Thread ของ Keyence
            switch (inbox.Post(text))
            {
                case SnPostResult.Taken:
                    AddLog($"Keyence: {text}  → ใช้เป็น SN ของชิ้นนี้");
                    break;
                case SnPostResult.Stored:
                    AddLog(IsAutoRunning && settings.SnEarlyAcceptMs > 0
                        ? $"Keyence: {text}  (ยังไม่มี Trigger — เก็บไว้ ใช้ถ้า Trigger มาภายใน {settings.SnEarlyAcceptMs} ms)"
                        : $"Keyence: {text}  (ไม่ได้รอ SN อยู่ — ไม่ใช้)");
                    break;
                default:
                    AddLog($"Keyence: {text}  (ชิ้นนี้ได้ SN แล้ว / ซ้ำกับชิ้นก่อน — ไม่ใช้)");
                    break;
            }
            if (!IsAutoRunning) Ui(() => txtSn.Text = text);
        }

        // =====================================================================
        // Auto
        // =====================================================================

        private bool IsAutoRunning => autoTask != null && !autoTask.IsCompleted;

        private void StartAuto()
        {
            if (IsAutoRunning || manualBusy) return;
            string err = settings.Validate();
            if (err != null)
            {
                MessageBox.Show(err, "ค่าตั้งไม่ถูกต้อง", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            wantPlc = wantBoard = wantKeyence = true;
            var wf = new BurnWorkflow(plc, board, inbox, () => settings);
            wf.Log += AddLog;
            wf.StepChanged += (text, kind) => Ui(() => SetStep(text, kind));
            wf.CycleFinished += (sn, ok, reason) => Ui(() => OnCycleFinished(sn, ok, reason));

            autoCts = new CancellationTokenSource();
            CancellationToken ct = autoCts.Token;
            autoTask = Task.Run(() => wf.RunAsync(ct));
            autoTask.ContinueWith(t => Ui(() =>
            {
                if (t.IsFaulted) AddLog("Auto หยุดเพราะ Error: " + t.Exception?.GetBaseException().Message);
                SetStep("หยุดอยู่ — กด Start Auto", StepKind.Idle);
                UpdateStatus();
            }));

            SetLastAutoRunning(true);
            UpdateStatus();
        }

        private async Task StopAutoAsync(bool remember)
        {
            if (!IsAutoRunning) return;
            btnAuto.Enabled = false;
            autoCts?.Cancel();
            try { await autoTask; } catch { }
            if (remember) SetLastAutoRunning(false);
            UpdateStatus();
        }

        private void SetLastAutoRunning(bool running)
        {
            settings.LastAutoRunning = running;
            if (editing != null) editing.LastAutoRunning = running;
            try { settings.Save(); } catch (Exception ex) { AddLog("บันทึกค่าตั้งไม่ได้: " + ex.Message); }
        }

        private void OnCycleFinished(string sn, bool ok, string reason)
        {
            if (countDate != DateTime.Today) { countDate = DateTime.Today; countOk = countError = 0; }
            if (ok) countOk++; else countError++;
            lblLastSn.Text = "SN ล่าสุด: " + (string.IsNullOrEmpty(sn) ? "-" : sn);
            lblLastResult.Text = ok ? "ผลล่าสุด: OK" : "ผลล่าสุด: ERROR — " + reason;
            lblLastResult.ForeColor = ok ? ColOk : ColError;
            UpdateCount();
        }

        private void UpdateCount() => lblCount.Text = $"วันนี้  OK {countOk}   ERROR {countError}";

        // =====================================================================
        // Manual
        // =====================================================================

        private async Task ManualAsync(string name, Func<Task<string>> action)
        {
            if (IsAutoRunning || manualBusy) return;
            manualBusy = true;
            UpdateStatus();
            lblManual.ForeColor = Color.DimGray;
            lblManual.Text = name + " ...";
            try
            {
                string result = await Task.Run(async () =>
                {
                    board.EnsureOpen();
                    return await action();
                });
                AddLog($"[Manual] {name}: {result}");
                lblManual.ForeColor = ColOk;
                lblManual.Text = result;
            }
            catch (Exception ex)
            {
                AddLog($"[Manual] {name} ไม่สำเร็จ: {ex.Message}");
                lblManual.ForeColor = ColError;
                lblManual.Text = $"{name} ไม่สำเร็จ: {ex.Message}";
            }
            finally
            {
                manualBusy = false;
                UpdateStatus();
            }
        }

        // =====================================================================
        // ตั้งค่า
        // =====================================================================

        private void LoadEditing(AppSettings source)
        {
            editing = source.Clone();
            editing.LastAutoRunning = settings.LastAutoRunning;
            grid.SelectedObject = editing;
            grid.ExpandAllGridItems();
        }

        private void SaveSettings()
        {
            if (IsAutoRunning) return;
            string err = editing.Validate();
            if (err != null)
            {
                MessageBox.Show(err, "ค่าตั้งไม่ถูกต้อง", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            AppSettings old = settings;
            AppSettings next = editing.Clone();
            next.LastAutoRunning = old.LastAutoRunning;
            try
            {
                next.Save();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "บันทึกไม่ได้", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            settings = next;
            AddLog("บันทึกค่าตั้งแล้ว");

            // ค่าการเชื่อมต่อเปลี่ยน → ต่อใหม่ด้วยค่าใหม่
            if (old.PlcIp != next.PlcIp || old.PlcPort != next.PlcPort || old.PlcSlaveId != next.PlcSlaveId)
            {
                plc.Disconnect();
                if (wantPlc) _ = ConnectPlcAsync(false);
            }
            if (old.ComPort != next.ComPort || old.BaudRate != next.BaudRate || old.Parity != next.Parity
                || old.DataBits != next.DataBits || old.StopBits != next.StopBits)
            {
                rtu.Close();
                if (wantBoard) _ = ConnectBoardAsync(false);
            }
            if (old.KeyenceIp != next.KeyenceIp || old.KeyencePort != next.KeyencePort)
            {
                keyence.Disconnect();
                if (wantKeyence) _ = ConnectKeyenceAsync(false);
            }
            UpdateStatus();
            MessageBox.Show("บันทึกค่าตั้งแล้ว", "Save", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // =====================================================================
        // สถานะ / Log
        // =====================================================================

        private void UpdateStatus()
        {
            if (InvokeRequired) { Ui(UpdateStatus); return; }
            AppSettings s = settings;

            SetConn(lampPlc, lblPlcInfo, btnPlc, plc.IsConnected, connectingPlc,
                $"{s.PlcIp}:{s.PlcPort}  ({s.TriggerAddress} / {s.ResultAddress} / {s.BurnResultAddress} / {s.DoneAddress})");
            SetConn(lampBoard, lblBoardInfo, btnBoard, rtu.IsOpen, false,
                $"{s.ComPort}  {s.BaudRate} {s.DataBits}{s.Parity.ToString()[0]}{(s.StopBits == System.IO.Ports.StopBits.Two ? 2 : 1)}  slave {s.BoardSlaveId}");
            SetConn(lampKeyence, lblKeyenceInfo, btnKeyence, keyence.IsConnected, connectingKeyence,
                $"{s.KeyenceIp}:{s.KeyencePort}");

            bool running = IsAutoRunning;
            btnAuto.Enabled = !manualBusy && !(running && autoCts != null && autoCts.IsCancellationRequested);
            btnAuto.Text = running ? "■ Stop Auto" : "▶ Start Auto";
            btnAuto.BackColor = running ? ColError : ColOk;

            bool manualOk = !running && !manualBusy;
            foreach (var b in new[] { btnCheck, btnReadSn, btnClear, btnWriteSn }) b.Enabled = manualOk;
            txtSn.Enabled = manualOk;

            grid.Enabled = !running;
            btnSave.Enabled = btnRevert.Enabled = btnDefault.Enabled = !running;
            lblSettingsNote.Text = running
                ? "หยุด Auto ก่อนจึงจะแก้ค่าตั้งได้"
                : $"กด Save แล้วบันทึกลง {AppSettings.FilePath} ทันที";
        }

        private static void SetConn(Label lamp, Label info, Button btn, bool on, bool connecting, string detail)
        {
            lamp.ForeColor = on ? ColLampOn : (connecting ? ColWaiting : ColLampOff);
            info.Text = detail;
            btn.Text = on ? "Disconnect" : (connecting ? "..." : "Connect");
            btn.BackColor = on ? Color.Gray : ColIdle;
        }

        private void SetStep(string text, StepKind kind)
        {
            lblStep.Text = text;
            switch (kind)
            {
                case StepKind.Waiting: lblStep.BackColor = ColWaiting; break;
                case StepKind.Busy: lblStep.BackColor = ColBusy; break;
                case StepKind.Ok: lblStep.BackColor = ColOk; break;
                case StepKind.Error: lblStep.BackColor = ColError; break;
                default: lblStep.BackColor = ColIdle; break;
            }
        }

        private void AddLog(string message)
        {
            string line = $"{DateTime.Now:HH:mm:ss.fff}  {message}";
            RunLog.AppendEvent(settings.LogFolder, $"{DateTime.Now:yyyy-MM-dd} {line}");
            Ui(() =>
            {
                lstLog.Items.Add(line);
                while (lstLog.Items.Count > 1000) lstLog.Items.RemoveAt(0);
                lstLog.TopIndex = Math.Max(0, lstLog.Items.Count - 1);
            });
        }

        private void Ui(Action action)
        {
            if (IsDisposed || Disposing) return;
            if (!InvokeRequired) { action(); return; }
            try { BeginInvoke(action); } catch { /* ฟอร์มกำลังปิด */ }
        }

        private static bool Confirm(string message) =>
            MessageBox.Show(message, "ยืนยัน", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
    }
}
