# Surface Keyboard

Keyboard layar penuh + touchpad virtual untuk Windows (WPF, .NET 8).
Dibuat untuk Surface Pro 7 yang touchscreen bagian atasnya mati: aplikasi menempel di
**seperempat bawah layar**, selebar layar (tinggi bisa diubah dengan tombol "Tinggi ▲/▼").

## Fitur
- Keyboard lengkap: Esc, F1–F12, PrtSc/ScrLk/Pause, Ins/Del/Home/End/PgUp/PgDn, panah,
  baris angka, QWERTY, Caps, Shift, Ctrl, Win, Alt, Menu, Space, dan Numpad (opsional).
- Modifier "lengket": ketuk **Shift/Ctrl/Alt** sekali = aktif untuk satu ketikan berikutnya,
  ketuk dua kali = terkunci, ketuk tiga kali = mati. Shortcut seperti Ctrl+C = ketuk `Ctrl`, lalu `C`.
- **Win**: ketuk sekali = aktif (mis. lalu `E` untuk Win+E), ketuk lagi tanpa tombol lain = buka Start.
- Tahan tombol = auto-repeat (Backspace, panah, huruf, dll).
- Tombol media di toolbar: Vol −, Vol +, Mute, dan Cerah −/+ (kecerahan layar internal, langkah 10%;
  tidak berlaku untuk monitor eksternal).
- Tidak mencuri fokus dari aplikasi yang sedang aktif.
- Touchpad:
  - 1 jari geser = gerakkan kursor
  - geser 1 jari = gerakkan kursor
  - geser 2 jari = scroll (vertikal & horizontal); arah diatur lewat tombol "Scroll: Alami/Klasik"
  - ketuk dua kali cepat = pilih (satu klik kiri) pada item di bawah kursor; ketukan tunggal diabaikan
  - ketuk dua kali, ketukan kedua **ditahan lalu digeser** = blok teks (mis. di Word) atau seret file
  - tombol Klik Kiri / Klik Kanan di bawah touchpad (bisa ditahan untuk drag)

## Build lokal
```
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```
Hasil: `publish/SurfaceKeyboard.exe`

## Build otomatis di GitHub
1. Push proyek ini ke repo GitHub (branch `main`).
2. Buka tab **Actions** → workflow **Build** → unduh artifact `SurfaceKeyboard-win-x64`.
3. Untuk membuat Release: `git tag v1.0.0 && git push origin v1.0.0`
   (file exe otomatis terlampir di halaman Releases).

## Catatan
- Layout tombol mengikuti QWERTY US; karakter akhir tergantung layout keyboard yang aktif di Windows.
- Aplikasi biasa tidak bisa mengetik ke jendela yang dijalankan **as Administrator**
  (batasan UIPI Windows). Jalankan Surface Keyboard dengan *Run as administrator* jika perlu.
- Ctrl+Alt+Del, layar kunci, dan prompt UAC tidak bisa dikendalikan oleh aplikasi biasa.
