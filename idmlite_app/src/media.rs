use crate::http::{input, output};
use regex::Regex;
use std::{
    collections::VecDeque,
    ffi::c_char,
    sync::{LazyLock, Mutex},
    time::Instant,
};
use url::Url;

fn direct(raw: &str) -> Option<String> {
    let mut url = Url::parse(raw).ok()?;
    let host = url.host_str()?;
    let matches = |s: &str| host == s || host.strip_suffix(s).is_some_and(|p| p.ends_with('.'));
    if matches("dropbox.com") {
        let params: Vec<_> = url
            .query_pairs()
            .filter(|(k, _)| !k.eq_ignore_ascii_case("dl"))
            .map(|(k, v)| (k.into_owned(), v.into_owned()))
            .collect();
        url.query_pairs_mut()
            .clear()
            .extend_pairs(params)
            .append_pair("dl", "1");
        return Some(url.to_string());
    }
    if matches("pixeldrain.com") {
        let mut parts = url.path_segments()?;
        if !matches!(parts.next()?, "u" | "file") {
            return None;
        }
        let id = parts.next()?;
        if (4..=32).contains(&id.len())
            && id
                .bytes()
                .all(|c| c.is_ascii_alphanumeric() || c == b'_' || c == b'-')
        {
            return Some(format!("https://pixeldrain.com/api/file/{id}?download"));
        }
    }
    None
}

fn mediafire(html: &str) -> Option<String> {
    static TAG: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?i)<a\b[^>]*>").unwrap());
    static HREF: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r#"(?i)\bhref\s*=\s*["']([^"']+)["']"#).unwrap());
    static HOST: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"^download[\w-]*\.mediafire\.com$").unwrap());
    for tag in TAG.find_iter(html) {
        let Some(m) = HREF.captures(tag.as_str()) else {
            continue;
        };
        let mut raw = m[1].replace("&amp;", "&");
        if raw.starts_with("//") {
            raw.insert_str(0, "https:")
        }
        if let Ok(uri) = Url::parse(&raw)
            && matches!(uri.scheme(), "http" | "https")
            && HOST.is_match(uri.host_str().unwrap_or_default())
        {
            return Some(raw);
        }
    }
    None
}

#[unsafe(no_mangle)]
unsafe extern "C" fn resolve_link(raw: *const c_char, html: i32) -> *mut c_char {
    let text = unsafe { input(raw) };
    output(
        if html == 0 {
            direct(text)
        } else {
            mediafire(text)
        }
        .unwrap_or_default(),
    )
}

#[repr(C)]
#[derive(Default)]
struct Progress {
    kind: i32,
    eta: i32,
    total: i64,
    speed: i64,
    percent: f64,
}
fn parse(line: &str) -> Progress {
    if line.contains("[Merger]") || line.contains("Merging formats") {
        return Progress {
            kind: 2,
            ..Default::default()
        };
    }
    static RE: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"(?i)\[download\]\s+([0-9.]+)%\s+of\s+~?\s*([0-9.]+)\s*([a-z]+)(?:\s+at\s+([0-9.]+)\s*([a-z]+)/s)?(?:\s+ETA\s+([0-9:]+))?").unwrap()
    });
    let Some(m) = RE.captures(line) else {
        return Progress::default();
    };
    let bytes = |v: &str, u: &str| {
        let multiplier = match u.to_ascii_uppercase().as_str() {
            "KIB" | "KB" => 1024.,
            "MIB" | "MB" => 1048576.,
            "GIB" | "GB" => 1073741824.,
            _ => 1.,
        };
        (v.parse::<f64>().unwrap_or_default() * multiplier) as i64
    };
    let eta = m
        .get(6)
        .and_then(|t| {
            t.as_str()
                .split(':')
                .try_fold(0i32, |a, n| a.checked_mul(60)?.checked_add(n.parse().ok()?))
        })
        .unwrap_or(-1);
    Progress {
        kind: 1,
        eta,
        total: bytes(&m[2], &m[3]),
        speed: if m.get(4).is_some() {
            bytes(&m[4], &m[5])
        } else {
            -1
        },
        percent: m[1].parse::<f64>().unwrap_or_default().clamp(0., 100.),
    }
}
#[unsafe(no_mangle)]
unsafe extern "C" fn yt_progress(line: *const c_char) -> Progress {
    parse(unsafe { input(line) })
}

struct Monitor {
    samples: VecDeque<(Instant, i64)>,
    last: Instant,
    retries: u32,
}
#[unsafe(no_mangle)]
extern "C" fn torrent_new() -> *mut Mutex<Monitor> {
    Box::into_raw(Box::new(Mutex::new(Monitor {
        samples: VecDeque::new(),
        last: Instant::now(),
        retries: 0,
    })))
}
#[unsafe(no_mangle)]
unsafe extern "C" fn torrent_drop(m: *mut Mutex<Monitor>) {
    drop(unsafe { Box::from_raw(m) })
}
#[unsafe(no_mangle)]
extern "C" fn torrent_sample(m: &Mutex<Monitor>, bytes: i64, mode: i32) -> f64 {
    let Ok(mut m) = m.lock() else { return 0. };
    let now = Instant::now();
    if mode == 3 {
        if m.retries >= 3 || m.last.elapsed().as_secs() < 55 * u64::from(m.retries + 1) {
            return 0.;
        }
        m.retries += 1;
        return 1.;
    }
    if mode != 0 {
        m.samples.clear();
        m.last = now;
        if mode == 1 {
            m.retries = 0
        }
    }
    if m.samples.back().is_some_and(|(_, b)| *b != bytes) {
        m.last = now;
        m.retries = 0
    }
    m.samples.push_back((now, bytes));
    while m.samples.len() > 1 && m.samples[0].0.elapsed().as_secs_f64() > 6. {
        m.samples.pop_front();
    }
    let (first, initial) = m.samples[0];
    let delta = now.duration_since(first).as_secs_f64();
    if delta > 0. {
        bytes.saturating_sub(initial).max(0) as f64 / delta
    } else {
        0.
    }
}

#[unsafe(no_mangle)]
unsafe extern "C" fn player_kind(raw: *const c_char) -> i32 {
    let url = unsafe { input(raw) }.to_ascii_lowercase();
    let has = |parts: &[&str]| parts.iter().any(|p| url.contains(p));
    let generic = has(&[
        "vimeo.com/",
        "dailymotion.com/",
        "dai.ly/",
        "twitch.tv/",
        "kick.com/",
        "streamable.com/",
        "rumble.com/",
        "bilibili.com/",
        "ok.ru/video",
        "vk.com/video",
    ]);
    let dedicated = has(&[
        "youtube.com",
        "youtu.be",
        "instagram.com",
        "tiktok.com",
        "twitter.com",
        "x.com",
    ]);
    let direct = has(&[
        ".m3u8",
        ".mpd",
        ".mp4",
        ".webm",
        ".mkv",
        ".flv",
        ".mov",
        "/videoplayback",
        "/stream/",
        "player",
    ]);
    i32::from(generic) | (i32::from(!dedicated && (direct || generic)) << 1)
}

#[derive(serde::Deserialize)]
struct Envelope<'a> {
    #[serde(default = "default_action", borrow)]
    action: std::borrow::Cow<'a, str>,
}

fn default_action() -> std::borrow::Cow<'static, str> {
    "download".into()
}

// Borrow the UTF-8 action directly and skip cookies, URLs and preview data.
#[unsafe(no_mangle)]
unsafe extern "C" fn native_action(raw: *const u8, length: i32) -> i32 {
    if raw.is_null() || !(1..=1048576).contains(&length) {
        return 0;
    }
    let data = unsafe { std::slice::from_raw_parts(raw, length as usize) };
    if data.iter().find(|b| !b.is_ascii_whitespace()) != Some(&b'{') {
        return 0;
    }
    let Ok(msg) = serde_json::from_slice::<Envelope>(data) else {
        return 0;
    };
    match msg.action.as_ref() {
        "download" => 1,
        "preview" => 2,
        "checkStatus" => 3,
        _ => 0,
    }
}

#[unsafe(no_mangle)]
unsafe extern "C" fn yt_failure(raw: *const c_char) -> *mut c_char {
    let message = unsafe { input(raw) }.to_ascii_lowercase();
    let has = |terms: &[&str]| terms.iter().any(|s| message.contains(s));
    let reason = if has(&["unsupported url"]) {
        "unsupported"
    } else if has(&["private video", "this video is private", "private account"]) {
        "private"
    } else if has(&["age-restricted", "confirm your age", "age restriction"]) {
        "age"
    } else if has(&[
        "not available in your country",
        "geo restricted",
        "geo-restricted",
        "geographic restriction",
    ]) {
        "region"
    } else if has(&["http error 429", "too many requests", "rate limit"]) {
        "rate_limit"
    } else if has(&[
        "login required",
        "sign in",
        "log in",
        "authentication required",
    ]) {
        "login"
    } else if has(&["certificate_verify_failed", "ssl", "tls"]) {
        "tls"
    } else if has(&[
        "timed out",
        "timeout",
        "connection reset",
        "connection refused",
        "http error 5",
    ]) {
        "network"
    } else if has(&["expired", "http error 410"]) {
        "expired"
    } else if has(&["http error 403", "forbidden"]) {
        "forbidden"
    } else if has(&["ffmpeg"]) && has(&["not found", "not installed"]) {
        "ffmpeg_missing"
    } else if has(&[
        "requested format is not available",
        "no video formats found",
    ]) {
        "format"
    } else if has(&[
        "video unavailable",
        "not available",
        "has been removed",
        "http error 404",
    ]) {
        "unavailable"
    } else if has(&["outdated", "update yt-dlp"]) {
        "outdated"
    } else {
        "extractor"
    };
    output(reason.to_owned())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn browser_contract() {
        for (json, expected) in [
            (r#"{"action":"download"}"#, 1),
            (r#"{"action":"preview"}"#, 2),
            (r#"{"action":"checkStatus"}"#, 3),
            (r#"{"action":"getAuth"}"#, 0),
            ("{}", 1),
            ("[]", 0),
        ] {
            let data = std::ffi::CString::new(json).unwrap();
            assert_eq!(
                unsafe { native_action(data.as_ptr().cast(), json.len() as i32) },
                expected
            );
        }
    }
    #[test]
    fn retry_budget() {
        let sample = Mutex::new(Monitor {
            samples: VecDeque::new(),
            last: Instant::now(),
            retries: 0,
        });
        torrent_sample(&sample, 10, 1);
        for i in 0..4 {
            sample.lock().unwrap().last = Instant::now() - std::time::Duration::from_secs(500);
            assert_eq!(torrent_sample(&sample, 0, 3), if i < 3 { 1. } else { 0. });
        }
        torrent_sample(&sample, 20, 0);
        assert_eq!(sample.lock().unwrap().retries, 0);
    }
    #[test]
    fn links() {
        assert_eq!(
            direct("https://www.dropbox.com/s/a?dl=0&k=b").unwrap(),
            "https://www.dropbox.com/s/a?k=b&dl=1"
        );
        assert!(direct("https://fakepixeldrain.com/u/abcd").is_none());
        assert!(mediafire("<a href='https://download.mediafire.com.fake/x'>").is_none());
    }
    #[test]
    fn progress() {
        let p = parse("[download]  37.5% of ~ 1.50MiB at 2.0KiB/s ETA 01:03");
        assert_eq!(
            (p.total, p.speed, p.eta, p.percent),
            (1572864, 2048, 63, 37.5)
        );
    }
}
