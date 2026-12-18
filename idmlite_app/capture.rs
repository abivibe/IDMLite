// Compiled separately for the MV3 service worker. Only ASCII tokens are inspected.
#![no_std]
use core::panic::PanicInfo;
#[panic_handler]
fn panic(_: &PanicInfo) -> ! {
    core::arch::wasm32::unreachable()
}
const LIMIT: usize = 131072;
static mut BUFFER: [u8; LIMIT] = [0; LIMIT];
#[unsafe(no_mangle)]
pub extern "C" fn scratch() -> *mut u8 {
    core::ptr::addr_of_mut!(BUFFER).cast()
}

fn contains(s: &[u8], part: &[u8]) -> bool {
    s.windows(part.len()).any(|w| w.eq_ignore_ascii_case(part))
}

#[unsafe(no_mangle)]
pub extern "C" fn capture(url_len: usize, total: usize, audio: i32) -> i32 {
    if total > LIMIT || url_len > total || audio != 0 {
        return 0;
    }
    // JS writes ASCII URL followed by MIME type before calling this function.
    let data = unsafe { core::slice::from_raw_parts(scratch(), total) };
    let (url, mime) = data.split_at(url_len);
    let has = |s: &str| contains(url, s.as_bytes());
    if contains(mime, b"video/") || contains(mime, b"mpegurl") || contains(mime, b"dash+xml") {
        return 1;
    }
    let path = url
        .split(|b| *b == b'?' || *b == b'#')
        .next()
        .unwrap_or_default();
    if let Some(ext) = path.rsplit(|b| *b == b'.').next()
        && [
            ".mp4", ".m3u8", ".mpd", ".webm", ".mkv", ".flv", ".avi", ".mov",
        ]
        .iter()
        .any(|s| path.len() >= s.len() && ext.eq_ignore_ascii_case(&s.as_bytes()[1..]))
    {
        return 1;
    }
    if (has("cdninstagram.com") || has("fbcdn.net")) && (has(".mp4") || has("bytestart=")) {
        return 1;
    }
    if has("twimg.com") && (has(".mp4") || has(".m3u8")) {
        return 1;
    }
    i32::from(
        (has("mime_type=video") || has("/video/tos/"))
            && [
                "tiktokcdn.com",
                "webapp-prime.tiktok.com",
                "tiktok.com/aweme",
                "ibytedtos.com",
                "byteoversea.com",
                "tikcdn.io",
            ]
            .into_iter()
            .any(has),
    )
}

// Parse explicit resolution labels without sending signed URLs to another process.
#[unsafe(no_mangle)]
pub extern "C" fn resolution(n: usize) -> u32 {
    if n > LIMIT {
        return 0;
    }
    let url = unsafe { core::slice::from_raw_parts(scratch(), n) };
    let mut value = 0u32;
    let mut width = 0;
    for &b in url.iter().chain(core::iter::once(&0)) {
        if b.is_ascii_digit() {
            value = (value * 10 + u32::from(b - b'0')).min(100000);
            continue;
        }
        if (100..=16384).contains(&value) {
            if width > 0 {
                return width.min(value);
            }
            if matches!(b, b'p' | b'P') {
                return value;
            }
        }
        width = if matches!(b, b'x' | b'X') && (100..=16384).contains(&value) {
            value
        } else {
            0
        };
        value = 0;
    }
    0
}
