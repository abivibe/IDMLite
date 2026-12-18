// ABI shared with ui/AppLogic.cs. Status values match core/DownloadState.cs.
const CONNECTING: i32 = 1;
const DOWNLOADING: i32 = 2;
const PAUSED: i32 = 3;
const COMPLETED: i32 = 4;
const ERROR: i32 = 5;
const ASSEMBLING: i32 = 6;
const VERIFYING: i32 = 7;

#[repr(C)]
#[derive(Default, Copy, Clone)]
pub struct Row {
    status: i32,
    torrent: i32,
    sized: i32,
    category: i32,
    progress: f64,
}
#[repr(C)]
#[derive(Default)]
pub struct Dashboard {
    active: i32,
    unfinished: i32,
    completed: i32,
    torrents: i32,
    total: i32,
    state: i32,
    progress: f64,
}

fn summarize(rows: &[Row]) -> Dashboard {
    let mut d = Dashboard::default();
    let mut sized = 0;
    let mut error = false;
    let mut paused = false;
    for row in rows {
        d.total += 1;
        d.torrents += i32::from(row.torrent != 0);
        match row.status {
            CONNECTING | DOWNLOADING | ASSEMBLING | VERIFYING => {
                d.active += 1;
                if row.sized != 0 {
                    sized += 1;
                    d.progress += row.progress;
                }
            }
            COMPLETED => d.completed += 1,
            ERROR => error = true,
            PAUSED => paused = true,
            _ => (),
        }
    }
    d.unfinished = d.total - d.completed;
    // WPF TaskbarItemProgressState
    (d.state, d.progress) = if sized > 0 {
        (2, (d.progress / sized as f64 / 100.).clamp(0.02, 1.))
    } else if d.active > 0 {
        (1, 0.)
    } else if error {
        (4, 1.)
    } else if paused {
        (8, 0.5)
    } else {
        (0, 0.)
    };
    d
}

/// # Safety
/// Caller supplies count contiguous, initialized Row values for this call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dashboard(rows: *const Row, count: i32) -> Dashboard {
    if count <= 0 || rows.is_null() {
        return Dashboard::default();
    }
    summarize(unsafe { std::slice::from_raw_parts(rows, count as usize) })
}

#[unsafe(no_mangle)]
pub extern "C" fn visible(row: Row, filter: i32, text_match: i32) -> i32 {
    let matches = match filter {
        -3 => row.torrent != 0,
        -2 => row.status != COMPLETED,
        -1 => row.status == COMPLETED,
        1..=6 => row.category == filter,
        _ => true,
    };
    i32::from(matches && text_match != 0)
}

#[unsafe(no_mangle)]
pub extern "C" fn selection(checked: i32, selected: i32) -> i32 {
    if checked > 0 {
        0
    } else if selected > 0 {
        1
    } else {
        2
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn setting(kind: i32, value: i32) -> i32 {
    match kind {
        0 => value.clamp(1, 32),
        1 => value.clamp(1, 10),
        2 if (1025..65535).contains(&value) => value,
        _ => 0,
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn speed_limit(value: f64, unit: i32) -> i64 {
    let bytes = value * if unit == 1 { 1048576. } else { 1024. };
    if bytes.is_finite() && bytes >= 0. && bytes < (i64::MAX as f64) {
        bytes as i64
    } else {
        -1
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn can_submit(torrent: i32, named: i32, sized: i32, probed: i32) -> i32 {
    i32::from(torrent != 0 || (named != 0 && (sized != 0 || probed != 0)))
}

#[unsafe(no_mangle)]
pub extern "C" fn byte_unit(bytes: i64) -> i32 {
    let mut unit = 0;
    let mut remaining = bytes;
    while remaining >= 1024 && unit < 4 {
        remaining /= 1024;
        unit += 1;
    }
    unit
}

#[unsafe(no_mangle)]
pub extern "C" fn row_flags(status: i32, progress: f64) -> i32 {
    let mut flags = 0;
    if status == COMPLETED || progress >= 99.95 {
        flags |= 1;
    }
    if matches!(status, DOWNLOADING | ASSEMBLING) {
        flags |= 2;
    }
    if status == DOWNLOADING {
        flags |= 4;
    }
    flags
}

#[cfg(test)]
mod tests {
    use super::*;
    fn row(status: i32) -> Row {
        Row {
            status,
            ..Default::default()
        }
    }
    #[test]
    fn priority() {
        let mut rows = vec![];
        for (status, state) in [(0, 0), (PAUSED, 8), (ERROR, 4), (CONNECTING, 1)] {
            rows.push(row(status));
            assert_eq!(summarize(&rows).state, state);
        }
        rows.push(Row {
            sized: 1,
            progress: 20.,
            ..row(VERIFYING)
        });
        rows.push(Row {
            sized: 1,
            progress: 80.,
            ..row(ASSEMBLING)
        });
        rows.push(Row {
            torrent: 1,
            ..row(COMPLETED)
        });
        let d = summarize(&rows);
        assert_eq!(
            (
                d.active,
                d.unfinished,
                d.completed,
                d.torrents,
                d.total,
                d.state,
                d.progress
            ),
            (3, 6, 1, 1, 7, 2, 0.5)
        );
    }
    #[test]
    fn filters() {
        let r = Row {
            torrent: 1,
            category: 3,
            ..row(COMPLETED)
        };
        for f in [-3, -1, 0, 3] {
            assert_eq!(visible(r, f, 1), 1);
            assert_eq!(visible(r, f, 0), 0);
        }
        for f in [-2, 1, 2, 4, 5, 6] {
            assert_eq!(visible(r, f, 1), 0);
        }
        assert_eq!(
            [selection(1, 1), selection(0, 1), selection(0, 0)],
            [0, 1, 2]
        );
    }
    #[test]
    fn dialog_and_display() {
        assert_eq!(can_submit(1, 0, 0, 0), 1);
        assert_eq!(can_submit(0, 1, 0, 0), 0);
        assert_eq!(can_submit(0, 0, 1, 1), 0);
        assert_eq!(can_submit(0, 1, 0, 1), 1);
        assert_eq!(can_submit(0, 1, 1, 0), 1);
        assert_eq!(
            [byte_unit(1023), byte_unit(1024), byte_unit(i64::MAX)],
            [0, 1, 4]
        );
        assert_eq!(row_flags(ASSEMBLING, 99.95), 3);
        assert_eq!(row_flags(DOWNLOADING, 10.), 6);
        assert_eq!(row_flags(COMPLETED, 0.), 1);
    }
    #[test]
    fn limits() {
        assert_eq!(
            [
                setting(0, 33),
                setting(1, 12),
                setting(2, 1024),
                setting(2, 65535),
                setting(2, 1025)
            ],
            [32, 10, 0, 0, 1025]
        );
        assert_eq!(speed_limit(1.5, 1), 1572864);
        assert_eq!(speed_limit(f64::NAN, 0), -1);
    }
}
mod engine;
mod http;
mod media;
