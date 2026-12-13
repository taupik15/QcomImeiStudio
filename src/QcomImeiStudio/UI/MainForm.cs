using QcomImeiStudio.Core;
using QcomImeiStudio.Drivers.Qualcomm;
using QcomImeiStudio.Services;

namespace QcomImeiStudio.UI;

public sealed class MainForm : Form
{
    private readonly QcdmClient _client = new();
    private readonly EdlSaharaFirehoseClient _edlClient = new();
    private CancellationTokenSource? _opCts;

    private byte[]? _lastSim1Nv550;
    private byte[]? _lastSim2Nv550;
    private string _lastModemVersion = "";
    private bool _readVerified;

    private List<GptPartition> _edlPartitions = new();
    private readonly Dictionary<string, string> _verifiedEdlBackups = new(StringComparer.OrdinalIgnoreCase);

    // Top DIAG Connection Bar
    private readonly ComboBox _cmbPorts = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360 };
    private readonly Button _btnScan = new() { Text = "Scan & Probe DIAG", Width = 140 };
    private readonly Button _btnConnect = new() { Text = "Connect", Width = 90 };
    private readonly Button _btnDisconnect = new() { Text = "Disconnect", Width = 95, Enabled = false };
    private readonly Label _lblStatus = new() { Text = "Status DIAG: Terputus", AutoSize = true, ForeColor = Color.DarkRed, Font = new Font("Segoe UI", 9, FontStyle.Bold) };

    // Tab 1: Direct DIAG + FTM + EDL Trigger
    private readonly TextBox _txtModemInfo = new() { ReadOnly = true, Width = 670 };
    private readonly Button _btnReadAll = new() { Text = "1. Read Modem & IMEI", Width = 185, Height = 32, Enabled = false };
    private readonly Button _btnFtmMode = new() { Text = "FTM Mode (0x29 0x03)", Width = 155, Height = 32, Enabled = false };
    private readonly Button _btnOnlineMode = new() { Text = "Online Mode (0x04)", Width = 145, Height = 32, Enabled = false };
    private readonly Button _btnOfflineMode = new() { Text = "Offline Mode (0x01)", Width = 145, Height = 32, Enabled = false };

    private readonly TextBox _txtCurImei1 = new() { ReadOnly = true, Width = 175 };
    private readonly TextBox _txtNewImei1 = new() { Width = 175, MaxLength = 15 };
    private readonly Button _btnLuhn1 = new() { Text = "Auto-15", Width = 75 };
    private readonly Button _btnWrite1 = new() { Text = "Write SIM 1", Width = 115, Enabled = false };

    private readonly TextBox _txtCurImei2 = new() { ReadOnly = true, Width = 175 };
    private readonly TextBox _txtNewImei2 = new() { Width = 175, MaxLength = 15 };
    private readonly Button _btnLuhn2 = new() { Text = "Auto-15", Width = 75 };
    private readonly CheckBox _chkSim2 = new() { Text = "Aktifkan Write SIM 2 (0x4B 0x30 sub=1)", AutoSize = true, Enabled = false };
    private readonly Button _btnWrite2 = new() { Text = "Write SIM 2", Width = 115, Enabled = false };

    private readonly Button _btnEfsSync = new() { Text = "EFS2 Sync Manual", Width = 140, Height = 32, Enabled = false };
    private readonly Button _btnReboot = new() { Text = "Safe Reboot HP", Width = 130, Height = 32, Enabled = false };
    private readonly Button _btnRebootEdlDiag = new() { Text = "Reboot ke EDL 9008 (DIAG)", Width = 185, Height = 32, Enabled = false };
    private readonly Button _btnRebootEdlAdb = new() { Text = "Fallback: ADB Reboot EDL", Width = 175, Height = 32 };

    // Tab 2: Backup & Restore (.XQCN + EFS2 Tree)
    private readonly ComboBox _cmbBackupMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    private readonly Button _btnBackupXqcn = new() { Text = "Backup NV ke .XQCN", Width = 165, Height = 32, Enabled = false };
    private readonly Button _btnRestoreXqcn = new() { Text = "Restore NV dari .XQCN", Width = 170, Height = 32, Enabled = false };
    private readonly Button _btnBackupEfs2 = new() { Text = "Backup EFS2 Tree (.ZIP)", Width = 175, Height = 32, Enabled = false };
    private readonly Button _btnRestoreEfs2 = new() { Text = "Restore EFS2 Tree (.ZIP)", Width = 175, Height = 32, Enabled = false };
    private readonly Button _btnCancelOp = new() { Text = "Stop", Width = 75, Height = 32, Enabled = false };
    private readonly ProgressBar _progressBar = new() { Width = 680, Height = 20 };
    private readonly Label _lblProgress = new() { Text = "Siap.", AutoSize = true };

    // Tab 3: Auto Patcher
    private readonly TextBox _txtPatchFile = new() { Width = 520, ReadOnly = true };
    private readonly Button _btnBrowsePatch = new() { Text = "Pilih .QCN / .XQCN", Width = 145 };
    private readonly TextBox _txtPatchOld1 = new() { Width = 180, MaxLength = 15 };
    private readonly TextBox _txtPatchNew1 = new() { Width = 180, MaxLength = 15 };
    private readonly Button _btnPatchLuhn1 = new() { Text = "Auto-15", Width = 75 };
    private readonly TextBox _txtPatchOld2 = new() { Width = 180, MaxLength = 15 };
    private readonly TextBox _txtPatchNew2 = new() { Width = 180, MaxLength = 15 };
    private readonly Button _btnPatchLuhn2 = new() { Text = "Auto-15", Width = 75 };
    private readonly Button _btnPatchNow = new() { Text = "Patch File Sekarang", Width = 180, Height = 34 };

    // Tab 4: EDL 9008 (Sahara + Firehose)
    private readonly ComboBox _cmbEdlPorts = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340 };
    private readonly Button _btnScanEdl = new() { Text = "Scan Port 9008", Width = 120 };
    private readonly Button _btnEdlDisconnect = new() { Text = "Tutup Port EDL", Width = 115, Enabled = false };
    private readonly TextBox _txtFirehosePath = new() { Width = 470, ReadOnly = true };
    private readonly Button _btnBrowseFirehose = new() { Text = "Pilih Programmer (.mbn)", Width = 175 };
    private readonly Button _btnEdlInitGpt = new() { Text = "1. Init Sahara + Baca GPT", Width = 175, Height = 30 };
    private readonly Button _btnEdlBackupEfs = new() { Text = "2. Backup EFS Wajib (modemst/fsg)", Width = 225, Height = 30, Enabled = false };
    private readonly Button _btnEdlEraseEfs = new() { Text = "3. Erase EFS (Terkunci)", Width = 175, Height = 30, Enabled = false };
    private readonly Button _btnEdlReboot = new() { Text = "Reboot Normal", Width = 115, Height = 30, Enabled = false };
    private readonly Button _btnEdlBackupSel = new() { Text = "Backup Partisi Terpilih", Width = 155, Height = 28, Enabled = false };
    private readonly Button _btnEdlRestoreSel = new() { Text = "Restore Partisi Terpilih", Width = 160, Height = 28, Enabled = false };
    private readonly Button _btnEdlCancel = new() { Text = "Stop EDL", Width = 80, Height = 28, Enabled = false };
    private readonly ListView _lvPartitions = new()
    {
        View = View.Details,
        FullRowSelect = true,
        GridLines = true,
        Width = 760,
        Height = 135
    };
    private readonly Label _lblEdlStatus = new() { Text = "EDL: Belum terhubung.", AutoSize = true, ForeColor = Color.DimGray };

    // Bottom Console Log
    private readonly CheckBox _chkHexLog = new() { Text = "Log Raw TX/RX Hex", Checked = true, AutoSize = true };
    private readonly Button _btnCopyLog = new() { Text = "Copy Log", Width = 85 };
    private readonly Button _btnExportLog = new() { Text = "Export .log", Width = 90 };
    private readonly Button _btnClearLog = new() { Text = "Clear", Width = 70 };
    private readonly TextBox _txtLog = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill,
        BackColor = Color.FromArgb(24, 24, 24),
        ForeColor = Color.FromArgb(144, 238, 144),
        Font = new Font("Consolas", 9.5f)
    };

    public MainForm()
    {
        Text = "QcomImeiStudio v1.5 - Qualcomm DIAG, FTM, EFS2 & EDL 9008 Toolkit";
        Size = new Size(880, 760);
        MinimumSize = new Size(840, 700);
        StartPosition = FormStartPosition.CenterScreen;

        _client.OnLog = AppendLog;
        _edlClient.OnLog = AppendLog;

        BuildLayout();
        WireEvents();

        AppendLog("QcomImeiStudio v1.5 siap (DIAG + FTM Mode + Full EFS2 + EDL 9008 Native).");
        AppendLog("Urutan aman: 1) Connect DIAG -> 2) Backup XQCN & EFS2 (.zip) -> 3) Coba FTM Mode -> 4) Jika masih NV_READONLY_S, lanjut Tab EDL 9008.");
    }

    private void BuildLayout()
    {
        var topPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 64,
            Padding = new Padding(10, 8, 10, 4),
            WrapContents = true
        };
        topPanel.Controls.AddRange(new Control[] { _cmbPorts, _btnScan, _btnConnect, _btnDisconnect, _lblStatus });

        var tabs = new TabControl { Dock = DockStyle.Top, Height = 340 };
        tabs.TabPages.Add(BuildTabDirectDiag());
        tabs.TabPages.Add(BuildTabXqcnAndEfs2());
        tabs.TabPages.Add(BuildTabPatcher());
        tabs.TabPages.Add(BuildTabEdl());

        var logToolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(10, 4, 10, 2) };
        logToolbar.Controls.AddRange(new Control[] { _chkHexLog, _btnCopyLog, _btnExportLog, _btnClearLog });

        var logContainer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 10, 10) };
        logContainer.Controls.Add(_txtLog);

        Controls.Add(logContainer);
        Controls.Add(logToolbar);
        Controls.Add(tabs);
        Controls.Add(topPanel);
    }

    private TabPage BuildTabDirectDiag()
    {
        var tab = new TabPage("Direct DIAG & FTM");
        var p = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };

        int y = 10;
        _btnReadAll.Location = new Point(12, y);
        _btnFtmMode.Location = new Point(208, y);
        _btnOnlineMode.Location = new Point(372, y);
        _btnOfflineMode.Location = new Point(526, y);
        p.Controls.AddRange(new Control[] { _btnReadAll, _btnFtmMode, _btnOnlineMode, _btnOfflineMode });

        y += 42;
        p.Controls.Add(new Label { Text = "Modem:", Location = new Point(12, y + 3), Width = 65 });
        _txtModemInfo.Location = new Point(80, y);
        p.Controls.Add(_txtModemInfo);

        y += 38;
        p.Controls.Add(new Label { Text = "SIM 1 Cur:", Location = new Point(12, y + 3), Width = 68 });
        _txtCurImei1.Location = new Point(80, y);
        p.Controls.Add(_txtCurImei1);
        p.Controls.Add(new Label { Text = "New:", Location = new Point(265, y + 3), Width = 38 });
        _txtNewImei1.Location = new Point(305, y);
        p.Controls.Add(_txtNewImei1);
        _btnLuhn1.Location = new Point(490, y - 1);
        p.Controls.Add(_btnLuhn1);
        _btnWrite1.Location = new Point(575, y - 1);
        p.Controls.Add(_btnWrite1);

        y += 36;
        p.Controls.Add(new Label { Text = "SIM 2 Cur:", Location = new Point(12, y + 3), Width = 68 });
        _txtCurImei2.Location = new Point(80, y);
        p.Controls.Add(_txtCurImei2);
        p.Controls.Add(new Label { Text = "New:", Location = new Point(265, y + 3), Width = 38 });
        _txtNewImei2.Location = new Point(305, y);
        p.Controls.Add(_txtNewImei2);
        _btnLuhn2.Location = new Point(490, y - 1);
        p.Controls.Add(_btnLuhn2);
        _btnWrite2.Location = new Point(575, y - 1);
        p.Controls.Add(_btnWrite2);

        y += 32;
        _chkSim2.Location = new Point(80, y);
        p.Controls.Add(_chkSim2);

        y += 34;
        _btnEfsSync.Location = new Point(12, y);
        _btnReboot.Location = new Point(160, y);
        _btnRebootEdlDiag.Location = new Point(300, y);
        _btnRebootEdlAdb.Location = new Point(495, y);
        p.Controls.AddRange(new Control[] { _btnEfsSync, _btnReboot, _btnRebootEdlDiag, _btnRebootEdlAdb });

        y += 42;
        p.Controls.Add(new Label
        {
            Text = "Tip FTM: Jika Write ditolak NV_READONLY_S, coba klik 'FTM Mode (0x29 0x03)' lalu ulangi Write. Jika selesai kembalikan ke 'Online Mode' + Reboot.",
            Location = new Point(12, y),
            AutoSize = true,
            ForeColor = Color.DimGray
        });

        tab.Controls.Add(p);
        return tab;
    }

    private TabPage BuildTabXqcnAndEfs2()
    {
        var tab = new TabPage("Backup & Restore (.XQCN + EFS2)");
        var p = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };

        _cmbBackupMode.Items.Add("Quick Backup XQCN (NV Kritis 0-600 + Kalibrasi Dasar)");
        _cmbBackupMode.Items.Add("Full Backup XQCN (Scan NV 0-7000, Lebih Lengkap)");
        _cmbBackupMode.SelectedIndex = 0;

        p.Controls.Add(new Label { Text = "Mode XQCN:", Location = new Point(12, 16), Width = 85 });
        _cmbBackupMode.Location = new Point(100, 12);
        p.Controls.Add(_cmbBackupMode);

        _btnBackupXqcn.Location = new Point(12, 50);
        _btnRestoreXqcn.Location = new Point(188, 50);
        _btnCancelOp.Location = new Point(370, 50);
        p.Controls.AddRange(new Control[] { _btnBackupXqcn, _btnRestoreXqcn, _btnCancelOp });

        p.Controls.Add(new Label
        {
            Text = "Full EFS2 Tree Backup (/nv/item_files — kalibrasi RF/4G & item files modem):",
            Location = new Point(12, 98),
            AutoSize = true,
            Font = new Font("Segoe UI", 9, FontStyle.Bold)
        });
        _btnBackupEfs2.Location = new Point(12, 122);
        _btnRestoreEfs2.Location = new Point(198, 122);
        p.Controls.AddRange(new Control[] { _btnBackupEfs2, _btnRestoreEfs2 });

        _progressBar.Location = new Point(12, 174);
        _lblProgress.Location = new Point(12, 204);
        p.Controls.AddRange(new Control[] { _progressBar, _lblProgress });

        p.Controls.Add(new Label
        {
            Text = "Wajib: Simpan Full Backup .XQCN dan Backup EFS2 Tree (.ZIP) sebelum menghapus partisi EFS lewat EDL 9008.",
            Location = new Point(12, 238),
            AutoSize = true,
            ForeColor = Color.DarkRed
        });

        tab.Controls.Add(p);
        return tab;
    }

    private TabPage BuildTabPatcher()
    {
        var tab = new TabPage("Auto Patcher (.QCN / .XQCN)");
        var p = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };

        p.Controls.Add(new Label { Text = "File QCN/XQCN:", Location = new Point(12, 16), Width = 100 });
        _txtPatchFile.Location = new Point(115, 13);
        _btnBrowsePatch.Location = new Point(645, 11);
        p.Controls.AddRange(new Control[] { _txtPatchFile, _btnBrowsePatch });

        p.Controls.Add(new Label { Text = "Old IMEI 1:", Location = new Point(12, 56), Width = 80 });
        _txtPatchOld1.Location = new Point(95, 53);
        p.Controls.Add(new Label { Text = "New IMEI 1:", Location = new Point(290, 56), Width = 80 });
        _txtPatchNew1.Location = new Point(375, 53);
        _btnPatchLuhn1.Location = new Point(565, 52);
        p.Controls.AddRange(new Control[] { _txtPatchOld1, _txtPatchNew1, _btnPatchLuhn1 });

        p.Controls.Add(new Label { Text = "Old IMEI 2:", Location = new Point(12, 94), Width = 80 });
        _txtPatchOld2.Location = new Point(95, 91);
        p.Controls.Add(new Label { Text = "New IMEI 2:", Location = new Point(290, 94), Width = 80 });
        _txtPatchNew2.Location = new Point(375, 91);
        _btnPatchLuhn2.Location = new Point(565, 90);
        p.Controls.AddRange(new Control[] { _txtPatchOld2, _txtPatchNew2, _btnPatchLuhn2 });

        _btnPatchNow.Location = new Point(95, 138);
        p.Controls.Add(_btnPatchNow);

        p.Controls.Add(new Label
        {
            Text = "Pengganti Hex Editor manual: file asli TIDAK ditimpa, hasil disimpan sebagai *_patched.qcn / *_patched.xqcn.",
            Location = new Point(12, 190),
            AutoSize = true,
            ForeColor = Color.DimGray
        });

        tab.Controls.Add(p);
        return tab;
    }

    private TabPage BuildTabEdl()
    {
        var tab = new TabPage("EDL 9008 (Sahara + Firehose)");
        var p = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };

        int y = 8;
        p.Controls.Add(new Label { Text = "Port 9008:", Location = new Point(10, y + 4), Width = 72 });
        _cmbEdlPorts.Location = new Point(85, y);
        _btnScanEdl.Location = new Point(435, y - 1);
        _btnEdlDisconnect.Location = new Point(565, y - 1);
        p.Controls.AddRange(new Control[] { _cmbEdlPorts, _btnScanEdl, _btnEdlDisconnect });

        y += 32;
        p.Controls.Add(new Label { Text = "Firehose:", Location = new Point(10, y + 4), Width = 72 });
        _txtFirehosePath.Location = new Point(85, y);
        _btnBrowseFirehose.Location = new Point(565, y - 1);
        p.Controls.AddRange(new Control[] { _txtFirehosePath, _btnBrowseFirehose });

        y += 34;
        _btnEdlInitGpt.Location = new Point(10, y);
        _btnEdlBackupEfs.Location = new Point(193, y);
        _btnEdlEraseEfs.Location = new Point(426, y);
        _btnEdlReboot.Location = new Point(609, y);
        p.Controls.AddRange(new Control[] { _btnEdlInitGpt, _btnEdlBackupEfs, _btnEdlEraseEfs, _btnEdlReboot });

        y += 36;
        _lvPartitions.Location = new Point(10, y);
        _lvPartitions.Columns.Add("Partisi", 145);
        _lvPartitions.Columns.Add("Start LBA", 110);
        _lvPartitions.Columns.Add("Sektor", 95);
        _lvPartitions.Columns.Add("Ukuran (KB)", 100);
        _lvPartitions.Columns.Add("Tag", 90);
        _lvPartitions.Columns.Add("Status Backup", 200);
        p.Controls.Add(_lvPartitions);

        y += 142;
        _btnEdlBackupSel.Location = new Point(10, y);
        _btnEdlRestoreSel.Location = new Point(173, y);
        _btnEdlCancel.Location = new Point(342, y);
        _lblEdlStatus.Location = new Point(432, y + 6);
        p.Controls.AddRange(new Control[] { _btnEdlBackupSel, _btnEdlRestoreSel, _btnEdlCancel, _lblEdlStatus });

        tab.Controls.Add(p);
        return tab;
    }

    private void WireEvents()
    {
        // DIAG Connection
        _btnScan.Click += async (_, _) => await ScanPortsAsync();
        _btnConnect.Click += (_, _) => ConnectSelectedPort();
        _btnDisconnect.Click += (_, _) => DisconnectPort();

        // Tab 1: Direct DIAG + FTM + Reboot EDL
        _btnReadAll.Click += async (_, _) => await ReadDeviceAndImeiAsync();
        _btnFtmMode.Click += async (_, _) => await SetModemModeClickedAsync(ModemControlMode.Ftm);
        _btnOnlineMode.Click += async (_, _) => await SetModemModeClickedAsync(ModemControlMode.Online);
        _btnOfflineMode.Click += async (_, _) => await SetModemModeClickedAsync(ModemControlMode.OfflineDigital);

        _btnLuhn1.Click += (_, _) => AutoCompleteLuhn(_txtNewImei1);
        _btnLuhn2.Click += (_, _) => AutoCompleteLuhn(_txtNewImei2);
        _btnPatchLuhn1.Click += (_, _) => AutoCompleteLuhn(_txtPatchNew1);
        _btnPatchLuhn2.Click += (_, _) => AutoCompleteLuhn(_txtPatchNew2);

        _chkSim2.CheckedChanged += (_, _) => UpdateUiState();
        _btnWrite1.Click += async (_, _) => await WriteImeiAsync(isSim2: false);
        _btnWrite2.Click += async (_, _) => await WriteImeiAsync(isSim2: true);
        _btnEfsSync.Click += async (_, _) => await RunGuardedAsync(async () => { await _client.Efs2SyncAsync(); });
        _btnReboot.Click += async (_, _) => await SafeRebootClickedAsync();
        _btnRebootEdlDiag.Click += async (_, _) => await RebootToEdlDiagClickedAsync();
        _btnRebootEdlAdb.Click += async (_, _) => await RebootToEdlAdbClickedAsync();

        // Tab 2: XQCN + EFS2
        _btnBackupXqcn.Click += async (_, _) => await BackupXqcnClickedAsync();
        _btnRestoreXqcn.Click += async (_, _) => await RestoreXqcnClickedAsync();
        _btnBackupEfs2.Click += async (_, _) => await BackupEfs2ClickedAsync();
        _btnRestoreEfs2.Click += async (_, _) => await RestoreEfs2ClickedAsync();
        _btnCancelOp.Click += (_, _) => _opCts?.Cancel();

        // Tab 3: Patcher
        _btnBrowsePatch.Click += (_, _) => BrowsePatchFile();
        _btnPatchNow.Click += (_, _) => RunPatcher();

        // Tab 4: EDL 9008
        _btnScanEdl.Click += async (_, _) => await ScanEdlPortsAsync();
        _btnEdlDisconnect.Click += (_, _) => DisconnectEdl();
        _btnBrowseFirehose.Click += (_, _) => BrowseFirehoseFile();
        _btnEdlInitGpt.Click += async (_, _) => await EdlInitAndReadGptAsync();
        _btnEdlBackupEfs.Click += async (_, _) => await EdlBackupMandatoryEfsAsync();
        _btnEdlEraseEfs.Click += async (_, _) => await EdlEraseEfsAsync();
        _btnEdlBackupSel.Click += async (_, _) => await EdlBackupSelectedPartitionAsync();
        _btnEdlRestoreSel.Click += async (_, _) => await EdlRestoreSelectedPartitionAsync();
        _btnEdlReboot.Click += async (_, _) => await EdlRebootClickedAsync();
        _btnEdlCancel.Click += (_, _) => _opCts?.Cancel();

        // Console
        _chkHexLog.CheckedChanged += (_, _) => _client.VerboseHexLogging = _chkHexLog.Checked;
        _btnCopyLog.Click += (_, _) => { if (_txtLog.TextLength > 0) Clipboard.SetText(_txtLog.Text); };
        _btnClearLog.Click += (_, _) => _txtLog.Clear();
        _btnExportLog.Click += (_, _) => ExportLog();

        FormClosing += (_, _) =>
        {
            _opCts?.Cancel();
            _client.Dispose();
            _edlClient.Dispose();
        };
    }

    // ===================== TAB 1: DIAG & FTM =====================

    private async Task ScanPortsAsync()
    {
        _btnScan.Enabled = false;
        _cmbPorts.Items.Clear();
        AppendLog("=== Memindai Port COM & Probe Qualcomm DIAG ===");

        try
        {
            var ports = await Task.Run(() => QcdmClient.ScanAndProbePorts(AppendLog));
            foreach (var p in ports) _cmbPorts.Items.Add(p);

            if (_cmbPorts.Items.Count > 0)
            {
                _cmbPorts.SelectedIndex = 0;
                AppendLog($"Ditemukan {ports.Count} port DIAG/COM. Port teratas dipilih otomatis.");
            }
            else
            {
                AppendLog("Tidak ada port DIAG terdeteksi. Jika HP di mode EDL 9008, pindah ke Tab 'EDL 9008'.");
            }
        }
        finally
        {
            _btnScan.Enabled = true;
        }
    }

    private void ConnectSelectedPort()
    {
        if (_cmbPorts.SelectedItem is not PortCandidate candidate)
        {
            MessageBox.Show("Scan dan pilih port COM dulu.", "Info", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            _client.Connect(candidate.PortName);
            _readVerified = false;
            _lastSim1Nv550 = null;
            _lastSim2Nv550 = null;
            _lblStatus.Text = $"Status DIAG: Terhubung ({candidate.PortName})";
            _lblStatus.ForeColor = Color.DarkGreen;
            UpdateUiState();
        }
        catch (Exception ex)
        {
            AppendLog($"[ERR] Gagal buka port: {ex.Message}");
            MessageBox.Show(ex.Message, "Gagal Connect", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void DisconnectPort()
    {
        _client.Disconnect();
        _readVerified = false;
        _lblStatus.Text = "Status DIAG: Terputus";
        _lblStatus.ForeColor = Color.DarkRed;
        UpdateUiState();
    }

    private async Task ReadDeviceAndImeiAsync()
    {
        await RunGuardedAsync(async () =>
        {
            AppendLog("=== Membaca Informasi Modem & IMEI ===");
            await Task.Run(() =>
            {
                _lastModemVersion = _client.ReadModemVersion();
                AppendLog($"[INFO] {_lastModemVersion}");

                _client.UnlockSpc("000000");

                var nv1 = _client.ReadNvItem(550);
                AppendLog($"[SIM 1] NV 550 Status: {nv1.StatusName}");
                string imei1Text = "(Tidak terbaca)";
                if (nv1.TransportOk && nv1.NvStatus == 0)
                {
                    _lastSim1Nv550 = nv1.Data;
                    imei1Text = ImeiHelper.DecodeNv550(nv1.Data) ?? "(Kosong / Format Non-Standar)";
                    AppendLog($"[SIM 1] IMEI: {imei1Text}");
                }

                var nv2 = _client.ReadNvItemIndexed(550, 1);
                AppendLog($"[SIM 2] NV 550 (0x4B 0x30 sub=1) Status: {nv2.StatusName}");
                string imei2Text = "(Tidak didukung / Kosong)";
                if (nv2.TransportOk && nv2.NvStatus == 0)
                {
                    _lastSim2Nv550 = nv2.Data;
                    imei2Text = ImeiHelper.DecodeNv550(nv2.Data) ?? "(Kosong / Format Non-Standar)";
                    AppendLog($"[SIM 2] IMEI: {imei2Text}");
                }

                _readVerified = nv1.TransportOk;

                Invoke(() =>
                {
                    _txtModemInfo.Text = _lastModemVersion;
                    _txtCurImei1.Text = imei1Text;
                    _txtCurImei2.Text = imei2Text;
                    UpdateUiState();
                });
            });
        });
    }

    private async Task SetModemModeClickedAsync(ModemControlMode mode)
    {
        await RunGuardedAsync(async () =>
        {
            bool ok = await Task.Run(() =>
            {
                _client.UnlockSpc("000000");
                return _client.SetModemMode(mode);
            });
            if (ok && mode == ModemControlMode.Ftm)
                AppendLog("[TIP] Modem masuk FTM Mode. Sekarang coba ulangi Write SIM 1 untuk mengecek apakah kunci NV_READONLY_S terbuka.");
        });
    }

    private async Task WriteImeiAsync(bool isSim2)
    {
        string targetImei = (isSim2 ? _txtNewImei2.Text : _txtNewImei1.Text).Trim();
        if (!ImeiHelper.IsValidImei(targetImei))
        {
            MessageBox.Show("IMEI harus 15 digit angka dan lolos cek Luhn.\nKetik 14 digit lalu klik 'Auto-15' untuk menghitung digit terakhir.",
                "IMEI Tidak Valid", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string slotLabel = isSim2 ? "SIM 2 (0x4B 0x30 sub=1)" : "SIM 1 (NV 550)";
        var confirm = MessageBox.Show(
            $"Tulis IMEI ke {slotLabel}?\n\nIMEI: {targetImei}\n\nAplikasi akan membuat backup otomatis ke folder backups/ terlebih dahulu.",
            "Konfirmasi Write IMEI",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes) return;

        await RunGuardedAsync(async () =>
        {
            string backupPath = XqcnService.SaveMandatoryPreWriteBackup(
                _client.ConnectedPortName ?? "UNKNOWN",
                _lastModemVersion,
                _lastSim1Nv550,
                _lastSim2Nv550);
            AppendLog($"[BACKUP OK] Pre-write snapshot tersimpan: {backupPath}");

            byte[] encoded = ImeiHelper.EncodeNv550(targetImei);
            AppendLog($"[WRITE] Encoded BCD 9-byte: {ImeiHelper.ToHex(encoded)}");

            NvResult res = await Task.Run(() =>
            {
                _client.UnlockSpc("000000");
                return isSim2
                    ? _client.WriteNvItemIndexed(550, 1, encoded)
                    : _client.WriteNvItem(550, encoded);
            });

            AppendLog($"[WRITE] Status {slotLabel}: {res.StatusName}");
            if (!res.TransportOk || res.NvStatus != 0)
            {
                string extra = res.NvStatus == 7
                    ? "\n\nSaran: Coba klik 'FTM Mode (0x29 0x03)' lalu ulangi Write. Jika tetap NV_READONLY_S, berarti NV bersifat write-once dan butuh jalur EDL 9008."
                    : "";
                MessageBox.Show($"Write ditolak oleh modem: {res.StatusName}{extra}",
                    "Write Gagal", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            var verify = await Task.Run(() => isSim2
                ? _client.ReadNvItemIndexed(550, 1)
                : _client.ReadNvItem(550));
            string readBack = verify.TransportOk ? (ImeiHelper.DecodeNv550(verify.Data) ?? "N/A") : "N/A";
            AppendLog($"[VERIFY] Read-back {slotLabel}: {readBack}");

            await _client.Efs2SyncAsync();
            AppendLog("[DONE] Selesai! Klik 'Online Mode' (jika tadi FTM) lalu 'Safe Reboot HP'.");
        });
    }

    private async Task SafeRebootClickedAsync()
    {
        var confirm = MessageBox.Show("Jalankan EFS2 Sync lalu reboot HP sekarang?", "Safe Reboot",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (confirm != DialogResult.Yes) return;

        await RunGuardedAsync(async () =>
        {
            await _client.Efs2SyncAsync();
            await _client.SafeRebootAsync();
            _readVerified = false;
            _lblStatus.Text = "Status DIAG: HP sedang reboot (Terputus)";
            _lblStatus.ForeColor = Color.DarkOrange;
            UpdateUiState();
        });
    }

    private async Task RebootToEdlDiagClickedAsync()
    {
        var confirm = MessageBox.Show(
            "Kirim perintah Reboot ke EDL 9008 lewat port DIAG?\n\nLayar HP akan padam dan port akan berpindah ke Qualcomm HS-USB QDLoader 9008.\nPastikan Anda sudah Backup XQCN & EFS2 terlebih dahulu.",
            "Konfirmasi Reboot ke EDL 9008",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes) return;

        await RunGuardedAsync(async () =>
        {
            await _client.RebootToEdlViaDiagAsync();
            _readVerified = false;
            _lblStatus.Text = "Status DIAG: Reboot ke EDL 9008 (Terputus)";
            _lblStatus.ForeColor = Color.DarkOrange;
            UpdateUiState();
        });
    }

    private async Task RebootToEdlAdbClickedAsync()
    {
        await RunGuardedAsync(async () =>
        {
            var (ok, output) = await QcdmClient.RebootToEdlViaAdbAsync(AppendLog);
            if (!ok)
                MessageBox.Show(output, "ADB Reboot EDL Gagal", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        });
    }

    // ===================== TAB 2: XQCN & EFS2 =====================

    private async Task BackupXqcnClickedAsync()
    {
        using var sfd = new SaveFileDialog
        {
            Filter = "Qualcomm XQCN (*.xqcn)|*.xqcn",
            FileName = $"Qcom_Backup_{DateTime.Now:yyyyMMdd_HHmmss}.xqcn"
        };
        if (sfd.ShowDialog() != DialogResult.OK) return;

        bool fullScan = _cmbBackupMode.SelectedIndex == 1;
        _opCts = new CancellationTokenSource();
        _btnCancelOp.Enabled = true;

        try
        {
            AppendLog($"=== Memulai {(fullScan ? "Full" : "Quick")} Backup XQCN ===");
            int count = await XqcnService.BackupToXqcnAsync(
                _client,
                sfd.FileName,
                fullScan,
                (cur, tot) => Invoke(() =>
                {
                    _progressBar.Maximum = tot;
                    _progressBar.Value = Math.Min(cur, tot);
                    _lblProgress.Text = $"Membaca NV {cur} / {tot}...";
                }),
                AppendLog,
                _opCts.Token);

            _lblProgress.Text = $"Backup XQCN selesai ({count} NV items).";
            MessageBox.Show($"Backup XQCN selesai!\n{count} NV Item tersimpan ke:\n{sfd.FileName}", "Sukses",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException)
        {
            AppendLog("[CANCEL] Backup XQCN dibatalkan.");
            _lblProgress.Text = "Dibatalkan.";
        }
        catch (Exception ex)
        {
            AppendLog($"[ERR] Backup XQCN gagal: {ex.Message}");
            MessageBox.Show(ex.Message, "Error Backup", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _btnCancelOp.Enabled = false;
            _opCts?.Dispose();
            _opCts = null;
        }
    }

    private async Task RestoreXqcnClickedAsync()
    {
        using var ofd = new OpenFileDialog { Filter = "Qualcomm XQCN (*.xqcn)|*.xqcn" };
        if (ofd.ShowDialog() != DialogResult.OK) return;

        var confirm = MessageBox.Show($"Restore semua NV Item dari file:\n{ofd.FileName}\n\nLanjutkan?",
            "Konfirmasi Restore XQCN", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes) return;

        _opCts = new CancellationTokenSource();
        _btnCancelOp.Enabled = true;

        try
        {
            AppendLog($"=== Memulai Restore XQCN: {ofd.FileName} ===");
            var (ok, fail) = await XqcnService.RestoreFromXqcnAsync(
                _client,
                ofd.FileName,
                (cur, tot) => Invoke(() =>
                {
                    _progressBar.Maximum = tot;
                    _progressBar.Value = Math.Min(cur, tot);
                    _lblProgress.Text = $"Menulis NV {cur} / {tot}...";
                }),
                AppendLog,
                _opCts.Token);

            _lblProgress.Text = $"Restore XQCN selesai: {ok} OK, {fail} dilewati.";
            MessageBox.Show($"Restore selesai.\nBerhasil: {ok}\nDilewati/Read-Only: {fail}\n\nKlik Safe Reboot HP.",
                "Restore Selesai", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException)
        {
            AppendLog("[CANCEL] Restore XQCN dibatalkan.");
        }
        catch (Exception ex)
        {
            AppendLog($"[ERR] Restore XQCN gagal: {ex.Message}");
            MessageBox.Show(ex.Message, "Error Restore", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _btnCancelOp.Enabled = false;
            _opCts?.Dispose();
            _opCts = null;
        }
    }

    private async Task BackupEfs2ClickedAsync()
    {
        using var sfd = new SaveFileDialog
        {
            Filter = "EFS2 Backup Archive (*.zip)|*.zip",
            FileName = $"Qcom_EFS2_Tree_{DateTime.Now:yyyyMMdd_HHmmss}.zip"
        };
        if (sfd.ShowDialog() != DialogResult.OK) return;

        _opCts = new CancellationTokenSource();
        _btnCancelOp.Enabled = true;
        _progressBar.Style = ProgressBarStyle.Marquee;

        try
        {
            AppendLog("=== Memulai Backup Full EFS2 Tree (/nv/item_files) ===");
            var (saved, dirs, failed) = await Efs2Service.BackupEfs2TreeToZipAsync(
                _client,
                "/nv/item_files",
                sfd.FileName,
                status => Invoke(() => _lblProgress.Text = status),
                AppendLog,
                _opCts.Token);

            _lblProgress.Text = $"EFS2 Backup selesai: {saved} file ({dirs} folder).";
            MessageBox.Show($"Backup EFS2 selesai!\nFile tersimpan: {saved}\nFolder dipindai: {dirs}\nDilewati: {failed}\n\nLokasi:\n{sfd.FileName}",
                "EFS2 Backup Sukses", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException)
        {
            AppendLog("[CANCEL] Backup EFS2 dibatalkan.");
            _lblProgress.Text = "Dibatalkan.";
        }
        catch (Exception ex)
        {
            AppendLog($"[ERR] Backup EFS2 gagal: {ex.Message}");
            MessageBox.Show(ex.Message, "Error EFS2 Backup", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _progressBar.Style = ProgressBarStyle.Blocks;
            _btnCancelOp.Enabled = false;
            _opCts?.Dispose();
            _opCts = null;
        }
    }

    private async Task RestoreEfs2ClickedAsync()
    {
        using var ofd = new OpenFileDialog { Filter = "EFS2 Backup Archive (*.zip)|*.zip" };
        if (ofd.ShowDialog() != DialogResult.OK) return;

        var confirm = MessageBox.Show($"Restore seluruh file EFS2 dari:\n{ofd.FileName}\n\nLanjutkan?",
            "Konfirmasi Restore EFS2", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes) return;

        _opCts = new CancellationTokenSource();
        _btnCancelOp.Enabled = true;

        try
        {
            AppendLog($"=== Memulai Restore EFS2 Tree: {ofd.FileName} ===");
            var (restored, failed) = await Efs2Service.RestoreEfs2TreeFromZipAsync(
                _client,
                ofd.FileName,
                (cur, tot) => Invoke(() =>
                {
                    _progressBar.Maximum = tot;
                    _progressBar.Value = Math.Min(cur, tot);
                    _lblProgress.Text = $"Memulihkan EFS2 {cur} / {tot}...";
                }),
                AppendLog,
                _opCts.Token);

            _lblProgress.Text = $"Restore EFS2 selesai: {restored} OK, {failed} gagal.";
            MessageBox.Show($"Restore EFS2 selesai.\nBerhasil: {restored}\nGagal/Read-Only: {failed}\n\nKlik Safe Reboot HP.",
                "EFS2 Restore Selesai", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException)
        {
            AppendLog("[CANCEL] Restore EFS2 dibatalkan.");
        }
        catch (Exception ex)
        {
            AppendLog($"[ERR] Restore EFS2 gagal: {ex.Message}");
            MessageBox.Show(ex.Message, "Error EFS2 Restore", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _btnCancelOp.Enabled = false;
            _opCts?.Dispose();
            _opCts = null;
        }
    }

    // ===================== TAB 3: AUTO PATCHER =====================

    private void BrowsePatchFile()
    {
        using var ofd = new OpenFileDialog { Filter = "Qualcomm QCN/XQCN (*.qcn;*.xqcn)|*.qcn;*.xqcn|All Files (*.*)|*.*" };
        if (ofd.ShowDialog() == DialogResult.OK)
            _txtPatchFile.Text = ofd.FileName;
    }

    private void RunPatcher()
    {
        try
        {
            var report = QcnPatcherService.PatchFile(
                _txtPatchFile.Text,
                _txtPatchOld1.Text.Trim(),
                _txtPatchNew1.Text.Trim(),
                _txtPatchOld2.Text.Trim(),
                _txtPatchNew2.Text.Trim());

            AppendLog($"[PATCH OK] Output: {report.OutputPath} | SIM1 diganti: {report.Sim1Matches}x | SIM2 diganti: {report.Sim2Matches}x");
            MessageBox.Show(
                $"Patch berhasil!\n\nSIM 1 ditemukan & diganti: {report.Sim1Matches}x\nSIM 2 ditemukan & diganti: {report.Sim2Matches}x\n\nFile tersimpan di:\n{report.OutputPath}",
                "Auto Patcher Sukses", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppendLog($"[PATCH ERR] {ex.Message}");
            MessageBox.Show(ex.Message, "Patch Gagal", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ===================== TAB 4: EDL 9008 =====================

    private async Task ScanEdlPortsAsync()
    {
        _btnScanEdl.Enabled = false;
        _cmbEdlPorts.Items.Clear();
        AppendLog("=== Memindai Port EDL 9008 (VID_05C6&PID_9008) ===");

        try
        {
            var ports = await Task.Run(() => EdlSaharaFirehoseClient.ScanEdlPorts(AppendLog));
            foreach (var p in ports) _cmbEdlPorts.Items.Add(p);
            if (_cmbEdlPorts.Items.Count > 0)
            {
                _cmbEdlPorts.SelectedIndex = 0;
                AppendLog($"Ditemukan {ports.Count} port. Pilih port bertanda [EDL 9008].");
            }
            else
            {
                AppendLog("Belum ada port 9008 terdeteksi. Pastikan HP sudah masuk EDL 9008.");
            }
        }
        finally
        {
            _btnScanEdl.Enabled = true;
        }
    }

    private void BrowseFirehoseFile()
    {
        using var ofd = new OpenFileDialog
        {
            Filter = "Qualcomm Firehose (*.mbn;*.elf;*.bin)|*.mbn;*.elf;*.bin|All Files (*.*)|*.*"
        };
        if (ofd.ShowDialog() == DialogResult.OK)
            _txtFirehosePath.Text = ofd.FileName;
    }

    private async Task EdlInitAndReadGptAsync()
    {
        if (_cmbEdlPorts.SelectedItem is not EdlPortCandidate port)
        {
            MessageBox.Show("Scan dan pilih port [EDL 9008] terlebih dahulu.", "EDL Info", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (string.IsNullOrWhiteSpace(_txtFirehosePath.Text) || !File.Exists(_txtFirehosePath.Text))
        {
            MessageBox.Show("Pilih file Firehose programmer (.mbn / .elf) terlebih dahulu.", "EDL Info", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _opCts = new CancellationTokenSource();
        _btnEdlCancel.Enabled = true;
        _verifiedEdlBackups.Clear();
        _edlPartitions.Clear();
        _lvPartitions.Items.Clear();

        try
        {
            AppendLog($"=== Init Sahara + Firehose di {port.PortName} ===");
            _lblEdlStatus.Text = "Mengunggah programmer Firehose...";

            await _edlClient.ConnectAndInitFirehoseAsync(
                port.PortName,
                _txtFirehosePath.Text,
                (sent, total) => Invoke(() => _lblEdlStatus.Text = $"Upload Sahara: {sent / 1024} / {total / 1024} KB"),
                _opCts.Token);

            _lblEdlStatus.Text = "Membaca tabel partisi GPT...";
            _edlPartitions = await _edlClient.ReadGptPartitionsAsync(_opCts.Token);
            RefreshEdlPartitionList();

            _lblEdlStatus.Text = $"Firehose Aktif ({_edlPartitions.Count} partisi terbaca).";
            UpdateUiState();
        }
        catch (OperationCanceledException)
        {
            AppendLog("[EDL CANCEL] Operasi EDL dibatalkan.");
            _lblEdlStatus.Text = "Dibatalkan.";
        }
        catch (Exception ex)
        {
            AppendLog($"[EDL ERR] {ex.Message}");
            _lblEdlStatus.Text = "Gagal Init EDL.";
            MessageBox.Show(ex.Message, "EDL Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _btnEdlCancel.Enabled = false;
            _opCts?.Dispose();
            _opCts = null;
            UpdateUiState();
        }
    }

    private async Task EdlBackupMandatoryEfsAsync()
    {
        var efsParts = _edlPartitions.Where(p => p.IsEfsCritical).ToList();
        if (efsParts.Count == 0)
        {
            MessageBox.Show("Partisi modemst1/modemst2/fsg tidak ditemukan di tabel GPT.", "EDL Info", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string dir = Path.Combine(AppContext.BaseDirectory, "backups", $"edl_efs_{DateTime.Now:yyyyMMdd_HHmmss}");
        Directory.CreateDirectory(dir);

        _opCts = new CancellationTokenSource();
        _btnEdlCancel.Enabled = true;

        try
        {
            AppendLog($"=== Memulai Backup Raw EFS Wajib ke: {dir} ===");
            foreach (var part in efsParts)
            {
                string outFile = Path.Combine(dir, $"{part.Name}.bin");
                await _edlClient.BackupPartitionAsync(
                    part,
                    outFile,
                    (done, total) => Invoke(() => _lblEdlStatus.Text = $"Backup {part.Name}: {done}/{total} sektor"),
                    _opCts.Token);

                _verifiedEdlBackups[part.Name] = outFile;
                RefreshEdlPartitionList();
            }

            _lblEdlStatus.Text = "Backup EFS Wajib TERVERIFIKASI. Tombol Erase terbuka.";
            AppendLog($"[EDL SAFE] Semua partisi EFS ({string.Join(", ", _verifiedEdlBackups.Keys)}) berhasil di-backup dan diverifikasi ukurannya.");
            MessageBox.Show($"Backup raw EFS selesai dan terverifikasi!\n\nLokasi folder cadangan:\n{dir}",
                "Backup EFS Sukses", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException)
        {
            AppendLog("[EDL CANCEL] Backup EFS dibatalkan.");
        }
        catch (Exception ex)
        {
            AppendLog($"[EDL ERR] Backup EFS gagal: {ex.Message}");
            MessageBox.Show(ex.Message, "Backup EFS Gagal", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _btnEdlCancel.Enabled = false;
            _opCts?.Dispose();
            _opCts = null;
            UpdateUiState();
        }
    }

    private async Task EdlEraseEfsAsync()
    {
        if (!AreMandatoryEfsBackedUp())
        {
            MessageBox.Show("Tombol Erase dikunci! Jalankan '2. Backup EFS Wajib' terlebih dahulu hingga terverifikasi.",
                "Pengaman Anti-Brick", MessageBoxButtons.OK, MessageBoxIcon.Stop);
            return;
        }

        var targets = _edlPartitions
            .Where(p => p.Name.Equals("modemst1", StringComparison.OrdinalIgnoreCase)
                     || p.Name.Equals("modemst2", StringComparison.OrdinalIgnoreCase)
                     || p.Name.Equals("fsg", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var confirm = MessageBox.Show(
            $"PERINGATAN: Operasi ini akan MENGOSONGKAN partisi:\n{string.Join(", ", targets.Select(t => t.Name))}\n\nPastikan file backup .bin di folder backups/ dan backup XQCN/EFS2 aman.\nLanjutkan Erase?",
            "Konfirmasi Erase EFS",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes) return;

        _opCts = new CancellationTokenSource();
        _btnEdlCancel.Enabled = true;

        try
        {
            foreach (var part in targets)
            {
                _lblEdlStatus.Text = $"Menghapus {part.Name}...";
                await _edlClient.ErasePartitionAsync(part, _opCts.Token);
            }

            _lblEdlStatus.Text = "Erase EFS selesai. Klik 'Reboot Normal'.";
            MessageBox.Show("Erase modemst1/modemst2/fsg selesai!\nKlik 'Reboot Normal' lalu pulihkan kalibrasi lewat mode DIAG.",
                "Erase EFS Selesai", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppendLog($"[EDL ERR] Erase gagal: {ex.Message}");
            MessageBox.Show(ex.Message, "Erase Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _btnEdlCancel.Enabled = false;
            _opCts?.Dispose();
            _opCts = null;
            UpdateUiState();
        }
    }

    private async Task EdlBackupSelectedPartitionAsync()
    {
        if (_lvPartitions.SelectedItems.Count == 0 || _lvPartitions.SelectedItems[0].Tag is not GptPartition part)
        {
            MessageBox.Show("Pilih satu partisi di tabel terlebih dahulu.", "EDL Info", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var sfd = new SaveFileDialog
        {
            Filter = "Raw Partition Image (*.bin)|*.bin",
            FileName = $"{part.Name}_{DateTime.Now:yyyyMMdd_HHmmss}.bin"
        };
        if (sfd.ShowDialog() != DialogResult.OK) return;

        _opCts = new CancellationTokenSource();
        _btnEdlCancel.Enabled = true;

        try
        {
            await _edlClient.BackupPartitionAsync(
                part,
                sfd.FileName,
                (done, total) => Invoke(() => _lblEdlStatus.Text = $"Backup {part.Name}: {done}/{total} sektor"),
                _opCts.Token);

            if (part.IsEfsCritical)
            {
                _verifiedEdlBackups[part.Name] = sfd.FileName;
                RefreshEdlPartitionList();
            }

            _lblEdlStatus.Text = $"Backup '{part.Name}' selesai.";
            MessageBox.Show($"Partisi '{part.Name}' tersimpan ke:\n{sfd.FileName}", "Sukses", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppendLog($"[EDL ERR] {ex.Message}");
            MessageBox.Show(ex.Message, "Backup Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _btnEdlCancel.Enabled = false;
            _opCts?.Dispose();
            _opCts = null;
            UpdateUiState();
        }
    }

    private async Task EdlRestoreSelectedPartitionAsync()
    {
        if (_lvPartitions.SelectedItems.Count == 0 || _lvPartitions.SelectedItems[0].Tag is not GptPartition part)
        {
            MessageBox.Show("Pilih satu partisi target di tabel terlebih dahulu.", "EDL Info", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var ofd = new OpenFileDialog { Filter = "Raw Partition Image (*.bin)|*.bin|All Files (*.*)|*.*" };
        if (ofd.ShowDialog() != DialogResult.OK) return;

        var confirm = MessageBox.Show(
            $"Tulis ulang partisi '{part.Name}' (LBA {part.FirstLba}) dari file:\n{ofd.FileName}\n\nPastikan file cocok dengan partisi yang dipilih!",
            "Konfirmasi Restore Partisi EDL",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes) return;

        _opCts = new CancellationTokenSource();
        _btnEdlCancel.Enabled = true;

        try
        {
            await _edlClient.RestorePartitionAsync(
                part,
                ofd.FileName,
                (done, total) => Invoke(() => _lblEdlStatus.Text = $"Restore {part.Name}: {done}/{total} sektor"),
                _opCts.Token);

            _lblEdlStatus.Text = $"Restore '{part.Name}' selesai.";
            MessageBox.Show($"Partisi '{part.Name}' berhasil dipulihkan!", "Restore Sukses", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppendLog($"[EDL ERR] {ex.Message}");
            MessageBox.Show(ex.Message, "Restore Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _btnEdlCancel.Enabled = false;
            _opCts?.Dispose();
            _opCts = null;
            UpdateUiState();
        }
    }

    private async Task EdlRebootClickedAsync()
    {
        _opCts = new CancellationTokenSource();
        try
        {
            await _edlClient.ResetDeviceAsync(_opCts.Token);
            _lblEdlStatus.Text = "EDL: Perintah reboot terkirim (Terputus).";
        }
        catch (Exception ex)
        {
            AppendLog($"[EDL ERR] {ex.Message}");
            MessageBox.Show(ex.Message, "Reboot Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _opCts?.Dispose();
            _opCts = null;
            UpdateUiState();
        }
    }

    private void DisconnectEdl()
    {
        _edlClient.Disconnect();
        _lblEdlStatus.Text = "EDL: Port ditutup.";
        UpdateUiState();
    }

    private void RefreshEdlPartitionList()
    {
        _lvPartitions.BeginUpdate();
        _lvPartitions.Items.Clear();

        // Tampilkan partisi EFS kritis di paling atas agar langsung terlihat
        var ordered = _edlPartitions
            .OrderByDescending(p => p.IsEfsCritical)
            .ThenBy(p => p.FirstLba);

        foreach (var part in ordered)
        {
            string bStatus = _verifiedEdlBackups.TryGetValue(part.Name, out string? pth) && File.Exists(pth)
                ? "BACKUP OK"
                : (part.IsEfsCritical ? "BELUM BACKUP" : "-");

            var item = new ListViewItem(new[]
            {
                part.Name,
                part.FirstLba.ToString(),
                part.SectorCount.ToString(),
                $"{part.SizeKb:F1}",
                part.IsEfsCritical ? "EFS KRITIS" : "",
                bStatus
            })
            {
                Tag = part
            };

            if (part.IsEfsCritical)
                item.BackColor = bStatus == "BACKUP OK" ? Color.FromArgb(220, 255, 220) : Color.FromArgb(255, 245, 210);

            _lvPartitions.Items.Add(item);
        }

        _lvPartitions.EndUpdate();
    }

    private bool AreMandatoryEfsBackedUp()
    {
        string[] required = { "modemst1", "modemst2", "fsg" };
        bool anyPresent = false;
        foreach (string name in required)
        {
            if (_edlPartitions.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                anyPresent = true;
                if (!_verifiedEdlBackups.TryGetValue(name, out string? path)) return false;
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length == 0) return false;
            }
        }
        return anyPresent;
    }

    // ===================== HELPERS =====================

    private void AutoCompleteLuhn(TextBox target)
    {
        string txt = target.Text.Trim();
        if (txt.Length >= 14 && txt[..14].All(char.IsAsciiDigit))
        {
            char d15 = ImeiHelper.CalculateLuhnDigit(txt[..14]);
            target.Text = txt[..14] + d15;
            AppendLog($"[LUHN] Digit ke-15 dihitung otomatis -> {target.Text}");
        }
        else
        {
            MessageBox.Show("Ketik minimal 14 digit angka dulu sebelum klik Auto-15.", "Info Luhn",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private async Task RunGuardedAsync(Func<Task> action)
    {
        try
        {
            UseWaitCursor = true;
            await action();
        }
        catch (Exception ex)
        {
            AppendLog($"[ERR] {ex.Message}");
            MessageBox.Show(ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            UseWaitCursor = false;
        }
    }

    private void UpdateUiState()
    {
        bool conn = _client.IsConnected;
        _btnConnect.Enabled = !conn;
        _btnDisconnect.Enabled = conn;
        _btnReadAll.Enabled = conn;
        _btnFtmMode.Enabled = conn;
        _btnOnlineMode.Enabled = conn;
        _btnOfflineMode.Enabled = conn;
        _btnEfsSync.Enabled = conn;
        _btnReboot.Enabled = conn;
        _btnRebootEdlDiag.Enabled = conn;

        _btnBackupXqcn.Enabled = conn;
        _btnRestoreXqcn.Enabled = conn;
        _btnBackupEfs2.Enabled = conn;
        _btnRestoreEfs2.Enabled = conn;

        _btnWrite1.Enabled = conn && _readVerified;
        _chkSim2.Enabled = conn && _readVerified;
        _btnWrite2.Enabled = conn && _readVerified && _chkSim2.Checked;

        bool edlReady = _edlClient.IsFirehoseReady;
        bool efsBackedUp = edlReady && AreMandatoryEfsBackedUp();
        _btnEdlDisconnect.Enabled = edlReady;
        _btnEdlBackupEfs.Enabled = edlReady && _edlPartitions.Count > 0;
        _btnEdlEraseEfs.Enabled = efsBackedUp;
        _btnEdlEraseEfs.Text = efsBackedUp ? "3. Erase EFS (SIAP)" : "3. Erase EFS (Terkunci)";
        _btnEdlBackupSel.Enabled = edlReady && _edlPartitions.Count > 0;
        _btnEdlRestoreSel.Enabled = edlReady && _edlPartitions.Count > 0;
        _btnEdlReboot.Enabled = edlReady;
    }

    private void ExportLog()
    {
        using var sfd = new SaveFileDialog
        {
            Filter = "Log File (*.log)|*.log",
            FileName = $"QcomImeiStudio_{DateTime.Now:yyyyMMdd_HHmmss}.log"
        };
        if (sfd.ShowDialog() == DialogResult.OK)
            File.WriteAllText(sfd.FileName, _txtLog.Text);
    }

    private void AppendLog(string message)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => AppendLog(message));
            return;
        }
        _txtLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
    }
}
