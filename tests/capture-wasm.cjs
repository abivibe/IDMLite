const assert = require("node:assert/strict");
require("../extension/capture.js");
const engine = globalThis.idmCapture;
function capture(url, mime = "", audio = false) {
    const data = Buffer.from(url + mime);
    new Uint8Array(engine.memory.buffer, engine.scratch(), data.length).set(data);
    return !!engine.capture(Buffer.byteLength(url), data.length, +audio);
}
assert(capture("https://example.org/a.MP4?key=x"));
assert(capture("https://example.org/live", "application/x-mpegURL"));
assert(capture("https://example.org/track", "application/dash+xml"));
assert(capture("https://video.cdninstagram.com/x?bytestart=0"));
assert(capture("https://foo.tiktokcdn.com/video/tos/123"));
assert(!capture("https://foo.fbcdn.net/audio.mp4", "video/mp4", true));
assert(!capture("https://example.org/image.png", "image/png"));
assert(!engine.capture(1, 131073, 0));
for (const [url, height] of [["https://example.org/3840x2160/a.mp4",2160],["https://example.org/720p/a.mp4",720],["https://example.org/1080x1920/a.mp4",1080]]) {
  capture(url);
  assert.equal(engine.resolution(url.length),height);
}
console.log("PASS: Rust/Wasm capture covers MIME, URLs, CDN streams, audio exclusion and bounds");
