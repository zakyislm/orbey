# Spesifikasi Fitur — Windows AssistiveTouch (MVP v0.1)

Dokumen ini berisi daftar fitur inti, aksi teknis, dan deskripsi perilaku untuk aplikasi **Windows AssistiveTouch** (Windows 10/11, dibangun menggunakan **Rust + Win32 + Direct2D** dengan target binary kecil dan konsumsi RAM minimal).

---

## 1. Komponen Antarmuka Utama (Core UX)

| Komponen | Aksi / Perilaku | Deskripsi |
| :--- | :--- | :--- |
| **Floating Orb** | Always-on-top, `WS_EX_NOACTIVATE`, drag bebas, *snap-to-edge*, auto-fade saat idle | Tombol bulat semi-transparan yang melayang di atas semua jendela tanpa mencuri fokus aplikasi aktif dan tidak muncul di Taskbar/Alt+Tab. Klik untuk membuka/menutup Popup Menu. |
| **Popup Menu** | Toggle dari Floating Orb, tutup otomatis saat klik di luar atau setelah memilih aksi | Panel kotak *rounded* ringkas (ala AssistiveTouch) yang menampilkan 2 tombol fitur MVP (**Screenshot** & **Lyrics**). |
| **System Tray** | `Shell_NotifyIconW` (klik kanan untuk menu cepat) | Ikon kecil di *notification area* Windows untuk Show/Hide Floating Orb, toggle Lyrics Widget, dan keluar dari aplikasi (*Exit*). |

---

## 2. Daftar Fitur MVP v0.1 (2 Tombol Utama)

| No | Nama Fitur | Aksi / Implementasi | Deskripsi |
| :---: | :--- | :--- | :--- |
| 1 | **Screenshot** | Simulasi shortcut `Win + Shift + S` via Win32 `SendInput` | Membuka Snipping Tool bawaan Windows secara instan agar user bisa langsung menangkap area tertentu, jendela aktif, atau layar penuh ke clipboard. |
| 2 | **Lyrics (PiP)** | Toggle jendela *Picture-in-Picture* (500×150 px) terhubung ke Windows **GSMTC** + **LRCLIB** | Menampilkan widget lirik real-time yang otomatis tersinkronisasi dengan lagu yang sedang diputar di Spotify, YouTube/browser, Apple Music, atau media player lain di Windows. |

---

## 3. Detail Fitur: Lyrics PiP Widget (500×150 px)

### A. Spesifikasi Layout & Visual
- **Ukuran Jendela:** `500 × 150 px`, sudut membulat (*rounded rectangle*), latar semi-transparan/glass, *borderless*, *always-on-top*, dan `WS_EX_NOACTIVATE`.
- **Padding Dalam:** `16 px` di semua sisi (area konten efektif `468 × 118 px`).
- **Struktur Bagian Atas (`~74 px`):**
  - **Kolom Kiri:**
    - **Album Art / Icon Lagu:** `56 × 56 px` (*rounded*), diambil langsung dari thumbnail player aktif via GSMTC (decode menggunakan WIC bawaan Windows; fallback ke ikon musik jika tidak tersedia).
    - **Nama Artist:** Teks kecil di bawah thumbnail (rata tengah, *ellipsis* jika terlalu panjang).
  - **Kolom Tengah (Area Utama):**
    - **Song Title:** 1 baris di bagian paling atas (*ellipsis* jika panjang).
    - **Tampilan 3 Baris Lirik:**
      - Baris sebelumnya: Font **14 px Medium**, redup (*dimmed*, ~45–50% opacity).
      - **Baris aktif (highlight):** Font **16 px ExtraBold / SuperBold** (weight `800`/`900`), terang & menonjol.
      - Baris berikutnya: Font **14 px Medium**, redup (*dimmed*, ~45–50% opacity).
  - **Kolom Kanan:**
    - **Vertical Volume Slider:** Bar vertikal dengan ikon speaker di bagian bawah untuk mengatur volume langsung (klik/drag).
- **Struktur Bagian Bawah (`~36 px`):**
  - **Progress Bar Horizontal:** Garis memanjang penuh di bawah area atas, mendukung klik/drag untuk *seek* (jika didukung player).
  - **Baris Kontrol & Waktu:**
    - Kiri: Waktu berjalan (`0:00`).
    - Tengah: 5 tombol kontrol media — **Shuffle**, **Previous**, **Play/Pause**, **Next**, **Repeat**.
    - Kanan: Total durasi lagu (`0:00`).
- **Tombol Close (`×`):** Muncul halus di pojok kanan atas saat widget di-hover (atau lewat klik kanan / tombol Lyrics di Popup) agar tampilan tetap bersih sesuai desain.

### B. Mekanisme Teknis

| Aspek | Aksi / Mekanisme | Deskripsi |
| :--- | :--- | :--- |
| **Gaya Picture-in-Picture** | Borderless window, drag bebas di area kosong, *edge clamping*, simpan posisi terakhir | Dapat dipindahkan ke posisi mana saja di layar (termasuk lintas monitor) seperti PiP Google Meet, tertahan di tepi layar agar tidak hilang keluar monitor, dan mengingat posisi terakhir. |
| **Deteksi Lagu & Album Art** | Windows **GSMTC** (`GlobalSystemMediaTransportControlsSessionManager`) + **WIC** + interpolasi timestamp lokal | Mendeteksi judul, artis, thumbnail/album art, status *Play/Pause*, durasi, dan posisi detik secara universal tanpa login/API key. Posisi waktu dihitung halus secara lokal dan otomatis sinkron ulang saat user *seek*, *pause*, atau ganti lagu. |
| **Kontrol Media & Volume** | GSMTC (`TryTogglePlayPauseAsync`, `TrySkipPreviousAsync`, `TrySkipNextAsync`, `TryChangeShuffleActiveAsync`, `TryChangeAutoRepeatModeAsync`, `TryChangePlaybackPositionAsync`) + **Core Audio API** (`IAudioEndpointVolume`) | Mengendalikan playback langsung dari widget (tombol Shuffle/Repeat otomatis redup jika player aktif tidak mendukungnya di GSMTC) serta slider volume vertikal real-time. |
| **Sumber & Cache Lirik** | HTTP GET via **WinHTTP** ke API publik **LRCLIB** (`syncedLyrics` `.lrc`, fallback `plainLyrics`) + cache lokal di `%LOCALAPPDATA%` | Mengambil lirik tersinkronisasi waktu secara otomatis tanpa membebani ukuran `.exe`, lalu menyimpannya di cache lokal agar pemutaran ulang langsung tampil instan. |

---

## 4. Rencana Pengembangan Berikutnya (Pasca-MVP / v0.2)

- **Aksi Tambahan di Popup Menu:**
  - **Sleep** (`SetSuspendState`)
  - **Show Desktop** (`Win + D`)
  - **Task View** (`Win + Tab`)
  - **Volume Control** (`Mute / Up / Down` di popup)
- **Auto-Start Windows:** Opsi menyalakan aplikasi otomatis saat login Windows.
- **Click-Through Lock (Lyrics PiP):** Mode kunci posisi & tembus klik agar widget lirik tidak mengganggu saat bekerja atau bermain game.
- **Kustomisasi Tombol & Tema:** Pengaturan urutan aksi, ukuran orb, tingkat transparansi, dan shortcut kustom via file konfigurasi.
