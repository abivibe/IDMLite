use anyhow::{Context, Result, ensure};
use serde_json::json;
use std::{
    path::Path,
    time::{Duration, Instant},
};
use tokio::io::AsyncWriteExt;
use tydle::{Extract, Tydle, VideoId, YtStreamSource};
use url::Url;

fn youtube_id(raw: &str) -> Result<VideoId> {
    let u = Url::parse(raw)?;
    let h = u.host_str().unwrap_or_default();
    let short = h == "youtu.be" || h.ends_with(".youtu.be");
    ensure!(
        short || h == "youtube.com" || h.ends_with(".youtube.com"),
        "Not a YouTube URL"
    );
    let id = if !short && u.path() == "/watch" {
        u.query_pairs()
            .find(|(k, _)| k == "v")
            .context("missing video id")?
            .1
            .into_owned()
    } else {
        u.path()
            .trim_end_matches('/')
            .rsplit('/')
            .next()
            .unwrap_or_default()
            .to_owned()
    };
    VideoId::new(id)
}

fn resolution(width: u64, height: u64) -> u64 {
    if width == 0 {
        height
    } else {
        width.min(height)
    }
}

struct Track {
    url: Url,
    size: Option<u64>,
    width: u64,
    height: u64,
    audio: bool,
    bitrate: f64,
    agent: Option<String>,
}
struct Meter {
    start: Instant,
    last: Instant,
    bytes: u64,
    total: u64,
    rate: u64,
}
impl Meter {
    async fn advance(&mut self, n: u64) -> Result<()> {
        self.bytes += n;
        if self.rate > 0 {
            let target = Duration::try_from_secs_f64(self.bytes as f64 / self.rate as f64)?;
            if let Some(delay) = target.checked_sub(self.start.elapsed()) {
                tokio::time::sleep(delay).await
            }
        }
        if self.last.elapsed().as_millis() >= 250 || self.bytes == self.total {
            self.last = Instant::now();
            let pct = if self.total > 0 {
                100. * self.bytes as f64 / self.total as f64
            } else {
                0.
            };
            println!(
                "{}",
                json!({"type":"progress","downloadedBytes":self.bytes,"totalBytes":self.total,"speed":self.bytes as f64/self.start.elapsed().as_secs_f64().max(0.001),"percentage":pct})
            );
        }
        Ok(())
    }
}

async fn download(
    client: &reqwest::Client,
    track: &Track,
    path: &Path,
    meter: &mut Meter,
) -> Result<()> {
    let mut out = tokio::fs::File::create(path).await?;
    let mut pos = 0;
    loop {
        let mut request = client.get(track.url.clone());
        if let Some(ua) = &track.agent {
            request = request.header("User-Agent", ua);
        }
        if let Some(size) = track.size {
            request = request.header(
                "Range",
                format!("bytes={pos}-{}", (pos + 8 * 1024 * 1024).min(size) - 1),
            );
        }
        let mut resp = request.send().await?.error_for_status()?;
        let partial = resp.status() == 206;
        if partial {
            let range = resp
                .headers()
                .get("content-range")
                .context("missing range")?
                .to_str()?;
            ensure!(
                range.starts_with(&format!("bytes {pos}-")),
                "incorrect range"
            );
        } else {
            ensure!(pos == 0 && resp.status() == 200, "range ignored");
        }
        let start = pos;
        while let Some(packet) = resp.chunk().await? {
            out.write_all(&packet).await?;
            pos += packet.len() as u64;
            meter.advance(packet.len() as u64).await?;
        }
        ensure!(pos > start, "empty stream");
        if !partial || track.size.is_none_or(|n| pos >= n) {
            break;
        }
    }
    ensure!(track.size.is_none_or(|n| pos == n), "incomplete stream");
    out.flush().await?;
    Ok(())
}

async fn native_formats(id: &VideoId) -> Result<(String, Vec<Track>)> {
    let api = Tydle::new(Default::default())?;
    let manifest = api.get_manifest(id).await?;
    let title = api.get_video_info_from_manifest(&manifest).await?.title;
    let streams = api.get_streams_from_manifest(&manifest).await?.streams;
    let mut tracks = Vec::new();
    for s in streams {
        if s.has_drm {
            continue;
        }
        let YtStreamSource::URL(source) = s.source else {
            continue;
        };
        let Ok(url) = Url::parse(&source) else {
            continue;
        };
        if url.scheme() != "https"
            || !url
                .host_str()
                .is_some_and(|h| h.ends_with(".googlevideo.com"))
        {
            continue;
        }
        tracks.push(Track {
            url,
            size: s.file_size.filter(|n| *n > 0),
            width: s.width.unwrap_or_default(),
            height: s.height.unwrap_or_default(),
            audio: s.codec.acodec.is_some(),
            bitrate: s.tbr,
            agent: None,
        });
    }
    Ok((title, tracks))
}

// Use the installed extractor for signed stream metadata only. Rust owns
// the data requests, byte accounting, rate control and file publication.
async fn extract_formats(id: &VideoId, ffmpeg: &Path) -> Result<(String, Vec<Track>)> {
    let dir = ffmpeg.parent().context("tools")?;
    let mut args = tokio::process::Command::new(dir.join("yt-dlp.exe"));
    let scratch = tempfile::Builder::new().prefix("IDMLite-yt-").tempdir()?;
    args.env("TEMP", scratch.path()).env("TMP", scratch.path());
    args.args([
        "--ignore-config",
        "--no-plugin-dirs",
        "--no-playlist",
        "--force-ipv4",
        "--socket-timeout",
        "20",
        "--dump-single-json",
        "--no-warnings",
        "--js-runtimes",
    ])
    .arg(format!("node:{}", dir.join("node.exe").display()))
    .args([
        "--format-sort-force",
        "-S",
        "res,fps,proto:https,br",
        "-f",
        "bv*+ba/b",
        "--",
    ])
    .arg(format!("https://www.youtube.com/watch?v={}", id.as_str()))
    .kill_on_drop(true);
    #[cfg(windows)]
    args.creation_flags(0x08000000);
    let out = tokio::time::timeout(Duration::from_secs(40), args.output()).await??;
    ensure!(out.status.success(), "extractor failed");
    let info: serde_json::Value = serde_json::from_slice(&out.stdout)?;
    let formats = info["requested_formats"]
        .as_array()
        .map(Vec::as_slice)
        .unwrap_or_else(|| std::slice::from_ref(&info));
    let mut tracks = vec![];
    for f in formats {
        // HLS/DASH manifests require the full extractor, never save them as video.
        ensure!(f["protocol"] == "https", "manifest needs extractor");
        let url = Url::parse(f["url"].as_str().context("missing url")?)?;
        ensure!(
            url.scheme() == "https"
                && url
                    .host_str()
                    .is_some_and(|h| h.ends_with(".googlevideo.com"))
                && f["has_drm"] != true,
            "invalid stream"
        );
        tracks.push(Track {
            url,
            size: f["filesize"].as_u64().filter(|n| *n > 0),
            width: f["width"].as_u64().unwrap_or_default(),
            height: f["height"].as_u64().unwrap_or_default(),
            audio: f["acodec"].as_str().is_some_and(|codec| codec != "none"),
            bitrate: f["tbr"].as_f64().unwrap_or_default(),
            agent: f["http_headers"]["User-Agent"].as_str().map(str::to_owned),
        });
    }
    Ok((
        info["title"].as_str().unwrap_or_default().to_owned(),
        tracks,
    ))
}

async fn run() -> Result<()> {
    let args: Vec<_> = std::env::args().collect();
    if args.get(1).is_some_and(|s| s == "--version") {
        println!("IDMLite Rust {}", env!("CARGO_PKG_VERSION").replace('+', "."));
        return Ok(());
    }
    ensure!(args.len() >= 3, "missing arguments");
    let option = |flag: &str| {
        args.windows(2)
            .find(|pair| pair[0] == flag)
            .map(|p| p[1].as_str())
    };
    let id = youtube_id(&args[2])?;
    let (title, tracks) = if args[1] == "yt-download"
        && let Some(ffmpeg) = option("--ffmpeg")
    {
        extract_formats(&id, Path::new(ffmpeg)).await?
    } else {
        native_formats(&id).await?
    };
    let audio = tracks
        .iter()
        .filter(|s| s.height == 0 && s.audio)
        .max_by(|a, b| a.bitrate.total_cmp(&b.bitrate));
    let can_merge = option("--ffmpeg").is_some() || args[1] == "probe";
    let video = tracks
        .iter()
        .filter(|s| s.height > 0 && (s.audio || can_merge && audio.is_some()))
        .max_by_key(|s| {
            (
                resolution(s.width, s.height),
                s.width.saturating_mul(s.height),
                s.bitrate as u64,
                s.audio,
            )
        })
        .context("no playable MP4 stream")?;
    let audio = audio.filter(|_| !video.audio);
    let total = match audio {
        None => video.size,
        Some(a) => video.size.zip(a.size).and_then(|(x, y)| x.checked_add(y)),
    };
    if args[1] == "probe" {
        let name: String = title
            .chars()
            .map(|c| {
                if c.is_control() || "<>:\"/\\|?*".contains(c) {
                    '_'
                } else {
                    c
                }
            })
            .take(140)
            .collect();
        let filename = format!("{}.mp4", name.trim());
        let quality = format!("{}p", resolution(video.width, video.height));
        println!(
            "{}",
            json!({"success":true,"originalUrl":args[2],"directUrl":args[2],"title":title,"suggestedFileName":filename,"fileSize":total,"quality":quality,"provider":"Rust","streams":[{"streamType":"video","title":title,"format":"mp4","quality":quality,"url":args[2],"fileSize":total,"suggestedFileName":filename}]})
        );
        return Ok(());
    }
    ensure!(
        args[1] == "yt-download" && args.len() >= 4,
        "invalid operation"
    );
    let dest = Path::new(&args[3]);
    let temp = tempfile::tempdir_in(dest.parent().context("missing folder")?)?;
    let client = reqwest::Client::builder()
        .local_address(std::net::IpAddr::V4(std::net::Ipv4Addr::UNSPECIFIED))
        .redirect(reqwest::redirect::Policy::none())
        .read_timeout(Duration::from_secs(35))
        .build()?;
    let mut meter = Meter {
        start: Instant::now(),
        last: Instant::now(),
        total: total.unwrap_or(0),
        bytes: 0,
        rate: option("--limit-rate")
            .and_then(|s| s.parse().ok())
            .unwrap_or_default(),
    };
    let mut file = temp.path().join("video.mp4");
    download(&client, video, &file, &mut meter).await?;
    if let Some(audio) = audio {
        let sound = temp.path().join("audio.m4a");
        download(&client, audio, &sound, &mut meter).await?;
        let combined = temp.path().join("merged.mp4");
        let mut merge = tokio::process::Command::new(option("--ffmpeg").context("missing ffmpeg")?);
        #[cfg(windows)]
        merge.creation_flags(0x08000000);
        let status = merge
            .args(["-nostdin", "-loglevel", "error", "-i"])
            .arg(&file)
            .arg("-i")
            .arg(sound)
            .args(["-c", "copy", "-movflags", "+faststart"])
            .arg(&combined)
            .kill_on_drop(true)
            .status()
            .await?;
        ensure!(status.success(), "merge failed");
        file = combined;
    }
    tokio::fs::rename(file, dest).await?;
    Ok(())
}

#[tokio::main(flavor = "current_thread")]
async fn main() {
    if let Err(err) = run().await {
        let reason = if let Some(http) = err.downcast_ref::<reqwest::Error>() {
            if let Some(status) = http.status() {
                format!("HTTP {status}")
            } else if http.is_timeout() {
                "timeout".to_owned()
            } else {
                "transport".to_owned()
            }
        } else if let Some(io) = err.downcast_ref::<std::io::Error>() {
            format!("{:?}", io.kind())
        } else {
            match err.to_string().as_str() {
                msg @ ("incorrect range"
                | "missing range"
                | "range ignored"
                | "empty stream"
                | "incomplete stream"
                | "merge failed"
                | "no playable MP4 stream") => msg.to_owned(),
                _ => "metadata unavailable".to_owned(),
            }
        };
        eprintln!("Rust social engine: {reason}");
        std::process::exit(1)
    }
}

#[test]
fn video_ids() {
    for url in [
        "https://youtu.be/abcdefghijk?t=1",
        "https://www.youtube.com/watch?v=abcdefghijk",
        "https://youtube.com/shorts/abcdefghijk",
    ] {
        assert_eq!(youtube_id(url).unwrap().as_str(), "abcdefghijk")
    }
    assert!(youtube_id("https://fakeyoutube.com/watch?v=abcdefghijk").is_err());
}
