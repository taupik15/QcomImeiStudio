using QcomImeiStudio.Core;
using QcomImeiStudio.Drivers.Qualcomm;
using QcomImeiStudio.Services;

namespace QcomImeiStudio.UI;

public sealed class MainForm : Form
{
    private readonly QcdmClient _client = new();
    private CancellationTokenSource? _opCts;

    private byte[]? _lastSim1Nv550;
    private byte[]? _lastSim2Nv550;
    private string _lastModemVersion = "";
    private bool _readVerified;

    // Top Connection Bar
    private readonly ComboBox _cmbPorts = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360 };
    private readonly Button _btnScan = new() { Text = "Scan & Probe DIAG", Width = 140 };
    private readonly Button _btnConnect = new() { Text = "Connect", Width = 90 };
    private readonly Button _btnDisconnect = new() { Text = "Disconnect", Width = 95, Enabled = false };
    private readonly Label _lblStatus = new() { Text = "Status: Terputus", AutoSize = true, ForeColor = Color.DarkRed, Font = new Font("Segoe UI", 9, FontStyle.Bold) };

    // Tab 1: Direct DIAG
    private readonly TextBox _txtModemInfo = new() { ReadOnly = true, Width = 620 };
    private readonly Button _btnReadAll = new() { Text = "1. Read Modem & IMEI (Wajib Sebelum Write)", Width = 290, Height = 34, Enabled = false };
    private readonly TextBox _txtCurImei1 = new() { ReadOnly = true, Width = 175 };
    private readonly TextBox _txtNewImei1 = new() { Width = 175, MaxLength = 15 };
    private readonly Button _btnLuhn1 = new() { Text = "Auto-15", Width = 75 };
    private readonly Button _btnWrite1 = new() { Text = "Write SIM 1", Width = 115, Enabled = false };

    private readonly TextBox _txtCurImei2 = new() { ReadOnly = true, Width = 175 };
    private readonly TextBox _txtNewImei2 = new() { Width = 175, MaxLength = 15 };
    private readonly Button _btnLuhn2 = new() { Text = "Auto-15", Width = 75 };
    private readonly CheckBox _chkSim2 = new() { Text = "Aktifkan Write SIM 2 (Eksperimental 0x4B 0x30)", AutoSize = true, Enabled = false };
    private readonly Button _btnWrite2 = new() { Text = "Write SIM 2", Width = 115, Enabled = false };

    private readonly Button _btnEfsSync = new() { Text = "EFS2 Sync Manual", Width = 150, Height = 32, Enabled = false };
    private readonly Button _btnReboot = new() { Text = "Safe Reboot HP", Width = 150, Height = 32, Enabled = false };

    // Tab 2: Backup & Restore XQCN
    private readonly ComboBox _cmbBackupMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
    private readonly Button _btnBackupXqcn = new() { Text = "Backup NV ke .XQCN", Width = 170, Height = 34, Enabled = false };
    private readonly Button _btnRestoreXqcn = new() { Text = "Restore NV dari .XQCN", Width = 175, Height = 34, Enabled = false };
    private readonly Button _btnCancelOp = new() { Text = "Stop", Width = 80, Height = 34, Enabled = false };
    private readonly ProgressBar _progressBar = new() { Width = 620, Height = 22 };
    private readonly Label _lblProgress = new() { Text = "Siap.", AutoSize = true };

    // Tab 3: Auto Patcher
    private readonly TextBox _txtPatchFile = new() { Width = 490, ReadOnly = true };
    private readonly Button _btnBrowsePatch = new() { Text = "Pilih .QCN / .XQCN", Width = 140 };
    private readonly TextBox _txtPatchOld1 = new() { Width = 180, MaxLength = 15 };
    private readonly TextBox _txtPatchNew1 = new() { Width = 180, MaxLength = 15 };
    private readonly Button _btnPatchLuhn1 = new() { Text = "Auto-15", Width = 75 };
    private readonly TextBox _txtPatchOld2 = new() { Width = 180, MaxLength = 15 };
    private readonly TextBox _txtPatchNew2 = new() { Width = 180, MaxLength = 15 };
    private readonly Button _btnPatchLuhn2 = new() { Text = "Auto-15", Width = 75 };
    private readonly Button _btnPatchNow = new() { Text = "Patch File Sekarang", Width = 180, Height = 36 };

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
        Text = "QcomImeiStudio v1.0 - Qualcomm DIAG & QCN Toolkit";
        Size = new Size(820, 680);
        MinimumSize = new Size(780, 620);
        StartPosition = FormStartPosition.CenterScreen;

        _client.OnLog = AppendLog;
        BuildLayout();
        WireEvents();

        AppendLog("QcomImeiStudio v1.0 siap.");
        AppendLog("Langkah Oppo A37f: Dial *#801# -> Nyalakan Full-port switch -> Klik 'Scan & Probe DIAG'.");
    }

    private void BuildLayout()
    {
        var topPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 68,
            Padding = new Padding(10, 8, 10, 4),
            WrapContents = true
        };
        topPanel.Controls.AddRange(new Control[] { _cmbPorts, _btnScan, _btnConnect, _btnDisconnect, _lblStatus });

        var tabs = new TabControl { Dock = DockStyle.Top, Height = 290 };
        tabs.TabPages.Add(BuildTabDirectDiag());
        tabs.TabPages.Add(BuildTabXqcn());
        tabs.TabPages.Add(BuildTabPatcher());

        var logToolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36, Padding = new Padding(10, 4, 10, 2) };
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
        var tab = new TabPage("Direct DIAG (Read / Write)");
        var p = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };

        int y = 10;
        _btnReadAll.Location = new Point(12, y);
        p.Controls.Add(_btnReadAll);

        y += 44;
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

        y += 32;
        _btnEfsSync.Location = new Point(12, y);
        _btnReboot.Location = new Point(172, y);
        p.Controls.Add(_btnEfsSync);
        p.Controls.Add(_btnReboot);

        tab.Controls.Add(p);
        return tab;
    }

    private TabPage BuildTabXqcn()
    {
        var tab = new TabPage("Backup & Restore (.XQCN)");
        var p = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };

        _cmbBackupMode.Items.Add("Quick Backup (NV Kritis 0-600 + Kalibrasi Dasar)");
        _cmbBackupMode.Items.Add("Full Backup (Scan NV 0-7000, Lebih Lengkap & Lama)");
        _cmbBackupMode.SelectedIndex = 0;

        p.Controls.Add(new Label { Text = "Mode Backup:", Location = new Point(12, 16), Width = 95 });
        _cmbBackupMode.Location = new Point(110, 12);
        p.Controls.Add(_cmbBackupMode);

        _btnBackupXqcn.Location = new Point(12, 52);
        _btnRestoreXqcn.Location = new Point(195, 52);
        _btnCancelOp.Location = new Point(385, 52);
        p.Controls.AddRange(new Control[] { _btnBackupXqcn, _btnRestoreXqcn, _btnCancelOp });

        _progressBar.Location = new Point(12, 102);
        _lblProgress.Location = new Point(12, 134);
        p.Controls.AddRange(new Control[] { _progressBar, _lblProgress });

        var note = new Label
        {
            Text = "Tip: Selalu jalankan Backup .XQCN sebelum mencoba menulis IMEI.\nFormat .XQCN kompatibel penuh dengan QPST Software Download.",
            Location = new Point(12, 172),
            AutoSize = true,
            ForeColor = Color.DimGray
        };
        p.Controls.Add(note);

        tab.Controls.Add(p);
        return tab;
    }

    private TabPage BuildTabPatcher()
    {
        var tab = new TabPage("Auto Patcher (.QCN / .XQCN)");
        var p = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };

        p.Controls.Add(new Label { Text = "File QCN/XQCN:", Location = new Point(12, 16), Width = 100 });
        _txtPatchFile.Location = new Point(115, 13);
        _btnBrowsePatch.Location = new Point(615, 11);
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

    private void WireEvents()
    {
        _btnScan.Click += async (_, _) => await ScanPortsAsync();
        _btnConnect.Click += (_, _) => ConnectSelectedPort();
        _btnDisconnect.Click += (_, _) => DisconnectPort();

        _btnReadAll.Click += async (_, _) => await ReadDeviceAndImeiAsync();
        _btnLuhn1.Click += (_, _) => AutoCompleteLuhn(_txtNewImei1);
        _btnLuhn2.Click += (_, _) => AutoCompleteLuhn(_txtNewImei2);
        _btnPatchLuhn1.Click += (_, _) => AutoCompleteLuhn(_txtPatchNew1);
        _btnPatchLuhn2.Click += (_, _) => AutoCompleteLuhn(_txtPatchNew2);

        _chkSim2.CheckedChanged += (_, _) => UpdateUiState();
        _btnWrite1.Click += async (_, _) => await WriteImeiAsync(isSim2: false);
        _btnWrite2.Click += async (_, _) => await WriteImeiAsync(isSim2: true);
        _btnEfsSync.Click += async (_, _) => await RunGuardedAsync(async () => { await _client.Efs2SyncAsync(); });
        _btnReboot.Click += async (_, _) => await SafeRebootClickedAsync();

        _btnBackupXqcn.Click += async (_, _) => await BackupXqcnClickedAsync();
        _btnRestoreXqcn.Click += async (_, _) => await RestoreXqcnClickedAsync();
        _btnCancelOp.Click += (_, _) => _opCts?.Cancel();

        _btnBrowsePatch.Click += (_, _) => BrowsePatchFile();
        _btnPatchNow.Click += (_, _) => RunPatcher();

        _chkHexLog.CheckedChanged += (_, _) => _client.VerboseHexLogging = _chkHexLog.Checked;
        _btnCopyLog.Click += (_, _) => { if (_txtLog.TextLength > 0) Clipboard.SetText(_txtLog.Text); };
        _btnClearLog.Click += (_, _) => _txtLog.Clear();
        _btnExportLog.Click += (_, _) => ExportLog();
        FormClosing += (_, _) => _client.Dispose();
    }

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
                AppendLog($"Ditemukan {ports.Count} port. Port teratas dipilih otomatis.");
            }
            else
            {
                AppendLog("Tidak ada port COM terdeteksi. Pastikan kabel USB & driver Qualcomm terpasang.");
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
            _lblStatus.Text = $"Status: Terhubung ({candidate.PortName})";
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
        _lblStatus.Text = "Status: Terputus";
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
            $"Tulis IMEI baru ke {slotLabel}?\n\nIMEI Baru: {targetImei}\n\nAplikasi akan membuat backup otomatis ke folder backups/ terlebih dahulu.",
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
                MessageBox.Show($"Write ditolak oleh modem: {res.StatusName}\nCek log hex di bawah untuk detail.",
                    "Write Gagal", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            var verify = await Task.Run(() => isSim2
                ? _client.ReadNvItemIndexed(550, 1)
                : _client.ReadNvItem(550));
            string readBack = verify.TransportOk ? (ImeiHelper.DecodeNv550(verify.Data) ?? "N/A") : "N/A";
            AppendLog($"[VERIFY] Read-back {slotLabel}: {readBack}");

            await _client.Efs2SyncAsync();
            AppendLog("[DONE] Selesai! Klik 'Safe Reboot HP' lalu cek *#06# setelah HP menyala.");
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
            _lblStatus.Text = "Status: HP sedang reboot (Terputus)";
            _lblStatus.ForeColor = Color.DarkOrange;
            UpdateUiState();
        });
    }

    private async Task BackupXqcnClickedAsync()
    {
        using var sfd = new SaveFileDialog
        {
            Filter = "Qualcomm XQCN (*.xqcn)|*.xqcn",
            FileName = $"OppoA37f_Backup_{DateTime.Now:yyyyMMdd_HHmmss}.xqcn"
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

            _lblProgress.Text = $"Backup selesai ({count} NV items).";
            MessageBox.Show($"Backup selesai!\n{count} NV Item tersimpan ke:\n{sfd.FileName}", "Sukses",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException)
        {
            AppendLog("[CANCEL] Backup dibatalkan pengguna.");
            _lblProgress.Text = "Dibatalkan.";
        }
        catch (Exception ex)
        {
            AppendLog($"[ERR] Backup gagal: {ex.Message}");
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

        var confirm = MessageBox.Show(
            $"Restore semua NV Item dari file:\n{ofd.FileName}\n\nLanjutkan?",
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

            _lblProgress.Text = $"Restore selesai: {ok} OK, {fail} dilewati.";
            MessageBox.Show($"Restore selesai.\nBerhasil: {ok}\nDilewati/Read-Only: {fail}\n\nSilakan klik Safe Reboot HP.",
                "Restore Selesai", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException)
        {
            AppendLog("[CANCEL] Restore dibatalkan.");
        }
        catch (Exception ex)
        {
            AppendLog($"[ERR] Restore gagal: {ex.Message}");
            MessageBox.Show(ex.Message, "Error Restore", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _btnCancelOp.Enabled = false;
            _opCts?.Dispose();
            _opCts = null;
        }
    }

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
        _btnEfsSync.Enabled = conn;
        _btnReboot.Enabled = conn;
        _btnBackupXqcn.Enabled = conn;
        _btnRestoreXqcn.Enabled = conn;

        _btnWrite1.Enabled = conn && _readVerified;
        _chkSim2.Enabled = conn && _readVerified;
        _btnWrite2.Enabled = conn && _readVerified && _chkSim2.Checked;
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
