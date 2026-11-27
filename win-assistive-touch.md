nama proyek : windows assistive touch

tujuan pembuatan : menjadi alternatif untuk utility yang seringnya diakses via shortcut yang butuh menekan banyak tombol sekaligus

fitur mvp:

- floating button

menjadi tombol utama yang selalu muncul dengan z-index selalu dipaling atas, menjadi seperti modal yang terbang dan dapat digerakan ke berbagai posisi dengan warna putih yang transparan tetap terlihat bergradasi ke pinggir, bentuknya bulat (mirip seperti assistive touch di iphone).

---

fitur child mvp

---

1. screenshot
2. clipboard
3. performance (grafik ram, cpu, hardware lain)
4. dropshelf temporary
5. voice-to-text auto insert in cursor latest position if its on input bar
6. screen record
7. zoom in-out
8. lyrics modal from any song/audio player even its a custom mp3 recorded
9. settings

---

tech:

rencana dibuat pake c# karena sintaks yang hampir serupa dengan java, struktur oop, dan mata kuliah game dev yang berkenaan dengan unity

---

bedah fitur child lengkap:

a. screenshot

fitur ini akan menjadi alternatif dari shortcut windows yang memiliki berbagai macam jenis screenshot seperti memilih bagian yang mau di screenshot, atau fullscreen screenshot, full page screenshot (jika memiliki scrollbar/height lebih dari layar), free form, fast markup.

b. clipboard,

fitur ini akan bertindak sebagai alternatif dari windows + v, dimana akan memiliki beberapa subtab seperti home/defaultnya berupa clipboard/history copy yang telah dilakukan (termasuk file, dengan catatan ukurannya masih bisa di handle lokasi paste), emoji kuning real emoticon, ascii emoji, dan unicode yang tidak terdapat pada keyboard laptop windows biasa. untuk fitur clipboard ini bisa dipencet dulu, lalu ada confirmation apa benar mau dipaste yang ini jadi bisa memiliki safe handelr.

c. performance

fitur ini akan menampilkan statistik dari hardware yang bisa diakses di task manager seperti cpu usage, memory usage, gpu jika ada, disk, dan internet (user tidak perlu membuka web ping test buat test karena otomatis dari sini yang konek secara background ke web/host stabil dan memberikan result real seperti Kbps KBps Mbps MBps etc).

d. dropshelf

fitur ini akan bertindak sebagai keranjang untuk file yang ingin disave seperti gambar, doc, zip atau apapun tetapi user tidak mau mendownload atau copy paste dan ingin disimpan nanti tetapi ga mau ribet, dia akan tetap ada sampai dia dihapus manual atau di setting.

e. voice-to-text

fitur ini akan menjadi alternatif dari windows +h dimana ia akan secara live langsung mengetik input dari suara yang terdengar jika cursor input sedang menyala atau ada indicator untuk mengetik, dengan bahasa yang akan disetting di settings (english atau indonesia).

f. screen record

fitur ini akan menjadi alternatif dari windows + g shortcut, merekam layar secara penuh atau memilih tab salah satu aplikasi yang aktif yang ingin di rekam, input suara bisa di setting apakah aplikasi/windows yang direkam masuk juga suaranya dan juga bisa setting suara dari mic apa direkam atau tidak.

g. zoom in out

fitur ini akan menjadi alternatif dari shortcut windows dan -/+ (masih dipertimbangkan apa perlu/tidak).

h. lyrics modal

Menampilkan widget lirik real-time yang otomatis tersinkronisasi dengan lagu yang sedang diputar di Spotify, YouTube/browser, Apple Music, atau media player lain di Windows.

Detail Fitur: Lyrics PiP Widget (500×150 px)

- Spesifikasi Layout & Visual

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

- Mekanisme Teknis


| Aspek                        | Aksi / Mekanisme                                                                                                                                                                                                             | Deskripsi                                                                                                                                                                                                                                         |
| :----------------------------- | :----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | :-------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Gaya Picture-in-Picture**  | Borderless window, drag bebas di area kosong, *edge clamping*, simpan posisi terakhir                                                                                                                                        | Dapat dipindahkan ke posisi mana saja di layar (termasuk lintas monitor) seperti PiP Google Meet, tertahan di tepi layar agar tidak hilang keluar monitor, dan mengingat posisi terakhir.                                                         |
| **Deteksi Lagu & Album Art** | Windows **GSMTC** (`GlobalSystemMediaTransportControlsSessionManager`) + **WIC** + interpolasi timestamp lokal                                                                                                               | Mendeteksi judul, artis, thumbnail/album art, status *Play/Pause*, durasi, dan posisi detik secara universal tanpa login/API key. Posisi waktu dihitung halus secara lokal dan otomatis sinkron ulang saat user *seek*, *pause*, atau ganti lagu. |
| **Kontrol Media & Volume**   | GSMTC (`TryTogglePlayPauseAsync`, `TrySkipPreviousAsync`, `TrySkipNextAsync`, `TryChangeShuffleActiveAsync`, `TryChangeAutoRepeatModeAsync`, `TryChangePlaybackPositionAsync`) + **Core Audio API** (`IAudioEndpointVolume`) | Mengendalikan playback langsung dari widget (tombol Shuffle/Repeat otomatis redup jika player aktif tidak mendukungnya di GSMTC) serta slider volume vertikal real-time.                                                                          |
| **Sumber & Cache Lirik**     | HTTP GET via **WinHTTP** ke API publik **LRCLIB** (`syncedLyrics` `.lrc`, fallback `plainLyrics`) + cache lokal di `%LOCALAPPDATA%`                                                                                          | Mengambil lirik tersinkronisasi waktu secara otomatis tanpa membebani ukuran `.exe`, lalu menyimpannya di cache lokal agar pemutaran ulang langsung tampil instan.                                                                                |

i. settings

fitur ini akan menjadi pusat untuk settingan/pengaturan dari semua fitur yang terdapat didalam projek ini, dimana settingan yang ada untuk setiap fitur adalah sebagai berikut.

* floating button / tampilan

  - theme / appearance: system (default) / dark / light
  - orb size: kecil / sedang (48px, default) / besar
  - idle opacity: transparansi saat tidak disentuh (misal 30%–100%)
  - snap-to-edge: on/off (otomatis nempel pinggir layar)
  - liquid glass effect: on/off
  - transparency: slider

* screenshot

  - toggle: on/off
  - types: default (fullscreen), snap bagian yang ingin saja, mark, fullpage (jika tidak ada scrollbar maka fullscreen), ask
  - location: pemilih lokasi untuk auto save screenshot yang telah di ambil
  - notification: aktifkan notifikasi/tidak jika screenshot berhasil

* clipboard

  - toggle: on/off
  - history: 5 (default), 10, 15, 20 copy an terakhir
  - safe paste confirmation: on/off
  - max file size: batas ukuran file untuk history clipboard
  - keep after shutdown
  - clear clipboard: untuk menghapus semua history copy yang pernah dilakukan
  - notification: on/off

* performance (grafik ram, cpu, hardware lain)

  - toggle: on/off
  - refresh interval: 1s / 2s / 5s
  - internet speed unit: Mbps / MB/s
  - ping host & auto ping: on/off (default 1.1.1.1 / 8.8.8.8)
  - Memory
  - Graphics
  - Processor
  - Internet
  - Disk
  - Top Application
  - notification: on/off

* dropshelf temporary

  - toggle: on/off
  - file type: default all selama bisa di drag n drop, custom (pilih tipe)
  - file size: default(max 5mb)
  - jumlah file yang bisa disimpan: default(5, max 8)
  - clear dropshelf
  - keep after shutdown
  - notification: on/off

* voice-to-text auto insert in cursor latest position if its on input bar

  - toggle: on/off
  - engine: Vosk (offline, gratis, on-demand ~40 MB per bahasa)
  - language: english or indonesia
  - microphone input device: pilih perangkat mic aktif
  - model manager: download / hapus model bahasa (EN & ID)
  - notification: on/off

* screen record

  - toggle: on/off
  - location: tempat buat save screen record
  - fps: default(follow default device fps)
  - compressed size? (video quality / bitrate: low / medium / high)
  - record system/app audio: on/off
  - record microphone: on/off + pilih perangkat mic
  - notification: on/off (notifikasi saat rekaman selesai tersimpan)

* zoom in-out

  - toggle: on/off
  - to-be-matureplanned
  - notification: on/off

* lyrics modal from any song/audio player even its a custom mp3 recorded

  - toggle: on/off
  - mode: auto (Windows GSMTC + LRCLIB + .lrc lokal, tanpa AI; kontrol media termasuk Spotify Web)
  - display lyrics
  - display icons
  - display audio length
  - display slider
  - display artist
  - display playback controls: on/off
  - volume slider mode: system volume / active player volume
  - lock position / click-through: on/off
  - clear lyrics cache
  - notification: on/off

* settings

  - allow access as administrator (required buat beberapa fitur; checkbox wajib saat instalasi)
  - enable assistive touch ?
  - allow auto-start when windows turned on ? (required; via Task Scheduler elevated agar tanpa UAC berulang)
  - notifications: master toggle on/off (mengatur seluruh notifikasi aplikasi; jika off, semua notifikasi per fitur ikut nonaktif)
  - reset settings to default
  - about / version / check for updates
  - uninstall
