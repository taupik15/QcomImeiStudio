# QcomImeiStudio v1.5

Aplikasi Windows (.NET 8 WinForms) untuk komunikasi Qualcomm DIAG (QCDM/HDLC), FTM Mode, Full EFS2 Backup, Backup/Restore `.xqcn`, Auto Patcher `.qcn`/`.xqcn`, dan Tab EDL 9008 (Native Sahara + Firehose).

## Pembaruan v1.5
- **FTM Mode (`0x29 0x03`) & Modem Mode Control**: Uji pindah ke Factory Test Mode (FTM), Offline, dan Online langsung dari Tab Direct DIAG tanpa reboot.
- **Reboot ke EDL 9008 (1 Klik)**: Kirim `DIAG_DLOAD_F (0x3A)` lewat port DIAG, disertai tombol fallback `adb reboot edl`.
- **Full EFS2 File Tree Backup & Restore (`.zip`)**: Menyalin seluruh file kalibrasi modem di `/nv/item_files` lewat subsistem EFS2 (`0x4B 0x13`) termasuk *item files* (`GET 0x1C` / `PUT 0x1B`).
- **Tab EDL 9008 (Native Sahara + Firehose)**:
  - Auto-scan port `VID_05C6&PID_9008` (Qualcomm HS-USB QDLoader 9008).
  - Upload Firehose programmer (`.mbn`/`.elf`) via Sahara (32-bit & 64-bit).
  - Baca tabel partisi GPT otomatis dan tandai partisi EFS (`modemst1`, `modemst2`, `fsg`, `fsc`).
  - Backup Raw (`.bin`), Restore Raw (`.bin`), Erase EFS (terkunci sampai backup raw terverifikasi > 0 byte), dan Reboot Normal (`<power value="reset" />`).
- **Auto-Build `.exe` via GitHub Actions**: Workflow `.github/workflows/build-windows.yml` otomatis membangun `QcomImeiStudio.exe` (*self-contained* Windows x64).

## Catatan Pengaman
- Selalu lakukan **Backup XQCN** dan **Backup EFS2 (.zip)** saat berada di mode DIAG sebelum mencoba operasi tulis atau EDL.
- Di Tab EDL 9008, tombol **Erase EFS** sengaja dikunci secara sistem hingga backup mentah `modemst1`, `modemst2`, dan `fsg` tersimpan dan terverifikasi di folder `backups/`.
