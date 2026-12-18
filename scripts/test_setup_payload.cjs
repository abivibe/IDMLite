const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const assert = require('node:assert/strict');
const root = path.resolve(__dirname, '..');
const dist = path.join(root, 'installer/dist_app');
const out = path.join(root, 'installer/output');
const version = require('../extension/manifest.json').version;
const installer = path.join(root, 'IDMLite_Setup_v' + version + '.exe');
const payload = path.join(out, 'IDMLite_Payload_v' + version + '.exe');
const stub = path.join(out, 'setup_stub/IDMLiteSetup.exe');
async function hash(file, options) {
    const h = crypto.createHash('sha256');
    for await (const chunk of fs.createReadStream(file, options)) h.update(chunk);
    return h.digest('hex').toUpperCase();
}
(async () => {
    const size = fs.statSync(installer).size;
    assert(fs.statSync(payload).mtimeMs >= fs.statSync(path.join(dist, 'SHA256SUMS.json')).mtimeMs,
        'Inno payload predates the staged release');
    assert.equal(await hash(path.join(out, path.basename(installer))), await hash(installer),
        'The installer output has not been published to the project root');
    const trailer = Buffer.alloc(32);
    const fd = fs.openSync(installer, 'r');
    try { assert.equal(fs.readSync(fd, trailer, 0, 32, size - 32), 32); }
    finally { fs.closeSync(fd); }
    assert.equal(trailer.toString('ascii', 16), 'IDMLITE_PAYLD_V1');
    const offset = Number(trailer.readBigInt64LE(0));
    const length = Number(trailer.readBigInt64LE(8));
    assert.equal(offset, fs.statSync(stub).size);
    assert.equal(length, fs.statSync(payload).size);
    assert.equal(size, offset + length + 32);
    assert.equal(await hash(stub), await hash(installer, { start: 0, end: offset - 1 }));
    assert.equal(await hash(payload), await hash(installer, { start: offset, end: size - 33 }));
    const digest = await hash(installer);
    assert.equal(digest, fs.readFileSync(installer + '.sha256', 'ascii').split(/\s+/)[0]);
    const entries = JSON.parse(fs.readFileSync(path.join(dist, 'SHA256SUMS.json'), 'utf8').replace(/^\uFEFF/, ''));
    for (const {file, sha256} of entries) {
        const target = path.resolve(dist, file);
        assert(target.startsWith(dist + path.sep));
        assert.equal(await hash(target), sha256, file);
    }
    for (const file of ['idmlite_app.dll', 'idm_social_engine.exe']) {
        assert(entries.some(entry => entry.file === file));
        assert.equal(await hash(path.join(root, 'idmlite_app/target/release', file)), await hash(path.join(dist, file)));
    }
    for (const browser of ['extension', 'extension_firefox']) {
        const folder = path.join(dist, browser);
        assert.equal(require(path.join(folder, 'manifest.json')).version, version);
        for (const file of ['capture.js', 'background.js', 'content.js'])
            assert.equal(await hash(path.join(folder, file)), await hash(path.join(root, 'extension', file)));
    }
    console.log(JSON.stringify({version, size, digest, stagedFiles: entries.length, matchingPayload: true, matchingRustArtifacts: true}));
})().catch(e => { console.error(e); process.exitCode = 1; });
