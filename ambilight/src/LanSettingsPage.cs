namespace QuietAmbilight
{
    internal static class LanSettingsPage
    {
        public const string Html = @"<!doctype html>
<html lang='de'><head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'>
<title>Quiet Ambilight</title><style>
:root{color-scheme:dark;--bg:#071019;--panel:#112130;--text:#f5f8fb;--muted:#9db0c2;--accent:#62d9ff;--ok:#50e3a4}*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--text);font:16px system-ui,sans-serif}main{max-width:980px;margin:auto;padding:28px}h1{margin:0 0 6px}p{color:var(--muted)}section{background:var(--panel);border:1px solid #2c4358;border-radius:18px;padding:22px;margin:18px 0}.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(210px,1fr));gap:15px}label{display:flex;flex-direction:column;gap:6px;color:#c9d7e3}input,select,button{font:inherit;color:var(--text);background:#09131d;border:2px solid #314a60;border-radius:10px;padding:11px}input[type=checkbox]{width:24px;height:24px}.toggle{flex-direction:row;align-items:center;justify-content:space-between}button{cursor:pointer;font-weight:700}.primary{background:var(--accent);color:#031019;border-color:var(--accent)}.tests{display:flex;flex-wrap:wrap;gap:10px;margin-top:16px}#message{position:sticky;bottom:12px;background:#0c1a27;border:1px solid #38546c;border-radius:12px;padding:14px;color:var(--ok)}</style></head>
<body><main><h1>Quiet Ambilight</h1><p>Temporäre Web-Einrichtung. Die Seite wird nach zehn Minuten automatisch abgeschaltet.</p>
<section><h2>WLED und Streifen</h2><div class='grid'>
<label class='toggle'>Ambilight aktiv<input id='outputEnabled' type='checkbox'></label><label>WLED-IP<input id='wledIp'></label><label>UDP-Port<input id='wledPort' type='number'></label>
<label>LEDs oben<input id='ledTop' type='number'></label><label>LEDs rechts<input id='ledRight' type='number'></label><label>LEDs unten<input id='ledBottom' type='number'></label><label>LEDs links<input id='ledLeft' type='number'></label>
<label>Erste LED<select id='startCorner'><option value='0'>Oben links</option><option value='1'>Oben rechts</option><option value='2'>Unten rechts</option><option value='3'>Unten links</option></select></label><label class='toggle'>Im Uhrzeigersinn<input id='clockwise' type='checkbox'></label></div>
<div class='tests'><button id='wledCheck'>WLED-Verbindung prüfen</button><button data-color='red'>Rot</button><button data-color='green'>Grün</button><button data-color='blue'>Blau</button><button data-color='white'>Weiß</button><button data-color='off'>Aus</button><button data-color='sides'>LED-Seiten prüfen</button></div><p id='wledCheckResult' role='status'></p></section>
<section><h2>Bild und Reaktion</h2><label class='toggle'>Filmränder automatisch verfolgen<input id='followMovieEdges' type='checkbox'></label><p>Bei schwarzen Balken folgt der Streifen dem sichtbaren Bild, etwa bei 21:9 oder 4:3.</p><label class='toggle'>Flächenabtastung (PPI)<input id='ppiAreaSampling' type='checkbox'></label><p>Mehrere nahe Messblöcke glätten einzelne Farbspitzen und Übergänge.</p><p id='captureStatus' role='status'></p><div class='grid'><label>Ziel-FPS<input id='targetFps' type='number'></label><label>Abtastschritt<input id='sampleStride' type='number'></label><label>Helligkeit %<input id='brightness' type='number'></label><label>Glättung %<input id='smoothing' type='number'></label><label>PPI-Messpunkte<input id='ppiZones' type='number'></label><label>Randtiefe %<input id='bandPercent' type='number'></label><label class='toggle'>HDR/PQ<input id='hdr' type='checkbox'></label><label>HDR-Referenz nits<input id='hdrReferenceNits' type='number'></label></div></section>
<section><h2>Home Assistant · MQTT</h2><div class='grid'><label class='toggle'>MQTT aktiv<input id='mqttEnabled' type='checkbox'></label><label>Broker / Host<input id='mqttHost'></label><label>Port<input id='mqttPort' type='number'></label><label>Benutzer<input id='mqttUsername'></label><label>Passwort<input id='mqttPassword' type='password' placeholder='leer = unverändert'></label><label class='toggle'>Passwort löschen<input id='clearMqttPassword' type='checkbox'></label><label>Client-ID<input id='mqttClientId'></label><label>Basistopic<input id='mqttBaseTopic'></label><label>Discovery-Präfix<input id='mqttDiscoveryPrefix'></label><label class='toggle'>TLS<input id='mqttTls' type='checkbox'></label></div></section>
<div class='tests'><button id='save' disabled class='primary'>Speichern und Dienst neu laden</button><button id='stop'>Web-Einrichtung beenden</button></div><div id='message'>Zugangscode eingeben …</div></main>
<script>
(function () {
  'use strict';
  const byId = id => document.getElementById(id);
  const code = sessionStorage.getItem('quietLanCode') || prompt('8-stelligen Code vom Fernseher eingeben:') || '';
  sessionStorage.setItem('quietLanCode', code);
  const numbers = {
    wledPort:[1,65535], ledTop:[0,490], ledRight:[0,490], ledBottom:[0,490], ledLeft:[0,490],
    startCorner:[0,3], targetFps:[0,120], sampleStride:[1,12], brightness:[1,100],
    smoothing:[0,99], ppiZones:[4,73], bandPercent:[1,25], hdrReferenceNits:[100,4000], mqttPort:[1,65535]
  };
  const switches = ['outputEnabled','clockwise','hdr','followMovieEdges','ppiAreaSampling','mqttEnabled','mqttTls'];
  const strings = ['wledIp','mqttHost','mqttUsername','mqttClientId','mqttBaseTopic','mqttDiscoveryPrefix'];
  const message = value => { byId('message').textContent = value; };
  let current, statusTimer;

  async function request(path, data) {
    const response = await fetch(path, {
      method: data === undefined ? 'GET' : 'POST',
      headers: {'Content-Type':'application/json','X-Quiet-Lan-Code':code},
      body: data === undefined ? undefined : JSON.stringify(data)
    });
    if (response.status === 403) {
      sessionStorage.removeItem('quietLanCode');
      clearInterval(statusTimer);
      byId('save').disabled = true;
      throw new Error('Code falsch oder Web-Einrichtung abgelaufen. Seite neu öffnen.');
    }
    if (!response.ok) throw new Error('HTTP ' + response.status);
    return response.json();
  }

  function render(config) {
    current = config;
    Object.keys(numbers).concat(strings).forEach(id => { byId(id).value = config[id]; });
    switches.forEach(id => { byId(id).checked = !!config[id]; });
    byId('mqttPassword').value = '';
    byId('clearMqttPassword').checked = false;
  }

  async function status() {
    try {
      const s = await request('/api/status');
      const topBottom = s.movieInsetPercent || 0, leftRight = s.movieSideInsetPercent || 0;
      const source = {ppi:'PPI',video:'Video',waiting:'Warte auf Bild',disabled:'Aus'}[s.backend] || s.backend;
      byId('captureStatus').textContent = source + ' · ' + s.fps + ' FPS' +
        (topBottom || leftRight ? ' · Filmränder oben/unten ' + topBottom + ' %, links/rechts ' + leftRight + ' %' : '') +
        (s.ppi && s.ppi.areaSampling ? ' · Flächenabtastung aktiv' : '');
    } catch (error) {
      byId('captureStatus').textContent = error.message;
    }
  }

  async function save() {
    const button = byId('save');
    if (!current || button.disabled) return;
    try {
      const values = {};
      for (const [id, range] of Object.entries(numbers)) {
        const field = byId(id), raw = field.value, value = Number(raw);
        if (!raw || !Number.isInteger(value) || value < range[0] || value > range[1]) {
          field.focus();
          throw new Error('Wert für ' + field.closest('label').textContent.trim() +
            ': ' + range[0] + ' bis ' + range[1] + ' eingeben.');
        }
        values[id] = value;
      }
      if (values.ledTop + values.ledRight + values.ledBottom + values.ledLeft > 490)
        throw new Error('Die Summe der LEDs darf höchstens 490 betragen.');
      switches.forEach(id => { values[id] = byId(id).checked; });
      strings.forEach(id => { values[id] = byId(id).value.trim(); });
      const changes = Object.fromEntries(Object.entries(values).filter(([id, value]) => value !== current[id]));
      const password = byId('mqttPassword').value.trim();
      if (password) changes.mqttPassword = password;
      if (byId('clearMqttPassword').checked) changes.clearMqttPassword = true;
      if (!Object.keys(changes).length) { message('Keine Änderungen.'); return; }
      button.disabled = true;
      message('Speichere …');
      render(await request('/api/config', changes));
      message('Gespeichert. Der Dienst lädt die Einstellungen neu.');
      status();
    } catch (error) {
      message(error.message);
    } finally {
      button.disabled = !sessionStorage.getItem('quietLanCode');
    }
  }

  byId('save').onclick = save;
  byId('wledCheck').onclick = async function () {
    const button = byId('wledCheck'), result = byId('wledCheckResult');
    button.disabled = true;
    result.textContent = 'Prüfe die Verbindung vom Fernseher zu WLED …';
    try {
      const status = await request('/api/wled/check');
      const states = {
        thisTv:'WLED empfängt Live-Daten von diesem Fernseher.',
        otherSender:'WLED empfängt Live-Daten von einem anderen Gerät.',
        inactive:'WLED antwortet. Es empfängt gerade keine Live-Daten.',
        unidentified:'WLED empfängt Live-Daten. Die Quelle ist unbekannt.',
        unconfigured:'Bitte zuerst WLED-IP und LED-Anzahl speichern.',
        unreachable:'WLED antwortet von diesem Fernseher aus nicht.',
        unexpected:'Das Ziel liefert keine lesbare WLED-Antwort.'
      };
      result.textContent = states[status.state] || 'WLED-Status unbekannt.';
      if (status.controllerLeds > 0 && status.controllerLeds !== status.configuredLeds)
        result.textContent += ' LEDs: Quiet Ambilight ' + status.configuredLeds + ', WLED ' + status.controllerLeds + '.';
    } catch (error) {
      result.textContent = error.message;
    } finally { button.disabled = false; }
  };
  byId('stop').onclick = async function () {
    try {
      await request('/api/lan/stop', {});
      clearInterval(statusTimer);
      byId('save').disabled = true;
      byId('stop').disabled = true;
      message('Web-Einrichtung beendet.');
    } catch (error) { message(error.message); }
  };

  document.querySelectorAll('[data-color]').forEach(button => {
    button.onclick = async function () {
      try {
        const color = button.getAttribute('data-color');
        await request('/api/test', {color});
        message(color === 'sides' ? 'Oben rot · rechts grün · unten blau · links gelb (5 s)' : 'WLED-Test gesendet.');
      } catch (error) { message(error.message); }
    };
  });

  request('/api/config').then(config => {
    render(config);
    byId('save').disabled = false;
    message('Konfiguration geladen.');
    status();
    statusTimer = setInterval(status, 1800);
  }).catch(error => message(error.message));
}());
</script></body></html>";
    }
}
