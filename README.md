# QcomImeiStudio v1.0

Aplikasi Windows (.NET 8 WinForms) untuk komunikasi Qualcomm DIAG (QCDM/HDLC), Backup/Restore `.xqcn`, dan Auto Patcher `.qcn`/`.xqcn` tanpa Hex Editor manual.

## Fitur v1
- **Auto-Scanner & DIAG Probe (`VID_05C6`)**: Otomatis mendeteksi port Qualcomm Diagnostics asli lewat handshake `DIAG_VERNO_F`.
- **Direct DIAG (Read / Write)**: Baca info modem, SPC unlock (`000000`), baca/tulis NV 550 (SIM 1 & eksperimental SIM 2 `0x4B 0x30`), validasi Luhn (+ Auto-15), pre-write auto-backup, EFS2 Sync, dan Safe Reboot.
- **Backup & Restore `.XQCN`**: Quick Backup & Full Backup kompatibel QPST Software Download.
- **Auto Patcher `.QCN` / `.XQCN`**: Pengganti Hex Editor manual (file asli tetap aman, hasil disimpan sebagai `*_patched`).
- **Auto-Build `.exe` via GitHub Actions**: Workflow `.github/workflows/build-windows.yml` otomatis membangun `QcomImeiStudio.exe` (*self-contained* Windows x64).

## Catatan Uji Coba Oppo A37f (Tanpa Root)
1. Pastikan driver Qualcomm HS-USB Diagnostics terpasang di Windows.
2. Dial `*#801#` di Oppo A37f -> nyalakan **Full-port switch**.
3. Colok ke PC, buka `QcomImeiStudio.exe`, klik **Scan & Probe DIAG** -> **Connect**.
4. Klik **1. Read Modem & IMEI**, lalu lakukan **Quick Backup .XQCN** sebelum mencoba fitur Write.
