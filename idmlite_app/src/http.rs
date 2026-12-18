use bytes::Bytes;
use reqwest::{Client, Response, redirect::Policy};
use std::{
    ffi::{CStr, CString, c_char},
    sync::{LazyLock, Mutex},
    time::Duration,
};
use tokio::{runtime::Runtime, sync::Notify};

static RUNTIME: LazyLock<Runtime> = LazyLock::new(|| {
    tokio::runtime::Builder::new_multi_thread()
        .worker_threads(3)
        .enable_all()
        .build()
        .expect("runtime")
});
static CLIENT: LazyLock<Result<Client, reqwest::Error>> = LazyLock::new(|| {
    Client::builder()
        .redirect(Policy::none())
        .connect_timeout(Duration::from_secs(25))
        .pool_idle_timeout(Duration::from_secs(90))
        .build()
});

struct Body {
    response: Response,
    pending: Bytes,
}
struct Transfer {
    cancel: Notify,
    body: Mutex<Option<Body>>,
}

#[unsafe(no_mangle)]
extern "C" fn http_new() -> *mut Transfer {
    Box::into_raw(Box::new(Transfer {
        cancel: Notify::new(),
        body: Mutex::new(None),
    }))
}

// A managed SafeHandle holds a reference across every call including cancellation.
#[unsafe(no_mangle)]
unsafe extern "C" fn http_drop(ptr: *mut Transfer) {
    drop(unsafe { Box::from_raw(ptr) })
}

#[unsafe(no_mangle)]
extern "C" fn http_cancel(t: &Transfer) {
    t.cancel.notify_one()
}

#[unsafe(no_mangle)]
unsafe extern "C" fn text_drop(p: *mut c_char) {
    drop(unsafe { CString::from_raw(p) })
}

pub(crate) fn output(s: String) -> *mut c_char {
    CString::new(s).map_or(std::ptr::null_mut(), CString::into_raw)
}

pub(crate) unsafe fn input<'a>(p: *const c_char) -> &'a str {
    unsafe { CStr::from_ptr(p) }.to_str().unwrap_or_default()
}

async fn open(t: &Transfer, uri: &str, head: i32, headers: &str) -> Option<String> {
    let client = CLIENT.as_ref().ok()?;
    let url = url::Url::parse(uri).ok()?;
    if !matches!(url.scheme(), "http" | "https")
        || !url.username().is_empty()
        || url.password().is_some()
    {
        return None;
    }
    let mut req = if head != 0 {
        client.head(url)
    } else {
        client.get(url)
    };
    for (name, value) in serde_json::from_str::<Vec<(String, String)>>(headers).ok()? {
        req = req.header(name, value);
    }
    let response = tokio::select! {
    _=t.cancel.notified()=>return None,
    result=req.send()=>result.ok()?,
    };
    let headers: Vec<_> = response
        .headers()
        .iter()
        .map(|(k, v)| (k.as_str(), String::from_utf8_lossy(v.as_bytes())))
        .collect();
    let result =
        serde_json::json!({"status":response.status().as_u16(),"headers":headers}).to_string();
    *t.body.lock().ok()? = Some(Body {
        response,
        pending: Bytes::new(),
    });
    Some(result)
}

#[unsafe(no_mangle)]
unsafe extern "C" fn http_open(
    t: &Transfer,
    uri: *const c_char,
    head: i32,
    headers: *const c_char,
) -> *mut c_char {
    std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
        RUNTIME
            .block_on(open(t, unsafe { input(uri) }, head, unsafe {
                input(headers)
            }))
            .map_or(std::ptr::null_mut(), output)
    }))
    .unwrap_or(std::ptr::null_mut())
}

async fn read(t: &Transfer, b: &mut Body, dst: &mut [u8]) -> i32 {
    let mut written = 0;
    while written < dst.len() {
        if b.pending.is_empty() {
            let next = tokio::select! {
            _=t.cancel.notified()=>return -1,
            chunk=b.response.chunk()=>chunk,
            // Coalesce ready packets without waiting for a slow sender to fill the buffer.
            _=tokio::time::sleep(Duration::from_millis(1)),if written>0=>break,
            };
            match next {
                Ok(Some(bytes)) => b.pending = bytes,
                Ok(None) => break,
                Err(_) => return -1,
            }
        }
        let n = b.pending.len().min(dst.len() - written);
        dst[written..written + n].copy_from_slice(&b.pending.split_to(n));
        written += n;
    }
    written as i32
}

#[unsafe(no_mangle)]
unsafe extern "C" fn http_read(t: &Transfer, p: *mut u8, n: i32) -> i32 {
    if n <= 0 {
        return 0;
    }
    let Ok(mut guard) = t.body.lock() else {
        return -1;
    };
    let Some(b) = guard.as_mut() else { return -1 };
    let dst = unsafe { std::slice::from_raw_parts_mut(p, n as usize) };
    std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
        RUNTIME.block_on(read(t, b, dst))
    }))
    .unwrap_or(-1)
}
