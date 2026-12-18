namespace IDMLite.Core.Services;

public static class YtDlpFailure
{
    public static string Classify(string? output) => RustEngine.ClassifyFailure(output ?? "");

    public static string Message(string category) => category switch
    {
        "unsupported" => "Bu bağlantı yt-dlp tarafından desteklenmiyor.",
        "private" => "Video özel veya hesabınızın erişim izni yok.",
        "age" => "Video yaş doğrulaması gerektiriyor.",
        "region" => "Video bulunduğunuz bölgede sunulmuyor.",
        "rate_limit" => "Platform istek sınırına ulaştı. Daha sonra tekrar deneyin.",
        "login" => "Video için geçerli bir tarayıcı oturumu gerekiyor.",
        "tls" => "Platformla güvenli bağlantı kurulamadı.",
        "network" => "Platforma bağlanırken ağ hatası oluştu.",
        "expired" => "Medya bağlantısının süresi doldu. Videonun sayfasından yeniden deneyin.",
        "forbidden" => "Platform medya erişimini reddetti (HTTP 403).",
        "ffmpeg_missing" => "Videoyu hazırlamak için FFmpeg gerekiyor.",
        "format" => "İstenen medya biçimi platformda bulunamadı.",
        "unavailable" => "Video kaldırılmış veya şu anda kullanılamıyor.",
        "outdated" => "yt-dlp bu platform için güncelleme gerektiriyor.",
        _ => "yt-dlp medya bilgilerini çıkaramadı."
    };
}
