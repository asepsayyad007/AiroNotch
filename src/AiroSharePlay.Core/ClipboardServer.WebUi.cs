using System.Net;
using System.Text;
using System.Text.Json;

namespace AiroSharePlay.Core;

public sealed partial class ClipboardServer
{
    const string PortalBrandSvg = """
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512" width="512" height="512">
  <defs>
    <linearGradient id="bg-grad" x1="0%" y1="0%" x2="100%" y2="100%">
      <stop offset="0%" stop-color="#00C6FF"/>
      <stop offset="50%" stop-color="#0072FF"/>
      <stop offset="100%" stop-color="#3B26F2"/>
    </linearGradient>
    <linearGradient id="shine-grad" x1="0%" y1="0%" x2="100%" y2="100%">
      <stop offset="0%" stop-color="#FFFFFF" stop-opacity="0.38"/>
      <stop offset="50%" stop-color="#FFFFFF" stop-opacity="0.06"/>
      <stop offset="100%" stop-color="#FFFFFF" stop-opacity="0"/>
    </linearGradient>
    <linearGradient id="stream-grad" x1="0%" y1="0%" x2="100%" y2="0%">
      <stop offset="0%" stop-color="#FFFFFF" stop-opacity="0.05"/>
      <stop offset="65%" stop-color="#FFFFFF" stop-opacity="0.45"/>
      <stop offset="100%" stop-color="#FFFFFF" stop-opacity="0.85"/>
    </linearGradient>
    <linearGradient id="wing-lower" x1="0%" y1="0%" x2="100%" y2="100%">
      <stop offset="0%" stop-color="#E6F2FF"/>
      <stop offset="100%" stop-color="#B8D8FF"/>
    </linearGradient>
  </defs>
  <rect x="24" y="24" width="464" height="464" rx="112" ry="112" fill="url(#bg-grad)"/>
  <rect x="27" y="27" width="458" height="458" rx="109" ry="109" fill="none" stroke="url(#shine-grad)" stroke-width="6"/>
  <g fill="none" stroke="url(#stream-grad)" stroke-linecap="round">
    <path d="M 88 192 C 155 192, 185 136, 268 136 C 325 136, 365 162, 412 182" stroke-width="10"/>
    <path d="M 88 320 C 155 320, 185 376, 268 376 C 325 376, 365 350, 412 330" stroke-width="10"/>
  </g>
  <path d="M 146 168 C 215 168, 315 212, 408 256 L 236 256 C 202 222, 174 190, 146 168 Z" fill="#FFFFFF"/>
  <path d="M 146 344 C 215 344, 315 300, 408 256 L 236 256 C 202 290, 174 322, 146 344 Z" fill="url(#wing-lower)"/>
</svg>
""";

    static string BuildServiceWorkerJs(string qSuffix)
    {
        var qJs = JsonSerializer.Serialize(qSuffix);
        return $$"""
const CACHE_NAME = 'airoshareplay-pwa-v3';
const Q = {{qJs}};
const PRECACHE = [
  '/' + Q,
  '/offline.html' + Q,
  '/manifest.webmanifest' + Q,
  '/icon.svg' + Q
];

self.addEventListener('install', (event) => {
  event.waitUntil(
    caches.open(CACHE_NAME).then(async (cache) => {
      await Promise.allSettled(PRECACHE.map(u => fetch(u, { cache: 'no-cache' }).then(r => r.ok ? cache.put(u, r) : null)));
    }).then(() => self.skipWaiting())
  );
});

self.addEventListener('activate', (event) => {
  event.waitUntil(
    caches.keys().then(keys => Promise.all(keys.filter(k => k !== CACHE_NAME).map(k => caches.delete(k))))
      .then(() => self.clients.claim())
  );
});

self.addEventListener('fetch', (event) => {
  if (event.request.method !== 'GET') return;
  const url = new URL(event.request.url);
  if (url.pathname.startsWith('/clip') || url.pathname.startsWith('/api/') || url.pathname.startsWith('/shortcuts/')) return;
  if (event.request.mode === 'navigate') {
    event.respondWith(
      fetch(event.request).catch(() => caches.match('/offline.html' + Q).then(r => r || caches.match('/' + Q)))
    );
    return;
  }
  event.respondWith(
    caches.match(event.request).then(cached => cached || fetch(event.request))
  );
});
""";
    }

    static string BuildOfflineHtml(string deviceName, string portalMdnsUrl)
    {
        var dev = WebUtility.HtmlEncode(deviceName);
        var url = WebUtility.HtmlEncode(portalMdnsUrl);
        return $$"""
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<meta name="theme-color" content="#080A10">
<title>AiroNotch · Offline</title>
<style>
  *{box-sizing:border-box}
  body{margin:0;min-height:100dvh;display:grid;place-items:center;padding:24px;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,sans-serif;background:radial-gradient(circle at 20% 10%,rgba(10,132,255,.18),transparent 50%),#080a10;color:#f8fafc;}
  .box{max-width:380px;width:100%;padding:26px 22px;border-radius:24px;background:#111521;border:1px solid rgba(255,255,255,.10);text-align:center;box-shadow:0 20px 50px rgba(0,0,0,.5);}
  .ico{width:54px;height:54px;margin:0 auto 14px;border-radius:16px;background:rgba(251,191,36,.14);color:#fbbf24;display:grid;place-items:center;}
  h1{margin:0 0 8px;font-size:18px;}
  p{margin:0 0 18px;font-size:13.5px;color:#94a3b8;line-height:1.5;}
  a.btn{display:inline-flex;align-items:center;justify-content:center;width:100%;min-height:48px;border-radius:14px;background:#0a84ff;color:#fff;font-weight:700;font-size:14px;text-decoration:none;}
</style>
</head>
<body>
  <div class="box">
    <div class="ico" aria-hidden="true">
      <svg width="26" height="26" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M2 8.82a15 15 0 0 1 20 0"/><path d="M5 12.86a10 10 0 0 1 14 0"/><path d="M8.5 16.43a5 5 0 0 1 7 0"/><line x1="2" y1="2" x2="22" y2="22"/></svg>
    </div>
    <h1>{{dev}} Is Unreachable</h1>
    <p>Make sure your phone and Windows PC are on the same Wi-Fi network and Clipboard Server is turned On in AiroSharePlay.</p>
    <a class="btn" href="{{url}}">Reconnect via mDNS</a>
  </div>
</body>
</html>
""";
    }

    string BuildPinLockHtml()
    {
        var st = Status();
        var qSuffix = st.RequireToken ? $"?t={Uri.EscapeDataString(st.Token)}" : "";
        var devHtml = WebUtility.HtmlEncode(st.DeviceName);
        var mdnsHtml = WebUtility.HtmlEncode($"{st.MdnsHost}.local");
        var tokJs = JsonSerializer.Serialize(st.RequireToken ? st.Token : "");
        return $$$"""
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<meta name="theme-color" content="#080A10">
<meta name="apple-mobile-web-app-capable" content="yes">
<meta name="apple-mobile-web-app-status-bar-style" content="black-translucent">
<link rel="icon" type="image/svg+xml" href="/icon.svg{{{WebUtility.HtmlEncode(qSuffix)}}}">
<link rel="manifest" href="/manifest.webmanifest{{{WebUtility.HtmlEncode(qSuffix)}}}">
<title>Unlock AiroNotch · {{{devHtml}}}</title>
<style>
  :root{color-scheme:dark light;--bg:#080a10;--card:rgba(17,22,34,.92);--well:#151c2c;--border:rgba(255,255,255,.09);--txt:#f8fafc;--muted:#94a3b8;--accent:#0a84ff;--green:#30d158;--err:#ff453a;}
  @media(prefers-color-scheme:light){:root{--bg:#f2f5fb;--card:rgba(255,255,255,.95);--well:#eef2f8;--border:rgba(15,23,42,.10);--txt:#0f172a;--muted:#475569;--accent:#007aff;--green:#16a34a;--err:#dc2626;}}
  *{box-sizing:border-box;-webkit-tap-highlight-color:transparent;}
  html,body{margin:0;padding:0;min-height:100dvh;font-family:-apple-system,BlinkMacSystemFont,'SF Pro Text','Segoe UI',Roboto,sans-serif;background:var(--bg);color:var(--txt);-webkit-font-smoothing:antialiased;}
  body{
    display:grid;place-items:center;padding:max(20px,env(safe-area-inset-top)) 16px max(24px,env(safe-area-inset-bottom));
    background-image:radial-gradient(620px 340px at 20% 0%,rgba(10,132,255,.18),transparent 65%),radial-gradient(520px 300px at 85% 100%,rgba(48,209,88,.11),transparent 60%);
  }
  .vault{width:100%;max-width:400px;background:var(--card);border:1px solid var(--border);border-radius:26px;padding:26px 22px 22px;box-shadow:0 24px 60px rgba(0,0,0,.45);}
  .vault.shake{animation:shake .36s cubic-bezier(.36,.07,.19,.97);}
  @keyframes shake{10%,90%{transform:translateX(-3px);}20%,80%{transform:translateX(5px);}30%,50%,70%{transform:translateX(-7px);}40%,60%{transform:translateX(7px);}}
  .shield{width:56px;height:56px;margin:0 auto 14px;border-radius:18px;background:rgba(10,132,255,.16);color:var(--accent);display:grid;place-items:center;}
  h1{margin:0;text-align:center;font-size:20px;font-weight:700;letter-spacing:-.3px;}
  .sub{margin:6px 0 18px;text-align:center;font-size:13.5px;color:var(--muted);line-height:1.45;}
  .pill{display:inline-flex;align-items:center;gap:6px;margin-top:6px;padding:4px 10px;border-radius:999px;background:var(--well);border:1px solid var(--border);font-size:11.5px;font-weight:600;color:var(--txt);}
  .dot{width:7px;height:7px;border-radius:50%;background:var(--green);}
  .pin-wrap{position:relative;margin-bottom:12px;}
  .pin-input{
    width:100%;height:54px;border-radius:15px;border:1.5px solid var(--border);background:var(--well);color:var(--txt);
    font:inherit;font-size:20px;font-weight:700;letter-spacing:4px;text-align:center;padding:0 48px;outline:none;transition:border-color .15s;
  }
  .pin-input:focus{border-color:var(--accent);}
  .eye-btn{
    position:absolute;right:8px;top:50%;transform:translateY(-50%);width:38px;height:38px;border:none;border-radius:10px;
    background:transparent;color:var(--muted);display:grid;place-items:center;cursor:pointer;
  }
  .unlock-btn{
    width:100%;height:50px;border:none;border-radius:15px;background:linear-gradient(135deg,#0a84ff,#0066df);
    color:#fff;font:inherit;font-size:15.5px;font-weight:700;cursor:pointer;box-shadow:0 8px 22px rgba(10,132,255,.32);transition:transform .12s;
  }
  .unlock-btn:active{transform:scale(.98);}
  .err{min-height:20px;margin-top:11px;text-align:center;font-size:13px;font-weight:600;color:var(--err);}
  .pad{display:grid;grid-template-columns:repeat(3,1fr);gap:8px;margin-top:16px;}
  .key{
    height:48px;border-radius:13px;border:1px solid var(--border);background:var(--well);color:var(--txt);
    font:inherit;font-size:18px;font-weight:600;cursor:pointer;display:grid;place-items:center;transition:transform .1s,background .12s;
  }
  .key:active{transform:scale(.95);background:rgba(10,132,255,.2);}
  .key.sm{font-size:13px;color:var(--muted);}
  .foot{margin-top:14px;text-align:center;font-size:12px;color:var(--muted);}
</style>
</head>
<body>
  <div id="vault" class="vault">
    <div class="shield" aria-hidden="true">
      <svg width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="11" width="18" height="11" rx="2" ry="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>
    </div>
    <h1>Unlock {{{devHtml}}}</h1>
    <div class="sub">
      Enter the 1-time PIN set in <b>AiroNotch Settings</b> on your PC to prevent unauthorized access.<br>
      <span class="pill"><span class="dot"></span>{{{mdnsHtml}}}:{{{st.Port}}}</span>
    </div>

    <form onsubmit="submitPin(event)">
      <div class="pin-wrap">
        <input id="pin" class="pin-input" type="password" inputmode="numeric" autocomplete="one-time-code" maxlength="16" placeholder="••••••" autofocus>
        <button type="button" class="eye-btn" onclick="toggleReveal()" aria-label="Show or hide PIN">
          <svg width="19" height="19" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M2 12s3-7 10-7 10 7 10 7-3 7-10 7-10-7-10-7Z"/><circle cx="12" cy="12" r="3"/></svg>
        </button>
      </div>
      <button id="go" type="submit" class="unlock-btn">Unlock Clipboard &amp; Files</button>
    </form>

    <div id="err" class="err"></div>

    <div class="pad" aria-label="Quick PIN pad">
      <button type="button" class="key" onclick="tapKey('1')">1</button>
      <button type="button" class="key" onclick="tapKey('2')">2</button>
      <button type="button" class="key" onclick="tapKey('3')">3</button>
      <button type="button" class="key" onclick="tapKey('4')">4</button>
      <button type="button" class="key" onclick="tapKey('5')">5</button>
      <button type="button" class="key" onclick="tapKey('6')">6</button>
      <button type="button" class="key" onclick="tapKey('7')">7</button>
      <button type="button" class="key" onclick="tapKey('8')">8</button>
      <button type="button" class="key" onclick="tapKey('9')">9</button>
      <button type="button" class="key sm" onclick="clearPin()">Clear</button>
      <button type="button" class="key" onclick="tapKey('0')">0</button>
      <button type="button" class="key sm" onclick="bkspPin()">⌫</button>
    </div>

    <div class="foot">1-time unlock · stays signed in until you lock or change PIN.</div>
  </div>
<script>
const TOK = {{{tokJs}}};
const Q = TOK ? '?t=' + encodeURIComponent(TOK) : '';
const pinEl = document.getElementById('pin');
const errEl = document.getElementById('err');
const vault = document.getElementById('vault');
function toggleReveal(){ pinEl.type = pinEl.type === 'password' ? 'text' : 'password'; }
function tapKey(d){ if (pinEl.value.length < 16) pinEl.value += d; errEl.textContent = ''; }
function bkspPin(){ pinEl.value = pinEl.value.slice(0, -1); }
function clearPin(){ pinEl.value = ''; errEl.textContent = ''; }
async function submitPin(e){
  if (e) e.preventDefault();
  const val = pinEl.value.trim();
  if (!val){ errEl.textContent = 'Enter your PIN first.'; return; }
  const btn = document.getElementById('go');
  btn.disabled = true; btn.textContent = 'Checking…';
  try{
    const r = await fetch('/api/auth/pin' + Q, {
      method: 'POST',
      headers: {'Content-Type': 'application/json'},
      body: JSON.stringify({ pin: val })
    });
    const d = await r.json().catch(() => ({}));
    if (r.ok){
      location.replace('/' + Q);
      return;
    }
    errEl.textContent = d.error || 'Incorrect PIN';
    vault.classList.remove('shake'); void vault.offsetWidth; vault.classList.add('shake');
    pinEl.select();
  }catch{
    errEl.textContent = 'Connection lost — check Wi-Fi.';
  }finally{
    btn.disabled = false; btn.textContent = 'Unlock Clipboard & Files';
  }
}
</script>
</body>
</html>
""";
    }

    string BuildCompanionHtml()
    {
        var st = Status();
        string qSuffix;
        lock (_gate)
        {
            var parts = new List<string>();
            if (st.RequireToken && !string.IsNullOrEmpty(st.Token))
                parts.Add("t=" + Uri.EscapeDataString(st.Token));
            if (_pinEnabled && !string.IsNullOrEmpty(_pin))
                parts.Add("pin=" + Uri.EscapeDataString(_pin));
            qSuffix = parts.Count > 0 ? "?" + string.Join("&", parts) : "";
        }
        var shellQuery = st.RequireToken ? $"?t={Uri.EscapeDataString(st.Token)}" : "";
        var mdnsHostFqdn = $"{st.MdnsHost}.local";
        var clipUrl = $"http://{mdnsHostFqdn}:{st.Port}/clip{qSuffix}";
        var portalMdnsUrl = $"http://{mdnsHostFqdn}:{st.Port}/{shellQuery}";
        var tokJs = JsonSerializer.Serialize(st.RequireToken ? st.Token : "");
        var hostUrlJs = JsonSerializer.Serialize(clipUrl);
        var portalUrlJs = JsonSerializer.Serialize(portalMdnsUrl);
        var mdnsHostJs = JsonSerializer.Serialize(mdnsHostFqdn);
        var pinActiveJs = st.PinEnabled ? "true" : "false";
        var deviceNameHtml = WebUtility.HtmlEncode(st.DeviceName);

        var hasBundledSend = RuntimeLocator.FindShortcutFile(SendShortcutFileName) is not null;
        var hasBundledCopy = RuntimeLocator.FindShortcutFile(CopyShortcutFileName) is not null;
        var bundledBtns = new StringBuilder();
        if (hasBundledSend)
        {
            bundledBtns.Append($"""
            <a class="sc-card" href="/shortcuts/send-to-pc.shortcut{WebUtility.HtmlEncode(qSuffix)}">
              <span class="sc-ico blue" aria-hidden="true">
                <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 19V5"/><path d="m5 12 7-7 7 7"/></svg>
              </span>
              <span class="sc-meta"><b>Send to PC</b></span>
              <span class="sc-pill blue">Get</span>
            </a>
            """);
        }
        if (hasBundledCopy)
        {
            bundledBtns.Append($"""
            <a class="sc-card" href="/shortcuts/copy-from-pc.shortcut{WebUtility.HtmlEncode(qSuffix)}">
              <span class="sc-ico green" aria-hidden="true">
                <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 5v14"/><path d="m19 12-7 7-7-7"/></svg>
              </span>
              <span class="sc-meta"><b>Copy from PC</b></span>
              <span class="sc-pill green">Get</span>
            </a>
            """);
        }

        return $$$"""
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<meta name="theme-color" content="#09090b">
<meta name="apple-mobile-web-app-capable" content="yes">
<meta name="apple-mobile-web-app-status-bar-style" content="black-translucent">
<meta name="apple-mobile-web-app-title" content="AiroNotch">
<meta name="mobile-web-app-capable" content="yes">
<link rel="icon" type="image/svg+xml" href="/icon.svg{{{WebUtility.HtmlEncode(shellQuery)}}}">
<link rel="apple-touch-icon" href="/icon.svg{{{WebUtility.HtmlEncode(shellQuery)}}}">
<link rel="manifest" href="/manifest.webmanifest{{{WebUtility.HtmlEncode(shellQuery)}}}">
<title>AiroNotch · {{{deviceNameHtml}}}</title>
<style>
  :root{
    color-scheme:dark light;
    --bg:#09090b;
    --card:#131318;
    --well:#1b1b22;
    --well2:#24242d;
    --border:rgba(255,255,255,.08);
    --border2:rgba(255,255,255,.15);
    --txt:#f4f4f5;
    --muted:#9ca3af;
    --dim:#6b7280;
    --blue:#0a84ff;
    --blue-soft:rgba(10,132,255,.15);
    --green:#30d158;
    --green-soft:rgba(48,209,88,.15);
    --warn:#fbbf24;
    --warn-soft:rgba(251,191,36,.12);
    --err:#ff453a;
    --head-bg:rgba(18,18,24,.78);
    --dock-bg:rgba(22,22,29,.82);
  }
  @media(prefers-color-scheme:light){
    :root{
      --bg:#f2f2f7;
      --card:#ffffff;
      --well:#f5f5f8;
      --well2:#e8e8ee;
      --border:rgba(15,23,42,.08);
      --border2:rgba(15,23,42,.14);
      --txt:#111827;
      --muted:#6b7280;
      --dim:#9ca3af;
      --blue:#007aff;
      --blue-soft:rgba(0,122,255,.11);
      --green:#16a34a;
      --green-soft:rgba(22,163,74,.11);
      --warn:#d97706;
      --warn-soft:rgba(217,119,6,.10);
      --err:#dc2626;
      --head-bg:rgba(242,242,247,.84);
      --dock-bg:rgba(255,255,255,.84);
    }
  }
  *{box-sizing:border-box;-webkit-tap-highlight-color:transparent;}
  html,body{
    margin:0;padding:0;min-height:100dvh;overflow-x:clip;
    font-family:-apple-system,BlinkMacSystemFont,'SF Pro Text','Segoe UI',Roboto,sans-serif;
    background:var(--bg);color:var(--txt);line-height:1.45;-webkit-font-smoothing:antialiased;
  }

  /* Slim Frosted Top Bar */
  .sticky-nav{
    position:sticky;top:0;z-index:50;
    background:var(--head-bg);backdrop-filter:blur(22px) saturate(160%);-webkit-backdrop-filter:blur(22px) saturate(160%);
    border-bottom:1px solid var(--border);
    padding:max(10px,env(safe-area-inset-top)) clamp(14px,4vw,20px) 10px;
  }
  .sticky-in{max-width:540px;margin:0 auto;}
  .top-row{display:flex;align-items:center;justify-content:space-between;gap:10px;min-width:0;}
  .brand{display:flex;align-items:center;gap:10px;min-width:0;}
  .brand svg{width:32px;height:32px;border-radius:9px;flex-shrink:0;}
  .brand-meta{min-width:0;}
  .brand-title{display:flex;align-items:center;gap:6px;}
  .brand-title h1{margin:0;font-size:15.5px;font-weight:700;letter-spacing:-.25px;white-space:nowrap;}
  .os-chip{padding:1.5px 7px;border-radius:999px;font-size:10px;font-weight:600;background:var(--well2);color:var(--muted);white-space:nowrap;}
  .os-chip.and{color:var(--green);}
  .brand-sub{font-size:11.5px;color:var(--muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;}
  .top-actions{display:flex;align-items:center;gap:6px;flex-shrink:0;min-width:0;}
  .mdns-pill{
    display:inline-flex;align-items:center;gap:6px;max-width:155px;padding:6px 10px;border-radius:999px;
    border:1px solid var(--border);background:var(--card);color:var(--txt);
    font:inherit;font-size:11.5px;font-weight:500;cursor:pointer;
  }
  .mdns-host{overflow:hidden;text-overflow:ellipsis;white-space:nowrap;}
  .dot{width:7px;height:7px;border-radius:50%;background:var(--green);flex-shrink:0;}
  .dot.err{background:var(--err);}
  .lock-btn{
    width:31px;height:31px;border-radius:50%;border:1px solid var(--border);background:var(--card);
    color:var(--muted);display:none;place-items:center;cursor:pointer;flex-shrink:0;
  }
  .lock-btn.show{display:grid;}

  /* iOS Floating Bottom Navigation Dock */
  .ios-dock{
    position:fixed;left:50%;bottom:max(12px,env(safe-area-inset-bottom));transform:translateX(-50%);z-index:60;
    width:min(calc(100% - 28px),380px);padding:5px;border-radius:26px;
    background:var(--dock-bg);backdrop-filter:blur(26px) saturate(180%);-webkit-backdrop-filter:blur(26px) saturate(180%);
    border:1px solid var(--border2);box-shadow:0 12px 32px rgba(0,0,0,.32);
    display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:4px;
    transition:opacity .18s ease,transform .18s ease;
  }
  body.kb-open .ios-dock{opacity:0;pointer-events:none;transform:translate(-50%,16px);}
  .nav-tab{
    position:relative;display:flex;flex-direction:column;align-items:center;justify-content:center;gap:2px;
    min-height:48px;padding:5px 6px;border:none;border-radius:21px;background:transparent;color:var(--muted);
    font:inherit;font-size:10.5px;font-weight:600;cursor:pointer;white-space:nowrap;min-width:0;
    transition:background .15s,color .15s,transform .1s;
  }
  .nav-tab:active{transform:scale(.95);}
  .nav-tab svg{width:20px;height:20px;flex-shrink:0;}
  .nav-tab.active{background:var(--blue-soft);color:var(--blue);}
  .nav-count{
    position:absolute;top:4px;right:calc(50% - 20px);
    display:none;align-items:center;justify-content:center;min-width:16px;height:16px;padding:0 4px;
    border-radius:999px;font-size:9.5px;font-weight:700;background:var(--blue);color:#fff;
  }

  .wrap{
    width:100%;max-width:540px;margin:0 auto;
    padding:14px clamp(14px,4vw,20px) calc(94px + env(safe-area-inset-bottom));
    display:grid;gap:12px;
  }

  .ip-banner{
    display:none;align-items:center;justify-content:space-between;gap:10px;flex-wrap:wrap;
    padding:11px 14px;border-radius:16px;background:var(--warn-soft);border:1px solid rgba(251,191,36,.28);
  }
  .ip-banner.show{display:flex;}
  .ip-banner b{display:block;font-size:13px;color:var(--txt);}

  .view{display:none;}
  .view.active{display:grid;gap:12px;animation:fadeUp .16s cubic-bezier(.22,1,.36,1);}
  @keyframes fadeUp{from{opacity:0;transform:translateY(4px);}to{opacity:1;transform:none;}}

  .hero-actions{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:10px;}
  .act-card{
    display:flex;align-items:center;gap:10px;min-height:54px;padding:10px 13px;
    border-radius:16px;border:1px solid var(--border);background:var(--card);color:var(--txt);
    font:inherit;text-align:left;cursor:pointer;min-width:0;transition:transform .12s,border-color .15s;
  }
  .act-card:active{transform:scale(.97);}
  .act-card.primary{border-color:rgba(10,132,255,.32);}
  .act-card.emerald{border-color:rgba(48,209,88,.30);}
  .act-ico{width:34px;height:34px;border-radius:10px;display:grid;place-items:center;flex-shrink:0;}
  .act-ico.blue{background:var(--blue-soft);color:var(--blue);}
  .act-ico.green{background:var(--green-soft);color:var(--green);}
  .act-txt{min-width:0;}
  .act-txt b{display:block;font-size:13.5px;font-weight:600;line-height:1.2;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;}

  .card{background:var(--card);border:1px solid var(--border);border-radius:18px;padding:15px;}
  .card-head{display:flex;align-items:center;justify-content:space-between;gap:10px;margin-bottom:11px;}
  .card-title{display:flex;align-items:center;gap:9px;min-width:0;}
  .ico-box{width:32px;height:32px;border-radius:9px;display:grid;place-items:center;flex-shrink:0;background:var(--blue-soft);color:var(--blue);}
  .ico-box.and{background:var(--green-soft);color:var(--green);}
  .card-title h2{margin:0;font-size:15px;font-weight:600;letter-spacing:-.2px;}

  .ta-wrap{position:relative;}
  textarea{
    width:100%;border-radius:14px;border:1px solid var(--border);padding:12px 13px 28px;
    background:var(--well);color:var(--txt);font:inherit;font-size:16px;resize:vertical;min-height:98px;outline:none;
    transition:border-color .15s,box-shadow .15s;
  }
  textarea:focus{border-color:var(--blue);box-shadow:0 0 0 3px var(--blue-soft);}
  .char-count{position:absolute;right:12px;bottom:8px;font-size:11px;color:var(--dim);pointer-events:none;}

  .compose-bar{display:flex;gap:8px;margin-top:9px;align-items:center;}
  .btn{
    display:inline-flex;align-items:center;justify-content:center;gap:7px;min-height:44px;padding:9px 14px;
    border-radius:12px;border:1px solid var(--border);background:var(--well);color:var(--txt);
    font:inherit;font-size:13.5px;font-weight:600;text-decoration:none;cursor:pointer;white-space:nowrap;
    transition:transform .12s,border-color .15s;
  }
  .btn svg{width:16px;height:16px;flex-shrink:0;}
  .btn:active{transform:scale(.975);}
  .btn.grow{flex:1;}
  .btn.ios{background:var(--blue);border-color:var(--blue);color:#fff;}
  .btn.and{background:var(--green);border-color:var(--green);color:#031407;font-weight:700;}
  .btn.soft-and{background:var(--green-soft);border-color:rgba(48,209,88,.25);color:var(--green);}
  .btn.soft-ios{background:var(--blue-soft);border-color:rgba(10,132,255,.25);color:var(--blue);}
  .btn.sm{min-height:34px;padding:5px 12px;font-size:12.5px;border-radius:10px;}

  .file-drop{
    margin-top:10px;display:flex;align-items:center;justify-content:space-between;gap:10px;
    padding:10px 12px;border:1px dashed var(--border2);border-radius:14px;background:var(--well);cursor:pointer;
  }
  .file-drop.dragover{border-color:var(--blue);background:var(--blue-soft);}
  .file-drop-l{display:flex;align-items:center;gap:9px;min-width:0;flex:1;}
  .file-drop-l b{display:block;font-size:13px;font-weight:600;color:var(--txt);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;}
  .file-drop input{display:none;}
  .prog-wrap{display:none;margin-top:9px;}
  .prog-wrap.show{display:block;}
  .prog-bar{height:5px;border-radius:999px;background:var(--well2);overflow:hidden;}
  .prog-fill{height:100%;width:0%;border-radius:999px;background:var(--blue);transition:width .12s linear;}
  .prog-meta{display:flex;justify-content:space-between;font-size:11.5px;color:var(--muted);margin-top:4px;}
  .toast{font-size:12.5px;font-weight:600;color:var(--blue);margin-top:8px;min-height:18px;}
  .toast.ok{color:var(--green);}

  .os-tip{
    display:flex;align-items:center;justify-content:space-between;gap:10px;
    padding:11px 14px;border-radius:16px;background:var(--card);border:1px solid var(--border);
  }
  .os-tip-l{display:flex;align-items:center;gap:9px;min-width:0;flex:1;}
  .os-tip-l b{display:block;font-size:13px;font-weight:600;}

  .chips{display:flex;gap:6px;flex-wrap:wrap;margin-bottom:10px;}
  .chip{
    border:1px solid var(--border);background:var(--well);color:var(--muted);font:inherit;font-size:12px;font-weight:600;
    padding:5px 12px;border-radius:999px;cursor:pointer;
  }
  .chip.active{background:var(--blue-soft);border-color:rgba(10,132,255,.32);color:var(--blue);}
  .hist-item{display:flex;align-items:flex-start;justify-content:space-between;gap:10px;padding:11px 0;border-top:1px solid var(--border);}
  .hist-item:first-child{border-top:none;padding-top:0;}
  .hist-body{min-width:0;flex:1;}
  .hist-meta{display:flex;align-items:center;gap:6px;flex-wrap:wrap;font-size:11px;color:var(--muted);margin-bottom:4px;}
  .badge{display:inline-flex;align-items:center;padding:2px 7px;border-radius:6px;font-size:10.5px;font-weight:700;background:var(--well2);color:var(--muted);}
  .badge.ios{background:var(--blue-soft);color:var(--blue);}
  .badge.and,.badge.pc{background:var(--green-soft);color:var(--green);}
  .hist-val{overflow-wrap:anywhere;word-break:break-word;font-size:13.5px;color:var(--txt);}
  .hist-val a{color:var(--blue);text-decoration:none;font-weight:600;}
  .empty{text-align:center;padding:18px 10px;color:var(--muted);font-size:13px;}

  .os-seg{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:5px;padding:4px;border-radius:13px;background:var(--well);border:1px solid var(--border);margin:2px 0 12px;}
  .os-seg button{display:flex;align-items:center;justify-content:center;gap:7px;min-height:40px;padding:6px;border:none;border-radius:9px;background:transparent;color:var(--muted);font:inherit;font-size:13px;font-weight:600;cursor:pointer;white-space:nowrap;}
  .os-seg button svg{width:16px;height:16px;flex-shrink:0;}
  .os-seg button.active{background:var(--card);color:var(--txt);box-shadow:0 1px 6px rgba(0,0,0,.15),inset 0 0 0 1px var(--border);}
  .os-seg button.active.ios{color:var(--blue);}
  .os-seg button.active.and{color:var(--green);}
  .pane{display:none;}
  .pane.active{display:grid;gap:11px;}
  .step{background:var(--well);border:1px solid var(--border);border-radius:15px;padding:14px;}
  .step-head{display:flex;align-items:center;gap:9px;margin-bottom:6px;}
  .step-num{width:24px;height:24px;border-radius:7px;display:grid;place-items:center;font-size:12px;font-weight:700;flex-shrink:0;background:var(--blue-soft);color:var(--blue);}
  .step-num.and{background:var(--green-soft);color:var(--green);}
  .step-head b{font-size:14px;color:var(--txt);}
  p,li{margin:4px 0;font-size:13px;color:var(--muted);line-height:1.5;}
  ol,ul{padding-left:18px;margin:5px 0 2px;}
  code.url-box{display:block;overflow-wrap:anywhere;word-break:break-all;font-family:ui-monospace,SFMono-Regular,Consolas,monospace;font-size:12px;background:var(--bg);color:var(--txt);padding:9px 11px;margin:7px 0;border-radius:10px;border:1px solid var(--border);}
  .row{display:flex;gap:8px;flex-wrap:wrap;align-items:center;margin-top:8px;}
  .sc-list{display:grid;gap:8px;margin-top:8px;}
  .sc-card{display:flex;align-items:center;gap:10px;padding:10px 12px;border-radius:13px;background:var(--card);border:1px solid var(--border);text-decoration:none;color:var(--txt);}
  .sc-ico{width:34px;height:34px;border-radius:10px;display:grid;place-items:center;flex-shrink:0;}
  .sc-ico.blue{background:var(--blue-soft);color:var(--blue);}
  .sc-ico.green{background:var(--green-soft);color:var(--green);}
  .sc-meta{min-width:0;flex:1;}
  .sc-meta b{display:block;font-size:13.5px;font-weight:600;color:var(--txt);}
  .sc-pill{padding:5px 11px;border-radius:8px;font-size:12px;font-weight:600;flex-shrink:0;}
  .sc-pill.blue{background:var(--blue);color:#fff;}
  .sc-pill.green{background:var(--green-soft);color:var(--green);}
  details{background:var(--well);border:1px solid var(--border);border-radius:13px;padding:11px 13px;}
  summary{cursor:pointer;font-size:13px;font-weight:600;color:var(--txt);}
</style>
</head>
<body>

<div class="sticky-nav">
  <div class="sticky-in">
    <header class="top-row">
      <div class="brand">
        <svg viewBox="0 0 512 512" aria-hidden="true">
          <defs>
            <linearGradient id="hg" x1="0%" y1="0%" x2="100%" y2="100%"><stop offset="0%" stop-color="#00C6FF"/><stop offset="50%" stop-color="#0072FF"/><stop offset="100%" stop-color="#3B26F2"/></linearGradient>
            <linearGradient id="hs" x1="0%" y1="0%" x2="100%" y2="0%"><stop offset="0%" stop-color="#fff" stop-opacity=".08"/><stop offset="100%" stop-color="#fff" stop-opacity=".85"/></linearGradient>
          </defs>
          <rect x="16" y="16" width="480" height="480" rx="116" fill="url(#hg)"/>
          <g fill="none" stroke="url(#hs)" stroke-linecap="round"><path d="M88 192C155 192 185 136 268 136 325 136 365 162 412 182" stroke-width="11"/><path d="M88 320C155 320 185 376 268 376 325 376 365 350 412 330" stroke-width="11"/></g>
          <path d="M146 168C215 168 315 212 408 256H236C202 222 174 190 146 168Z" fill="#fff"/>
          <path d="M146 344C215 344 315 300 408 256H236C202 290 174 322 146 344Z" fill="#CFE5FF"/>
        </svg>
        <div class="brand-meta">
          <div class="brand-title">
            <h1>AiroNotch</h1>
            <span id="os-detected-pill" class="os-chip">PWA</span>
          </div>
          <div class="brand-sub">{{{deviceNameHtml}}}</div>
        </div>
      </div>

      <div class="top-actions">
        <button type="button" class="mdns-pill" onclick="copyPortalMdns()" title="Copy mDNS link">
          <span id="conn-dot" class="dot"></span>
          <span class="mdns-host">{{{WebUtility.HtmlEncode(mdnsHostFqdn)}}}:{{{st.Port}}}</span>
        </button>
        <button id="lock-btn" type="button" class="lock-btn" onclick="logoutAndLock()" title="Lock session">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>
        </button>
      </div>
    </header>
  </div>
</div>

<main class="wrap">
  <div id="ip-banner" class="ip-banner">
    <b>Use permanent .local URL</b>
    <a class="btn sm ios" href="{{{WebUtility.HtmlEncode(portalMdnsUrl)}}}">Open mDNS URL</a>
  </div>

  <section id="view-sync" class="view active">
    <div class="hero-actions">
      <button type="button" class="act-card primary" onclick="pasteAndSend()">
        <span class="act-ico blue">
          <svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 19V5"/><path d="m5 12 7-7 7 7"/></svg>
        </span>
        <span class="act-txt"><b>Paste &amp; Send</b></span>
      </button>
      <button type="button" class="act-card emerald" onclick="copyFromPc()">
        <span class="act-ico green">
          <svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 5v14"/><path d="m19 12-7 7-7-7"/></svg>
        </span>
        <span class="act-txt"><b>Copy from PC</b></span>
      </button>
    </div>

    <div class="card">
      <div class="card-head">
        <div class="card-title">
          <div id="sync-ico" class="ico-box">
            <svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m17 2 4 4-4 4"/><path d="M3 11v-1a4 4 0 0 1 4-4h14"/><path d="m7 22-4-4 4-4"/><path d="M21 13v1a4 4 0 0 1-4 4H3"/></svg>
          </div>
          <h2>Clipboard</h2>
        </div>
      </div>

      <div class="ta-wrap">
        <textarea id="txt" rows="3" oninput="updateCount()" placeholder="Text, link, or OTP…"></textarea>
        <span id="char-count" class="char-count">0 chars</span>
      </div>

      <div class="compose-bar">
        <button id="btn-send-pc" type="button" class="btn ios grow" onclick="sendText()">
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m22 2-7 20-4-9-9-4Z"/><path d="M22 2 11 13"/></svg>
          <span>Send to PC</span>
        </button>
        <button type="button" class="btn" onclick="document.getElementById('txt').value='';updateCount();msg('');">Clear</button>
      </div>

      <label id="drop-zone" class="file-drop" for="file">
        <span class="file-drop-l">
          <span class="ico-box" style="width:32px;height:32px;border-radius:9px;">
            <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="3" width="18" height="18" rx="3"/><circle cx="9" cy="9" r="2"/><path d="m21 15-3.1-3.1a2 2 0 0 0-2.8 0L6 21"/></svg>
          </span>
          <b id="file-label">Send Photo or File</b>
        </span>
        <span class="btn sm">Browse</span>
        <input id="file" type="file" onchange="sendFile(this.files[0]);this.value='';">
      </label>

      <div id="prog-wrap" class="prog-wrap">
        <div class="prog-bar"><div id="prog-fill" class="prog-fill"></div></div>
        <div class="prog-meta"><span id="prog-label">Uploading…</span><span id="prog-pct">0%</span></div>
      </div>

      <div id="status" class="toast"></div>
    </div>

    <div id="os-quick-ios" class="os-tip">
      <div class="os-tip-l">
        <div class="ico-box">
          <svg width="16" height="16" viewBox="0 0 24 24" fill="currentColor"><path d="M16.37 12.66c-.03-2.97 2.42-4.4 2.53-4.47-1.38-2.02-3.53-2.3-4.29-2.33-1.8-.19-3.55 1.08-4.47 1.08-.93 0-2.34-1.06-3.86-1.03-1.97.03-3.8 1.15-4.81 2.91-2.08 3.6-.53 8.9 1.46 11.8.99 1.42 2.15 3.01 3.68 2.95 1.49-.06 2.05-.95 3.85-.95 1.79 0 2.31.95 3.86.91 1.6-.03 2.6-1.44 3.57-2.87 1.14-1.64 1.6-3.25 1.62-3.33-.04-.02-3.1-1.18-3.14-4.67ZM13.45 4.21c.8-.98 1.35-2.32 1.2-3.68-1.16.05-2.6.78-3.43 1.74-.74.85-1.39 2.24-1.22 3.55 1.3.1 2.63-.65 3.45-1.61Z"/></svg>
        </div>
        <b>iPhone Shortcuts</b>
      </div>
      <button type="button" class="btn sm ios" onclick="openOsGuide('ios')">Setup</button>
    </div>

    <div id="os-quick-and" class="os-tip" style="display:none;">
      <div class="os-tip-l">
        <div class="ico-box and">
          <svg width="16" height="16" viewBox="0 0 24 24" fill="currentColor"><path d="M17.6 9.48l1.84-3.18a.45.45 0 0 0-.78-.45l-1.86 3.22a11.3 11.3 0 0 0-9.6 0L5.34 5.85a.45.45 0 1 0-.78.45l1.84 3.18A10.7 10.7 0 0 0 1 18.5h22a10.7 10.7 0 0 0-5.4-9.02ZM7.5 15.25a1 1 0 1 1 0-2 1 1 0 0 1 0 2Zm9 0a1 1 0 1 1 0-2 1 1 0 0 1 0 2Z"/></svg>
        </div>
        <b>Android Web App</b>
      </div>
      <button type="button" class="btn sm and" onclick="openOsGuide('and')">Setup</button>
    </div>

    <div class="card">
      <div class="card-head" style="margin-bottom:8px;">
        <div class="card-title">
          <div class="ico-box and">
            <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 7v5l3 2"/><circle cx="12" cy="12" r="9"/></svg>
          </div>
          <h2>Recent</h2>
        </div>
        <button type="button" class="btn sm" onclick="loadHist()">Refresh</button>
      </div>
      <div id="hist-preview"><div class="empty">Empty</div></div>
    </div>
  </section>

  <section id="view-history" class="view">
    <div class="card">
      <div class="card-head">
        <div class="card-title">
          <div class="ico-box and">
            <svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M3 12a9 9 0 1 0 3-6.7L3 8"/><path d="M3 3v5h5"/><path d="M12 7v5l3 2"/></svg>
          </div>
          <h2>Recent</h2>
        </div>
        <button type="button" class="btn sm" onclick="loadHist()">Refresh</button>
      </div>

      <div class="chips" role="group" aria-label="Filter recent items">
        <button type="button" class="chip active" onclick="setHistFilter('all', this)">All</button>
        <button type="button" class="chip" onclick="setHistFilter('text', this)">Text</button>
        <button type="button" class="chip" onclick="setHistFilter('link', this)">Links</button>
        <button type="button" class="chip" onclick="setHistFilter('file', this)">Files</button>
      </div>

      <div id="hist"><div class="empty">Empty</div></div>
    </div>
  </section>

  <section id="view-guide" class="view">
    <div class="card">
      <div class="card-head">
        <div class="card-title">
          <div class="ico-box">
            <svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="5" y="2" width="14" height="20" rx="3"/><path d="M12 18h.01"/></svg>
          </div>
          <h2>Setup</h2>
        </div>
      </div>

      <div class="os-seg" role="tablist" aria-label="Choose mobile OS">
        <button id="tab-ios" type="button" class="active ios" onclick="setPlatform('ios')">
          <svg viewBox="0 0 24 24" fill="currentColor"><path d="M16.37 12.66c-.03-2.97 2.42-4.4 2.53-4.47-1.38-2.02-3.53-2.3-4.29-2.33-1.8-.19-3.55 1.08-4.47 1.08-.93 0-2.34-1.06-3.86-1.03-1.97.03-3.8 1.15-4.81 2.91-2.08 3.6-.53 8.9 1.46 11.8.99 1.42 2.15 3.01 3.68 2.95 1.49-.06 2.05-.95 3.85-.95 1.79 0 2.31.95 3.86.91 1.6-.03 2.6-1.44 3.57-2.87 1.14-1.64 1.6-3.25 1.62-3.33-.04-.02-3.1-1.18-3.14-4.67ZM13.45 4.21c.8-.98 1.35-2.32 1.2-3.68-1.16.05-2.6.78-3.43 1.74-.74.85-1.39 2.24-1.22 3.55 1.3.1 2.63-.65 3.45-1.61Z"/></svg>
          <span>iPhone</span>
        </button>
        <button id="tab-and" type="button" class="" onclick="setPlatform('and')">
          <svg viewBox="0 0 24 24" fill="currentColor"><path d="M17.6 9.48l1.84-3.18a.45.45 0 0 0-.78-.45l-1.86 3.22a11.3 11.3 0 0 0-9.6 0L5.34 5.85a.45.45 0 1 0-.78.45l1.84 3.18A10.7 10.7 0 0 0 1 18.5h22a10.7 10.7 0 0 0-5.4-9.02ZM7.5 15.25a1 1 0 1 1 0-2 1 1 0 0 1 0 2Zm9 0a1 1 0 1 1 0-2 1 1 0 0 1 0 2Z"/></svg>
          <span>Android</span>
        </button>
      </div>

      <div id="pane-ios" class="pane active">
        <div class="step">
          <div class="step-head"><span class="step-num">1</span><b>Shortcut URL</b></div>
          <code id="ep" class="url-box">{{{WebUtility.HtmlEncode(clipUrl)}}}</code>
          <div class="row">
            <button type="button" class="btn ios" onclick="copyEndpoint('setup-msg')">Copy URL</button>
          </div>
          <div id="setup-msg" class="toast"></div>
        </div>

        <div class="step">
          <div class="step-head"><span class="step-num">2</span><b>Apple Shortcuts</b></div>
          <div class="sc-list">
            {{{bundledBtns}}}
          </div>
        </div>

        <div class="step">
          <div class="step-head"><span class="step-num">3</span><b>Quick Tips</b></div>
          <ul>
            <li>Paste the URL above when adding each shortcut.</li>
            <li>Allow <i>Local Network</i> when iOS prompts.</li>
            <li>Optional: Back Tap or Safari → Add to Home Screen.</li>
          </ul>
        </div>

        <details>
          <summary>Manual Shortcut Actions</summary>
          <ol>
            <li><b>Send to PC:</b> <i>URL</i> → <i>Get Clipboard</i> → <i>Get Contents of URL</i> (<code>POST</code>, Body: <code>File</code>).</li>
            <li><b>Copy from PC:</b> <i>URL</i> → <i>Get Contents of URL</i> (<code>GET</code>) → <i>Set Clipboard</i>.</li>
          </ol>
        </details>
      </div>

      <div id="pane-and" class="pane">
        <div class="step">
          <div class="step-head"><span class="step-num and">1</span><b>Chrome Web App</b></div>
          <code id="ep-portal" class="url-box">{{{WebUtility.HtmlEncode(portalMdnsUrl)}}}</code>
          <div class="row">
            <button id="pwa-install-btn" type="button" class="btn and" style="display:none;" onclick="installAndroidWebApp()">Install App</button>
            <button type="button" class="btn soft-and" onclick="copyTextAndReport(PORTAL_URL,'and-msg','URL copied')">Copy URL</button>
          </div>
          <div id="and-msg" class="toast ok"></div>
        </div>

        <div class="step">
          <div class="step-head"><span class="step-num and">2</span><b>Usage</b></div>
          <ul>
            <li>Chrome ⋮ → <b>Add to Home screen</b>.</li>
            <li>Use <b>Paste &amp; Send</b> or <b>Copy from PC</b> anytime.</li>
          </ul>
        </div>

        <details>
          <summary>HTTP Shortcuts / Tasker</summary>
          <ol>
            <li><b>Send:</b> <code>POST</code> custom text (<code>Content-Type: text/plain</code>).</li>
            <li><b>Copy:</b> <code>GET</code> → copy response to clipboard.</li>
          </ol>
          <div class="row">
            <button type="button" class="btn sm soft-and" onclick="copyEndpoint('and-msg')">Copy Endpoint</button>
          </div>
        </details>
      </div>
    </div>
  </section>
</main>

<nav class="ios-dock" role="tablist" aria-label="Navigation dock">
  <button id="nav-sync" type="button" class="nav-tab active" role="tab" aria-selected="true" onclick="setSection('sync')">
    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/><rect x="8" y="2" width="8" height="4" rx="1"/><path d="m9 14 2 2 4-4"/></svg>
    <span>Sync</span>
  </button>
  <button id="nav-history" type="button" class="nav-tab" role="tab" aria-selected="false" onclick="setSection('history')">
    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M3 12a9 9 0 1 0 3-6.7L3 8"/><path d="M3 3v5h5"/><path d="M12 7v5l3 2"/></svg>
    <span>Recent</span>
    <span id="hist-badge" class="nav-count">0</span>
  </button>
  <button id="nav-guide" type="button" class="nav-tab" role="tab" aria-selected="false" onclick="setSection('guide')">
    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="9"/><path d="M12 16v-4"/><path d="M12 8h.01"/></svg>
    <span>Setup</span>
  </button>
</nav>

<script>
const TOK = {{{tokJs}}};
const EP = {{{hostUrlJs}}};
const PORTAL_URL = {{{portalUrlJs}}};
const MDNS_HOST = {{{mdnsHostJs}}};
const PIN_ACTIVE = {{{pinActiveJs}}};
const Q = TOK ? '?t='+encodeURIComponent(TOK) : '';
let histFilter = 'all';
let HIST = [];
let deferredPrompt = null;

const esc = s => String(s || '').replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/"/g,'&quot;');

if ('serviceWorker' in navigator) {
  navigator.serviceWorker.register('/sw.js' + Q).catch(() => {});
}
if (PIN_ACTIVE) {
  document.getElementById('lock-btn').classList.add('show');
}

function detectMobileOs(){
  const ua = navigator.userAgent || '';
  if (/Android/i.test(ua)) return 'and';
  if (/iPhone|iPad|iPod/i.test(ua) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1)) return 'ios';
  return 'pc';
}

function applyOsAwareUi(os){
  const pill = document.getElementById('os-detected-pill');
  const qIos = document.getElementById('os-quick-ios');
  const qAnd = document.getElementById('os-quick-and');
  const sendBtn = document.getElementById('btn-send-pc');
  const syncIco = document.getElementById('sync-ico');
  if (os === 'and'){
    pill.textContent = 'Android';
    pill.className = 'os-chip and';
    qIos.style.display = 'none';
    qAnd.style.display = 'flex';
    sendBtn.className = 'btn and grow';
    syncIco.className = 'ico-box and';
    setPlatform('and');
  } else if (os === 'ios'){
    pill.textContent = 'iPhone · iOS';
    pill.className = 'os-chip';
    qIos.style.display = 'flex';
    qAnd.style.display = 'none';
    sendBtn.className = 'btn ios grow';
    syncIco.className = 'ico-box';
    setPlatform('ios');
  } else {
    pill.textContent = 'Web PWA';
    pill.className = 'os-chip';
    qIos.style.display = 'flex';
    qAnd.style.display = 'flex';
    setPlatform('ios');
  }
}

function setSection(name){
  for (const id of ['sync','history','guide']){
    const active = id === name;
    document.getElementById('nav-'+id).className = active ? 'nav-tab active' : 'nav-tab';
    document.getElementById('nav-'+id).setAttribute('aria-selected', active ? 'true' : 'false');
    document.getElementById('view-'+id).className = active ? 'view active' : 'view';
  }
  window.scrollTo({top:0, behavior:'instant'});
}

document.addEventListener('focusin', e => {
  if (e.target && (e.target.tagName === 'TEXTAREA' || e.target.tagName === 'INPUT'))
    document.body.classList.add('kb-open');
});
document.addEventListener('focusout', () => {
  setTimeout(() => {
    const a = document.activeElement;
    if (!a || (a.tagName !== 'TEXTAREA' && a.tagName !== 'INPUT'))
      document.body.classList.remove('kb-open');
  }, 60);
});

function setPlatform(p){
  const ios = p === 'ios';
  document.getElementById('tab-ios').className = ios ? 'active ios' : '';
  document.getElementById('tab-and').className = !ios ? 'active and' : '';
  document.getElementById('pane-ios').className = ios ? 'pane active' : 'pane';
  document.getElementById('pane-and').className = !ios ? 'pane active' : 'pane';
}

function openOsGuide(p){
  setPlatform(p);
  setSection('guide');
  window.scrollTo({top:0, behavior:'smooth'});
}

function msg(s, ok=true){
  const el = document.getElementById('status');
  el.textContent = s;
  el.className = ok ? 'toast ok' : 'toast';
}

function updateCount(){
  const n = document.getElementById('txt').value.length;
  document.getElementById('char-count').textContent = n + (n === 1 ? ' char' : ' chars');
}

function copyFallback(text){
  const ta = document.createElement('textarea');
  ta.value = text;
  ta.style.position = 'fixed'; ta.style.opacity = '0';
  document.body.appendChild(ta); ta.focus(); ta.select();
  let ok = false; try { ok = document.execCommand('copy'); } catch {}
  document.body.removeChild(ta); return ok;
}
async function copyTextSafe(text){
  try { if (navigator.clipboard && window.isSecureContext) { await navigator.clipboard.writeText(text); return true; } } catch {}
  return copyFallback(text);
}
async function copyTextAndReport(text, targetId, okMsg){
  const box = document.getElementById(targetId);
  if (await copyTextSafe(text)) box.textContent = okMsg;
  else box.textContent = 'Long-press the URL box above and tap Copy.';
}
async function copyEndpoint(targetId){
  await copyTextAndReport(EP, targetId || 'setup-msg', 'PC mDNS URL copied — paste when prompted in Step 2.');
}
async function copyPortalMdns(){
  const ok = await copyTextSafe(PORTAL_URL);
  msg(ok ? ('Copied mDNS link: ' + PORTAL_URL) : ('mDNS link: ' + PORTAL_URL), ok);
}
async function logoutAndLock(){
  try { await fetch('/api/auth/logout' + Q, {method:'POST'}); } catch {}
  location.replace('/' + Q);
}

window.addEventListener('beforeinstallprompt', (e) => {
  e.preventDefault();
  deferredPrompt = e;
  const btn = document.getElementById('pwa-install-btn');
  if (btn) btn.style.display = 'inline-flex';
});
async function installAndroidWebApp(){
  if (!deferredPrompt) return;
  deferredPrompt.prompt();
  await deferredPrompt.userChoice;
  deferredPrompt = null;
  document.getElementById('pwa-install-btn').style.display = 'none';
}

if (/^\d{1,3}(\.\d{1,3}){3}$/.test(location.hostname)){
  document.getElementById('ip-banner').className = 'ip-banner show';
}
applyOsAwareUi(detectMobileOs());

async function pasteAndSend(){
  try{
    if (navigator.clipboard && navigator.clipboard.readText){
      const clip = await navigator.clipboard.readText();
      if (clip && clip.trim()){
        document.getElementById('txt').value = clip;
        updateCount();
        return await sendText();
      }
    }
  }catch{}
  const box = document.getElementById('txt');
  box.focus();
  msg('Tap Paste in the box below, then tap Send to PC.', false);
}

async function sendText(){
  const v = document.getElementById('txt').value;
  if(!v.trim()) return msg('Enter or paste text or a link first.', false);
  const r = await fetch('/clip'+Q, {method:'POST', headers:{'Content-Type':'text/plain; charset=utf-8'}, body:v});
  if (r.status === 401){ location.reload(); return; }
  msg(await r.text(), r.ok);
  if(r.ok){ document.getElementById('txt').value = ''; updateCount(); }
  loadHist();
}

function sendFile(f){
  if(!f) return;
  const lbl = document.getElementById('file-label');
  const pw = document.getElementById('prog-wrap');
  const pf = document.getElementById('prog-fill');
  const pl = document.getElementById('prog-label');
  const pp = document.getElementById('prog-pct');
  lbl.textContent = 'Sending ' + f.name + '…';
  pw.className = 'prog-wrap show';
  pf.style.width = '0%';
  pl.textContent = f.name;
  pp.textContent = '0%';

  const xhr = new XMLHttpRequest();
  xhr.open('POST', '/clip' + Q, true);
  xhr.upload.onprogress = (ev) => {
    if (ev.lengthComputable){
      const pct = Math.min(100, Math.round((ev.loaded / ev.total) * 100));
      pf.style.width = pct + '%';
      pp.textContent = pct + '%';
    }
  };
  xhr.onload = () => {
    if (xhr.status === 401){ location.reload(); return; }
    lbl.textContent = 'Send Photo or File to PC';
    setTimeout(() => { pw.className = 'prog-wrap'; }, 900);
    msg(xhr.responseText || (xhr.status < 300 ? 'Sent to PC' : 'Upload failed'), xhr.status >= 200 && xhr.status < 300);
    loadHist();
  };
  xhr.onerror = () => {
    lbl.textContent = 'Send Photo or File to PC';
    pw.className = 'prog-wrap';
    msg('Network error while uploading file.', false);
  };
  const fd = new FormData();
  fd.append('file', f, f.name);
  xhr.send(fd);
}

const dz = document.getElementById('drop-zone');
if (dz){
  ['dragenter','dragover'].forEach(ev => dz.addEventListener(ev, e => { e.preventDefault(); dz.classList.add('dragover'); }));
  ['dragleave','drop'].forEach(ev => dz.addEventListener(ev, e => { e.preventDefault(); dz.classList.remove('dragover'); }));
  dz.addEventListener('drop', e => { const f = e.dataTransfer?.files?.[0]; if (f) sendFile(f); });
}

async function copyFromPc(){
  const r = await fetch('/clip'+Q);
  if (r.status === 401){ location.reload(); return; }
  if(r.status === 204) return msg('PC clipboard is empty — press Ctrl+C on Windows first.', false);
  const ct = r.headers.get('content-type') || '';
  if(ct.startsWith('text/')){
    const t = await r.text();
    const box = document.getElementById('txt');
    box.value = t; updateCount();
    if (await copyTextSafe(t)) msg('Copied PC clipboard to your phone.', true);
    else { box.select(); msg('Loaded PC clipboard into box — tap Copy.', false); }
  } else {
    const b = await r.blob();
    const u = URL.createObjectURL(b);
    window.open(u, '_blank');
    msg('Opened PC clipboard media in new tab.', true);
  }
}

async function copyHistItem(idx, btnEl){
  const it = HIST[idx];
  if(!it || !it.text) return;
  if(await copyTextSafe(it.text)){
    msg('Copied "' + it.title + '" to phone clipboard.', true);
    if (btnEl){ const old = btnEl.textContent; btnEl.textContent = 'Copied ✓'; setTimeout(() => { btnEl.textContent = old; }, 1400); }
  } else {
    const box = document.getElementById('txt');
    box.value = it.text; updateCount(); box.select();
    setSection('sync');
    msg('Loaded item into box — tap Copy.', false);
  }
}

function setHistFilter(f, btn){
  histFilter = f;
  for (const el of document.querySelectorAll('.chip')) el.classList.remove('active');
  if (btn) btn.classList.add('active');
  document.getElementById('hist').innerHTML = renderHistRows(filteredHist());
}

function filteredHist(){
  if (histFilter === 'link') return HIST.filter(it => it.isLink);
  if (histFilter === 'file') return HIST.filter(it => it.isImage || it.isFile);
  if (histFilter === 'text') return HIST.filter(it => !it.isLink && !it.isImage && !it.isFile);
  return HIST;
}

function renderHistRows(items){
  if(!items.length) return '<div class="empty">No matching clipboard items yet — share from phone or press Ctrl+C on PC.</div>';
  return items.map((it) => {
    const origIdx = HIST.indexOf(it);
    const t = esc(it.title);
    const src = String(it.source || '').toLowerCase();
    const cls = src.includes('iphone') || src.includes('ios') ? 'ios' : (src.includes('android') ? 'and' : 'pc');
    const val = it.isLink
      ? `<a href="${esc(it.text)}" target="_blank" rel="noopener">${t}</a>`
      : (it.isImage || it.isFile ? `<a href="/api/item/${encodeURIComponent(it.id)}${Q}" target="_blank">${t}</a>` : t);
    const act = (!it.isImage && !it.isFile && it.text)
      ? `<button type="button" class="btn sm" onclick="copyHistItem(${origIdx}, this)">Copy</button>` : '';
    return `<div class="hist-item"><div class="hist-body"><div class="hist-meta"><span class="badge ${cls}">${esc(it.source)}</span><span class="badge">${esc(it.kind)}</span><span>${esc(it.time)}</span><span>· ${esc(it.size)}</span></div><div class="hist-val">${val}</div></div>${act}</div>`;
  }).join('');
}

async function loadHist(){
  try{
    const r = await fetch('/api/state'+Q);
    if (r.status === 401){ location.reload(); return; }
    if (!r.ok) throw new Error('offline');
    const d = await r.json();
    document.getElementById('conn-dot').className = 'dot';
    HIST = d.history || [];
    const hb = document.getElementById('hist-badge');
    hb.textContent = String(HIST.length);
    hb.style.display = HIST.length > 0 ? 'inline-flex' : 'none';
    document.getElementById('hist').innerHTML = renderHistRows(filteredHist());
    document.getElementById('hist-preview').innerHTML = renderHistRows(HIST.slice(0, 3));
  }catch{
    document.getElementById('conn-dot').className = 'dot err';
  }
}
loadHist();
setInterval(loadHist, 5000);
</script>
</body>
</html>
""";
    }
}