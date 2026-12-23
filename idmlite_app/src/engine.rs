use crate::http::{input, output};
use std::ffi::c_char;
use url::Url;

fn domain(host: &str, name: &str) -> bool {
    host == name
        || host
            .strip_suffix(name)
            .is_some_and(|prefix| prefix.ends_with('.'))
}

const YT: i32 = 1;
const FB: i32 = 2;
const IG: i32 = 4;
const TT: i32 = 8;
const X: i32 = 16;

// Low bits identify a page. High bits identify compatible CDN providers.
fn classify(raw: &str) -> i32 {
    let Ok(url) = Url::parse(raw) else { return 0 };
    if !matches!(url.scheme(), "http" | "https") {
        return 0;
    }
    let h = url.host_str().unwrap_or_default();
    let host = |name| domain(h, name);
    let p = url.path().to_ascii_lowercase();
    let starts = |paths: &[&str]| paths.iter().any(|s| p.starts_with(s));
    if host("youtu.be") && p.len() > 1
        || host("youtube.com") && (p == "/watch" || starts(&["/shorts/", "/embed/", "/live/"]))
    {
        return YT;
    }
    if host("instagram.com")
        && ["/p/", "/reel/", "/reels/", "/tv/"]
            .iter()
            .any(|s| p.contains(s))
    {
        return IG;
    }
    if host("fb.watch")
        || host("facebook.com")
            && (p.contains("/videos/")
                || starts(&["/reel/", "/reels/", "/watch", "/share/v/", "/share/r/"]))
    {
        return FB;
    }
    if (host("x.com") || host("twitter.com")) && p.contains("/status/") {
        return X;
    }
    if host("tiktok.com") {
        return TT;
    }
    let cdn = if host("googlevideo.com") {
        YT
    } else if host("fbcdn.net") {
        FB | IG
    } else if host("cdninstagram.com") {
        IG
    } else if [
        "tiktokcdn.com",
        "tiktokcdn-us.com",
        "tiktokcdn-eu.com",
        "ibytedtos.com",
        "byteoversea.com",
    ]
    .into_iter()
    .any(host)
    {
        TT
    } else if host("twimg.com") {
        X
    } else {
        0
    };
    cdn << 8
}

#[unsafe(no_mangle)]
unsafe extern "C" fn media_kind(url: *const c_char) -> i32 {
    classify(unsafe { input(url) })
}

#[unsafe(no_mangle)]
unsafe extern "C" fn recover_page(url: *const c_char, referer: *const c_char) -> i32 {
    let cdn = classify(unsafe { input(url) }) >> 8;
    let page = classify(unsafe { input(referer) });
    i32::from(cdn & page & (YT | IG | FB | TT) != 0)
}

#[unsafe(no_mangle)]
unsafe extern "C" fn video(url: *const c_char, ext: *const c_char) -> i32 {
    let url = unsafe { input(url) }.to_ascii_lowercase();
    let ext = unsafe { input(ext) };
    i32::from(
        matches!(
            ext,
            ".mp4" | ".webm" | ".mkv" | ".flv" | ".avi" | ".mov" | ".wmv" | ".m4v" | ".ts" | ".3gp"
        ) || [
            "googlevideo.com",
            "twimg.com",
            "tiktokcdn.com",
            "cdninstagram.com",
            "fbcdn.net",
            "video.",
            "/video/",
            "videoplayback",
        ]
        .iter()
        .any(|s| url.contains(s)),
    )
}

fn playlist(text: &str, master: bool) -> Vec<&str> {
    let mut result = vec![];
    let mut init = None;
    let mut bandwidth = None;
    let mut best = None;
    for line in text.lines().map(str::trim).filter(|s| !s.is_empty()) {
        if master {
            if let Some(attrs) = line.strip_prefix("#EXT-X-STREAM-INF:") {
                let mut resolution = (0u64, 0u64);
                let mut rate = 0;
                for attr in attrs.split(',').map(str::trim) {
                    if let Some(v) = attr.strip_prefix("BANDWIDTH=") {
                        rate = v.parse::<u64>().unwrap_or(0);
                    }
                    if let Some((w, h)) = attr
                        .strip_prefix("RESOLUTION=")
                        .and_then(|v| v.split_once('x'))
                        && let (Ok(w), Ok(h)) = (w.parse::<u32>(), h.parse::<u32>())
                    {
                        resolution = (u64::from(w.min(h)), u64::from(w) * u64::from(h));
                    }
                }
                bandwidth = Some((resolution, rate));
            } else if !line.starts_with('#')
                && let Some(rate) = bandwidth.take()
                && best.is_none_or(|old| rate > old)
            {
                best = Some(rate);
                result.clear();
                result.push(line);
            }
        } else if line.to_ascii_uppercase().starts_with("#EXT-X-MAP:") {
            if let Some((_, rest)) = line.split_once("URI=\"")
                && let Some((uri, _)) = rest.split_once('"')
            {
                init = Some(uri)
            }
        } else if !line.starts_with('#') {
            result.push(line)
        }
    }
    if let Some(uri) = init {
        result.insert(0, uri)
    }
    result
}

#[unsafe(no_mangle)]
unsafe extern "C" fn hls_parse(text: *const c_char, master: i32) -> *mut c_char {
    output(serde_json::json!(playlist(unsafe { input(text) }, master != 0)).to_string())
}

#[unsafe(no_mangle)]
extern "C" fn segment_plan(size: i64, connections: i32) -> *mut c_char {
    let size = size.max(1);
    let minimum = if size >= 65536 { 2 } else { 1 };
    let count = i64::from(connections.clamp(1, 32)).min(((size - 1) / 262144 + 1).max(minimum));
    let ends: Vec<_> = (1..=count)
        .map(|i| i * (size / count) + i.min(size % count) - 1)
        .collect();
    output(serde_json::json!(ends).to_string())
}

#[unsafe(no_mangle)]
extern "C" fn reserve_tokens(balance: f64, seconds: f64, limit: i64, count: i32) -> f64 {
    let rate = limit as f64;
    (balance + seconds * rate).min(rate / 4.) - count as f64
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn providers() {
        assert_eq!(classify("https://www.youtube.com/watch?v=x"), YT);
        assert_eq!(classify("https://notyoutube.com/watch"), 0);
        assert_eq!(classify("https://www.instagram.com.evil.invalid/p/x"), 0);
        assert_eq!(classify("https://foo.fbcdn.net/a"), (FB | IG) << 8);
        assert_eq!(classify("https://x.com/ab/status/123"), X);
    }
    #[test]
    fn streams() {
        assert_eq!(
            playlist(
                "#EXT-X-STREAM-INF:BANDWIDTH=8000000,RESOLUTION=1920x1080\nlow\n#EXT-X-STREAM-INF:BANDWIDTH=6000000,RESOLUTION=3840x2160\nhigh",
                true
            ),
            ["high"]
        );
        assert_eq!(
            playlist(
                "#EXT-X-STREAM-INF:BANDWIDTH=10\na\n#EXT-X-STREAM-INF:AVERAGE-BANDWIDTH=1,BANDWIDTH=30\nb\n",
                true
            ),
            ["b"]
        );
        assert_eq!(
            playlist(
                "#EXTM3U\r\n#EXT-X-MAP:URI=\"init.mp4\"\r\na.ts\r\nb.ts",
                false
            ),
            ["init.mp4", "a.ts", "b.ts"]
        );
    }
}
