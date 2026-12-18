# IDMLite - Fast and Easy Download Manager

IDMLite is an open-source desktop application that allows you to easily and quickly download videos, music, and files from the internet.

## v1.0.4

The native Rust library handles HTTP transport (including resolver requests), byte ranges, rate calculations, HLS playlist selection, social page and CDN matching, link extraction, native action validation, torrent monitoring and WPF display policies. The extension loads the Rust capture module as WebAssembly. The social worker uses Rust for YouTube metadata and public MP4 transfers, with yt-dlp for signed stream metadata and FFmpeg for muxing. The release no longer builds or loads Dart.

WPF and the C# host manage the UI, queue, file writes, checkpoints, scoped cookies, redirects, provider-specific workflows and IPC. MonoTorrent handles peer transfers. Authenticated, audio-only and fallback jobs can still use yt-dlp. The browser API bindings and page integration use JavaScript.

Build on Windows x64 with the MSVC Rust toolchain, the wasm32-unknown-unknown target and Visual Studio C++ build tools. Run `scripts/build.ps1` followed by `installer/build_installer.ps1`. Cargo builds `idmlite_app.dll` and `idm_social_engine.exe` when the core project builds. Regenerate `extension/capture.js` with `scripts/build_capture.ps1` after changes to `idmlite_app/capture.rs`.

## Key Features

- Multi-connection downloads keep the total number of parts within the configured limit
- Archives go to the configured Compressed folder by default
- Resumes paused or broken downloads without data loss
- Single-click video capture and download from platforms like YouTube, TikTok, Instagram, and Twitter (X)
- Automatic download interception from web browsers directly to IDMLite
- User-friendly interface with light and dark theme options
- Lightweight, clean design that does not slow down your computer

## Installation

- Download the Windows installer attached to the release you want to install.
- Run the setup file and follow the on-screen instructions to complete the installation.
- Reload the unpacked browser extension after updating. The browser and desktop app use a Windows user-scoped native connection.

## Browser Extension Installation

The IDMLite browser extension is not hosted on any official web store (Chrome Web Store, Edge Add-ons, etc.). Follow these steps to install it manually:

- Open your browser extension management page (chrome://extensions for Chrome, edge://extensions for Edge).
- Enable "Developer mode" in the top-right corner.
- Click the "Load unpacked" button in the top-left area.
- Navigate to the program installation folder (default: C:\Program Files\IDMLite\extension) and select the "extension" folder.
- Once installed, the download button will appear automatically on pages with playable media.

## v1.0.3

- BitTorrent supports file selection, a peer view, and resuming saved transfers after restarting IDMLite.
- Set a per-download speed limit from the progress window or the main list.
- In-progress transfers use numbered temporary names. Completed downloads use the original filename and format.
- Executable packages and documents go to their configured Programs and Documents folders.

## Installer verification

Compare the installer SHA-256 with the checksum in the matching GitHub release.

---

# IDMLite - Hızlı ve Kolay Dosya İndirme Yöneticisi

IDMLite, internet üzerindeki video, müzik ve dosyaları bilgisayarınıza yüksek hızda ve kolayca indirmenizi sağlayan açık kaynaklı bir masaüstü uygulamasıdır.

## Temel Özellikler

- Çok bağlantılı indirmelerde toplam parça sayısı ayarlanan sınır içinde kalır
- Arşivler varsayılan olarak ayarlardaki Compressed klasörüne kaydedilir
- Yarım kalan veya bağlantısı kopan indirmeleri veri kaybı olmadan kaldığı yerden devam ettirme
- YouTube, TikTok, Instagram, Twitter (X) gibi sitelerden tek tıkla video yakalama ve indirme
- Web tarayıcılarındaki normal indirmeleri otomatik yakalayıp IDMLite üzerinden başlatma
- Açık ve koyu tema seçenekleriyle gözü yormayan kullanıcı dostu arayüz
- Sistemi yormayan hafif ve sade çalışma yapısı

## Kurulum

- Kurmak istediğiniz sürümün Windows kurucusunu Releases (Sürümler) bölümünden indirin.
- Kurulum dosyasını çalıştırıp ekrandaki yönergeleri takip ederek programı kurun.
- Güncellemeden sonra paketlenmemiş tarayıcı uzantısını yeniden yükleyin. Tarayıcı ve masaüstü uygulaması Windows kullanıcısına özel yerel bağlantıyı kullanır.

## Tarayıcı Uzantısı Kurulumu

IDMLite tarayıcı uzantısı herhangi bir resmi web uzantı mağazasında (Chrome Web Mağazası vb.) yayınlanmamaktadır. Uzantıyı tarayıcınıza eklemek için aşağıdaki adımları uygulayın:

- Tarayıcınızın adres satırına chrome://extensions (Edge için edge://extensions) yazıp Enter tuşuna basın.
- Sayfanın sağ üst köşesinde bulunan "Geliştirici modu" seçeneğini açın.
- Sol üstte açılan "Paketlenmemiş öğe yükle" butonuna tıklayın.
- Programın kurulu olduğu dosya konumuna gidin (Varsayılan konum: C:\Program Files\IDMLite\extension) ve "extension" klasörünü seçin.
- Yükleme tamamlandıktan sonra video izlediğiniz sayfalarda indirme butonu otomatik olarak görünecektir.

## v1.0.3

- BitTorrent indirmelerinde dosya seçimi, eş listesi ve uygulamayı kapatıp açtıktan sonra devam ettirme desteği var.
- Hız sınırı, her indirme için ilerleme penceresinden veya ana listeden ayarlanabilir.
- İndirmeler numaralı geçici adlarla başlar, tamamlandığında asıl dosya adı ve biçimi kullanılır.
- Çalıştırılabilir paketler ve belgeler ayarlardaki Programs ve Documents klasörlerine kaydedilir.

## Kurulum dosyası doğrulaması

Kurulum dosyasının SHA-256 değerini ilgili GitHub sürümündeki doğrulama dosyasıyla karşılaştırın.
