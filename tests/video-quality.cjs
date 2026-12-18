// Test the bundled extractor offline with competing video formats.
const fs = require('node:fs');
const path = require('node:path');
const {execFileSync} = require('node:child_process');
const assert = require('node:assert/strict');
const root = path.resolve(__dirname, '..');
const helper = fs.readFileSync(path.join(root, 'core/Services/YtDlpInvocation.cs'), 'utf8');
const worker = fs.readFileSync(path.join(root, 'idmlite_app/src/bin/idm_social_engine.rs'), 'utf8');
const sort = helper.match(/"-S",\s*"([^"]+)"/)[1];
const selector = helper.match(/GetVideoSelector\(.*?\) => "([^"]+)"/)[1];
assert(worker.includes(JSON.stringify(sort)) && worker.includes(JSON.stringify(selector)));
const file = path.join(root, 'installer/verification/quality-fixture.json');
fs.mkdirSync(path.dirname(file), {recursive:true});
const format = (id, extra) => ({
  format_id:id, url:'https://example.invalid/'+id, protocol:'https', ext:'mp4',
  vcodec:'avc1', acodec:'mp4a', fps:30, ...extra
});
const sound = format('audio',{ext:'m4a',vcodec:'none',abr:144});
const large = format('hd',{width:1920,height:1080,tbr:18000,fps:60});
const small = format('uhd',{width:3840,height:2160,tbr:6000,ext:'webm',vcodec:'vp9',acodec:'none'});
for (const [formats,expected] of [
  [[large,small,sound],'uhd+audio'],
  [[large,{...small,width:2160,height:3840},sound],'uhd+audio'],
  [[large,small,sound,format('full',{width:7680,height:4320})],'full'],
  [[large],'hd']
]) {
  fs.writeFileSync(file, JSON.stringify({id:'test',title:'fixture',extractor:'generic',webpage_url:'https://example.invalid/',formats}));
  const output = execFileSync(path.join(root,'ui/yt-dlp.exe'), [
    '--ignore-config','--no-plugin-dirs','--simulate','--no-check-formats','--no-warnings',
    '--format-sort-force','-S',sort,'-f',selector,'--print','format_id','--load-info-json',file
  ], {encoding:'utf8',windowsHide:true}).trim();
  assert.equal(output,expected);
  console.log('PASS: selected',output);
}
