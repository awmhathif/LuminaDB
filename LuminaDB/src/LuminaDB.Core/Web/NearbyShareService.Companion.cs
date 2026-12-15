using System.Text;
namespace LuminaDB.Core.Web
{
    public sealed partial class NearbyShareService
    {
        private static readonly byte[] Page = Encoding.UTF8.GetBytes(@"<!doctype html>
<html lang=""en""><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1"">
<title>Nearby Share | LuminaDB</title>
<style>
:root{color-scheme:light dark;--bg:#f0eadb;--paper:#fffbf0;--ink:#202929;--sub:#495656;--rule:#c7c3b5;--accent:#284c4a;--on:#fff;--tag:#e8ecdd}
@media(prefers-color-scheme:dark){:root{--bg:#111817;--paper:#1c2623;--ink:#f2ead8;--sub:#b9c7bd;--rule:#50635a;--accent:#bde4d1;--on:#13241e;--tag:#2b3c33}}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--ink);font:16px/1.55 system-ui,sans-serif}
main{max-width:640px;margin:auto;padding:clamp(16px,4vw,36px)}header{border-top:3px solid var(--ink);padding:20px 0 22px}
small,.tag{letter-spacing:.13em;font-weight:750;text-transform:uppercase;font-size:11px}.tag{display:inline-block;background:var(--tag);padding:5px 10px}
h1,h2{font-family:Georgia,serif;margin:0;line-height:1.06}h1{font-size:clamp(39px,9vw,60px);margin:.22em 0}
h2{font-size:26px}p{margin:.45em 0;color:var(--sub)}section{padding:clamp(14px,4vw,24px);background:var(--paper);border:1px solid var(--rule);margin-bottom:14px}
#status,#result{min-height:26px;font-weight:650;overflow-wrap:anywhere}.item{padding:12px 0;border-bottom:1px solid var(--rule);overflow-wrap:anywhere}
.item p{font-size:13px}button,input,textarea{max-width:100%;font:inherit}button{background:var(--accent);color:var(--on);border:0;margin:7px 7px 2px 0;padding:9px 14px;min-height:44px;font-weight:680;cursor:pointer}
button:disabled{opacity:.55;cursor:default}textarea{width:100%;margin-top:9px;min-height:96px;padding:8px;background:var(--bg);color:var(--ink);border:1px solid var(--rule)}.muted{font-size:13px}
</style>
<main>
<header><span class=""tag"">LuminaDB / Local exchange</span><h1>Nearby Share</h1><p id=""status"" role=""status"">Checking this invitation…</p></header>
<section><h2>From this PC</h2><p id=""empty"">Nothing is set out for you yet.</p><div id=""files""></div></section>
<section><h2>Send to this PC</h2><p id=""receiveNote"">The owner controls when this tray is open.</p>
<form id=""up"" hidden><label for=""file"">Choose a file</label><br><input id=""file"" type=""file"" accept="".sql,.csv,.xlsx,.zip"" required><br>
<button id=""send"" type=""submit"">Send for approval</button></form><p id=""result"" role=""status""></p></section>
<p class=""muted"">Trusted local network only. This connection is not encrypted. Uploads wait for the PC owner to save them and never run automatically.</p>
</main><script src=""/app.js"" defer></script>");
        private static readonly byte[] Script = Encoding.UTF8.GetBytes(@"'use strict';
const key = location.hash.slice(1);
if (key) history.replaceState(null, '', '/');
const $ = id => document.getElementById(id);
const valid = /^[A-Za-z0-9_-]{32}$/.test(key);
const limit = 32 * 1024 * 1024;
function call(path, options = {}) {
  return fetch(path, {...options, credentials:'omit', cache:'no-store', referrerPolicy:'no-referrer',
    headers:{'X-Lumina-Invite':key, ...(options.headers || {})}});
}
let last = null;
let busy = false;
function render(text) {
  if (text === last) return;
  last = text;
  const [receiving, ...rows] = text.split('\n');
  $('up').hidden = receiving !== '1';
  $('receiveNote').textContent = receiving === '1'
    ? 'SQL, CSV, Excel (.xlsx) and ZIP. Up to 32 MB.'
    : 'The owner hasn’t enabled incoming files.';
  $('files').replaceChildren();
  $('empty').hidden = rows.some(Boolean);
  for (const row of rows.filter(Boolean)) {
    const [id, textItem, size, name] = row.split('\t');
    const item = document.createElement('div'); item.className = 'item';
    const title = document.createElement('strong'); title.textContent = name;
    const detail = document.createElement('p'); detail.textContent = size < 1024 ? size + ' bytes' : (size / 1024).toFixed(1) + ' KB';
    item.append(title, detail);
    function action(label, fn) {
      const button = document.createElement('button'); button.type = 'button'; button.textContent = label;
      button.onclick = async () => {
        button.disabled = true;
        try {
          const r = await call('/file/' + id);
          if (!r.ok) throw new Error('This item is no longer available.');
          await fn(r);
        } catch (_) { $('status').textContent = 'Could not retrieve that item. Check the session on the PC.'; }
        finally { button.disabled = false; }
      };
      item.append(button);
    }
    action('Download', async response => {
      const object = URL.createObjectURL(await response.blob());
      const a = document.createElement('a'); a.href = object; a.download = name; document.body.append(a); a.click(); a.remove();
      setTimeout(() => URL.revokeObjectURL(object), 60000);
    });
    if (textItem === '1') action('Show / copy text', async response => {
      let field = item.querySelector('textarea');
      if (!field) {
        field = document.createElement('textarea'); field.readOnly = true; field.setAttribute('aria-label', 'Shared text'); item.append(field);
      }
      field.value = await response.text(); field.focus(); field.select();
      let copied = false;
      try { copied = document.execCommand('copy'); } catch (_) {}
      $('status').textContent = copied ? 'Text copied.' : 'Text selected. Use your device’s Copy action.';
    });
    $('files').append(item);
  }
}
let connected = false;
async function refresh() {
  if (!valid) { $('status').textContent = 'Scan a fresh QR code or open the full invite link from LuminaDB.'; return; }
  try {
    const r = await call('/items');
    if (!r.ok) throw new Error();
    render(await r.text());
    if (!connected) $('status').textContent = 'Connected to the PC on this network.';
    connected = true;
  } catch (_) {
    connected = false; last = null;
    $('files').replaceChildren(); $('empty').hidden = true; $('up').hidden = true;
    $('status').textContent = 'Invitation unavailable. Check the same Wi-Fi, or scan a fresh QR code.';
  }
  setTimeout(refresh, 4000);
}
$('up').onsubmit = async e => {
  e.preventDefault();
  if (busy) return;
  const f = $('file').files[0];
  if (!f || !/\.(sql|csv|xlsx|zip)$/i.test(f.name) || f.size < 1 || f.size > limit) {
    $('result').textContent = 'Choose a supported file between 1 byte and 32 MB.'; return;
  }
  busy = true; $('send').disabled = true; $('result').textContent = 'Sending…';
  try {
    const r = await call('/upload', {method:'POST', headers:{'Content-Type':'application/octet-stream', 'X-Lumina-Name':encodeURIComponent(f.name)}, body:f});
    if (r.status === 202) { $('up').reset(); $('result').textContent = 'Sent. Waiting for the owner to accept it.'; }
    else $('result').textContent = r.status === 429 ? 'The PC tray is full. Ask the owner to review its pending files.' :
      r.status === 415 ? 'Try a simple filename with letters, numbers, spaces or dashes.' : 'The PC did not accept that file. Check the session.';
  } catch (_) { $('result').textContent = 'Transfer interrupted. Nothing was saved on the PC.'; }
  finally { busy = false; $('send').disabled = false; }
};
refresh();");
    }
}
