# IDMLite - Fast and Easy Download Manager

IDMLite is an open-source desktop application that allows you to easily and quickly download videos, music, and files from the internet.

## v1.0.4.3

After an upgrade, the main window displays the installed version’s GitHub release notes once. Background launches defer the dialog until the window is shown.

## v1.0.4.2

YouTube previews try Rust first. The yt-dlp fallback runs in a dedicated temporary folder. The extension caches the page preview for 30 minutes.

## v1.0.4.1

Parallel downloads resume stalled ranges and write only contiguous data to disk. Automatic speed control aims to leave about 10% of measured bandwidth available. The extension reconnects after desktop restarts. A startup guide replaces extension installation options.

### Architecture and build

- C# and WPF manage the interface, queue, recovery and browser messaging. MonoTorrent handles peer transfers.
- Rust handles HTTP transfers, byte ranges, HLS selection, link detection and YouTube downloads. The worker uses yt-dlp for signed stream metadata and FFmpeg to merge video and audio.
- JavaScript connects the browser APIs to the Rust capture module compiled to WebAssembly. Edit `idmlite_app/capture.rs` and regenerate `extension/capture.js` with `scripts/build_capture.ps1`.

For a Windows x64 build, install the Visual Studio C++ tools and Rust MSVC toolchain, then run `rustup target add wasm32-unknown-unknown`. The .NET build invokes Cargo to produce `idmlite_app.dll` and `idm_social_engine.exe`.

The release scripts expect .NET SDK 9.0.320 in `installer/toolchain/dotnet`, plus Node.js 24.22.1, yt-dlp, FFmpeg and FFprobe executables in `ui/`. Run `scripts/build.ps1` for tests and staging, then `installer/build_installer.ps1` for the installer. Use Inno Setup for packaging. The desktop app shows manual extension instructions each time you open its main window after launch.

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

## v1.0.4.3

Güncelleme sonrası ilk açılışta kurulan sürümün GitHub notları gösterilir. Uygulama arka planda başlarsa notlar ana pencere açılana kadar bekler.

## v1.0.4.2

YouTube önizlemelerinde önce Rust kullanılır. Gerektiğinde yt-dlp ayrı bir geçici klasörde çalışır. Eklenti aynı sayfanın önizlemesini 30 dakika saklar.

## v1.0.4.1

Paralel indirmelerde takılan parçalar kaldığı yerden devam eder. Dosya yalnızca sırasıyla yazılan veri kadar büyür. Otomatik hız denetimi ölçülen bant genişliğinin yaklaşık %10’unu diğer kullanımlara ayırmayı hedefler. Eklenti, uygulama yeniden açıldığında tekrar bağlanır. Açılıştaki rehber eklentinin nasıl kurulacağını gösterir.

### Mimari ve derleme

- C# ve WPF arayüzü, indirme kuyruğunu, kurtarma işlemlerini ve tarayıcı iletişimini yönetir. Eşler arası aktarımları MonoTorrent yürütür.
- Rust HTTP aktarımlarını, parça planlamasını, HLS seçimini, bağlantı algılamayı ve YouTube indirmelerini yönetir. İmzalı akış bilgileri için yt-dlp, görüntü ve sesi birleştirmek için FFmpeg kullanılır.
- JavaScript, tarayıcı API’lerini WebAssembly olarak derlenen Rust modülüne bağlar. Yakalama kurallarını `idmlite_app/capture.rs` içinde düzenleyip `scripts/build_capture.ps1` ile `extension/capture.js` dosyasını yeniden üretin.

Windows x64 için Visual Studio C++ araçlarını ve Rust MSVC araç zincirini kurun. Ardından `rustup target add wasm32-unknown-unknown` komutunu çalıştırın. .NET derlemesi Cargo üzerinden `idmlite_app.dll` ve `idm_social_engine.exe` dosyalarını üretir.

Sürüm betikleri `installer/toolchain/dotnet` altında .NET SDK 9.0.320, `ui/` altında Node.js 24.22.1, yt-dlp, FFmpeg ve FFprobe çalıştırılabilir dosyalarını arar. Testler ve paket hazırlığı için `scripts/build.ps1`, kurucu için `installer/build_installer.ps1` betiğini çalıştırın. Paketleme için Inno Setup gerekir. Uygulama her başlatıldığında ana pencere ilk kez açılırken eklenti kurulum rehberi gösterilir.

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
