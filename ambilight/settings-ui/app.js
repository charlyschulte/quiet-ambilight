(function () {
  'use strict';
  var serviceId = 'org.quiethome.ambilight';
  var servicePort = 'quiet-ambilight-settings';
  var replyPort;
  var requests = Object.create(null);
  var nextRequestId = 0;
  var numberFields = ['wledPort','ledTop','ledRight','ledBottom','ledLeft','startCorner','targetFps','sampleStride','brightness','smoothing','ppiZones','bandPercent','hdrReferenceNits','mqttPort'];
  var boolFields = ['outputEnabled','clockwise','hdr','followMovieEdges','ppiAreaSampling','mqttEnabled','mqttTls','clearMqttPassword'];
  var stringFields = ['wledIp','mqttHost','mqttUsername','mqttPassword','mqttClientId','mqttBaseTopic','mqttDiscoveryPrefix'];
  var lanAction = false;
  var lanRevision = 0;
  var screenTestOverlay = null;
  var screenTestTimer = null;
  var screenTestIndex = 0;
  var screenTests = ['#000', '#fff', '#f00', '#0f0', '#00f',
    'linear-gradient(#fff,#fff) center/98% 98% no-repeat,#000',
    'linear-gradient(to bottom,#000 0 12%,#fff 12% 100%)',
    'linear-gradient(to left,#000 0 12%,#fff 12% 100%)',
    'linear-gradient(to top,#000 0 12%,#fff 12% 100%)',
    'linear-gradient(to right,#000 0 12%,#fff 12% 100%)'];

  function onServiceReply(items, sender) {
    if (!sender || sender.appId !== serviceId || sender.messagePortName !== servicePort || !sender.isTrusted) return;
    var reply = Object.create(null);
    items.forEach(function (item) { reply[item.key] = item.value; });
    var finish = requests[reply.id];
    if (!finish) return;

    var response;
    try { response = JSON.parse(reply.body); }
    catch (_) { finish(new Error('Ungültige Antwort vom Dienst')); return; }
    var status = Number(reply.status);
    if (status >= 200 && status < 300) finish(null, response);
    else finish(new Error((response && response.error) || 'Dienstfehler ' + status));
  }

  function request(method, path, data, done) {
    var id = String(++nextRequestId);
    var timer = setTimeout(function () {
      finish(new Error('Der Dienst antwortet nicht.'));
    }, 3500);
    function finish(err, result) {
      if (!requests[id]) return;
      delete requests[id];
      clearTimeout(timer);
      done(err, result);
    }
    requests[id] = finish;

    try {
      if (!replyPort) {
        var local = tizen.messageport.requestTrustedLocalMessagePort('quiet-ambilight-replies');
        local.addMessagePortListener(onServiceReply);
        replyPort = local;
      }
      var remote = tizen.messageport.requestTrustedRemoteMessagePort(serviceId, servicePort);
      remote.sendMessage([
        {key:'id', value:id},
        {key:'method', value:method},
        {key:'path', value:path},
        {key:'body', value:JSON.stringify(data || {})}
      ], replyPort);
    } catch (e) { finish(new Error('Dienst nicht erreichbar' + (e.name ? ' (' + e.name + ')' : ''))); }
  }

  function launchService() {
    try {
      if (window.tizen && tizen.application) {
        tizen.application.launch(serviceId, function () { setTimeout(load, 500); }, function () { setTimeout(load, 800); });
      } else load();
    } catch (e) { load(); }
  }

  function load() {
    request('GET', '/api/config', null, function (err, c) {
      if (err) { connection(false); setMessage(err.message); setTimeout(load, 1200); return; }
      connection(true);
      numberFields.forEach(function (id) { if (c[id] !== undefined) document.getElementById(id).value = c[id]; });
      boolFields.forEach(function (id) { if (c[id] !== undefined) document.getElementById(id).checked = !!c[id]; });
      stringFields.forEach(function (id) { if (id !== 'mqttPassword' && c[id] !== undefined) document.getElementById(id).value = c[id]; });
      setMessage(c.mqttPasswordSet ? 'MQTT-Passwort ist gespeichert und wird nicht angezeigt.' : 'Konfiguration geladen.');
      pollStatus();
    });
  }

  function save() {
    var c = {};
    numberFields.forEach(function (id) { c[id] = parseInt(document.getElementById(id).value || '0', 10); });
    boolFields.forEach(function (id) { c[id] = document.getElementById(id).checked; });
    stringFields.forEach(function (id) { c[id] = document.getElementById(id).value.trim(); });
    setMessage('Speichere …');
    request('POST', '/api/config', c, function (err) {
      if (err) setMessage(err.message); else {
        document.getElementById('mqttPassword').value = '';
        document.getElementById('clearMqttPassword').checked = false;
        setMessage('Gespeichert. Der Capture-Dienst wird sicher neu geladen.');
      }
    });
  }

  function test(color) {
    request('POST', '/api/test', {color:color}, function (err) {
      setMessage(err ? err.message : color === 'sides' ? 'Oben rot · rechts grün · unten blau · links gelb (5 s)' :
        'WLED-Test läuft zwei Sekunden.');
    });
  }

  function wledCheck() {
    text('wledCheckResult', 'Prüfe die Verbindung vom Fernseher zu WLED …');
    request('GET', '/api/wled/check', null, function (err, status) {
      if (err) { text('wledCheckResult', err.message); return; }
      var states = {
        thisTv:'WLED empfängt Live-Daten von diesem Fernseher.',
        otherSender:'WLED empfängt Live-Daten von einem anderen Gerät.',
        inactive:'WLED antwortet. Es empfängt gerade keine Live-Daten.',
        unidentified:'WLED empfängt Live-Daten. Die Quelle ist unbekannt.',
        unconfigured:'Bitte zuerst WLED-IP und LED-Anzahl speichern.',
        unreachable:'WLED antwortet von diesem Fernseher aus nicht.',
        unexpected:'Das Ziel liefert keine lesbare WLED-Antwort.'
      };
      var result = states[status.state] || 'WLED-Status unbekannt.';
      if (status.controllerLeds > 0 && status.controllerLeds !== status.configuredLeds)
        result += ' LEDs: Quiet Ambilight ' + status.configuredLeds + ', WLED ' + status.controllerLeds + '.';
      text('wledCheckResult', result);
    });
  }

  function showScreenTest(direction) {
    if (!screenTestOverlay) {
      screenTestIndex = 0;
      screenTestOverlay = document.createElement('div');
      screenTestOverlay.id = 'screenTestOverlay';
      screenTestOverlay.style.cssText = 'position:fixed;inset:0;z-index:1000';
      document.body.appendChild(screenTestOverlay);
    }
    screenTestIndex = (screenTestIndex + direction + screenTests.length) % screenTests.length;
    screenTestOverlay.style.background = screenTests[screenTestIndex];
    clearTimeout(screenTestTimer);
    screenTestTimer = setTimeout(stopScreenTest, 30000);
  }

  function stopScreenTest() {
    clearTimeout(screenTestTimer);
    if (!screenTestOverlay) return;
    screenTestOverlay.remove();
    screenTestOverlay = null;
    document.getElementById('screenTest').focus();
  }

  function tvIp() {
    try {
      var ip = window.webapis.network.getIp();
      if (ip && ip !== '0.0.0.0' && ip !== '127.0.0.1') return ip;
    } catch (_) {}
    return '';
  }

  function setLanMessage(message) { text('lanMessage', message); }

  function renderLanStatus(s) {
    var active = !!(s && s.active);
    var details = document.getElementById('lanDetails');
    var url = active ? s.url || '' : '';
    var address = /^http:\/\/(\d+\.\d+\.\d+\.\d+):\d+\//.exec(url);
    var ip = address ? address[1] : tvIp();
    var stop = document.getElementById('lanStop');
    if (!active && document.activeElement === stop) document.getElementById('lanStart').focus();
    stop.disabled = !active;
    text('tvIp', ip || 'Nicht verfügbar');
    if (!active && !details.hidden) setLanMessage('Web-Einrichtung ist aus.');
    if (active && details.hidden) setLanMessage('');
    details.hidden = !active;
    if (!active) {
      text('lanUrl', '–');
      text('lanCode', '–');
      text('lanRemaining', '–');
      return;
    }
    if (ip && !address && url.indexOf('http://TV-IP:') === 0) url = url.replace('TV-IP', ip);
    if (url.indexOf('http://TV-IP:') === 0) url = '';
    text('lanUrl', url || 'TV-Adresse wird ermittelt …');
    text('lanCode', s.code || '–');
    text('lanRemaining', Math.max(1, Math.ceil((s.remainingSeconds || 0) / 60)) + ' min');
  }
  function loadLanStatus() {
    if (lanAction) return;
    var revision = lanRevision;
    request('GET', '/api/lan/status', null, function (err, s) {
      if (!err && revision === lanRevision) renderLanStatus(s);
    });
  }
  function startLan() {
    if (lanAction) return;
    lanAction = true;
    lanRevision++;
    setLanMessage('Web-Einrichtung wird gestartet …');
    request('POST', '/api/lan/start', null, function (err, s) {
      lanAction = false;
      if (err) { setLanMessage('Start fehlgeschlagen: ' + err.message); return; }
      renderLanStatus(s);
      setLanMessage('');
    });
  }
  function stopLan() {
    if (lanAction) return;
    lanAction = true;
    lanRevision++;
    request('POST', '/api/lan/stop', null, function (err) {
      lanAction = false;
      if (err) { setLanMessage('Beenden fehlgeschlagen: ' + err.message); return; }
      renderLanStatus(null);
      setLanMessage('Web-Einrichtung beendet.');
    });
  }
  function pollStatus() {
    request('GET', '/api/status', null, function (err, s) {
      if (!err) {
        connection(true); text('backend', s.backend); text('fps', s.fps); text('wledState', s.wledReady ? 'UDP bereit' : 'UDP aus');
        text('mqttState', s.mqttConnected ? 'verbunden' : 'getrennt'); if (s.error) setMessage(s.error);
        var ppi = s.ppi;
        var topBottom = s.movieInsetPercent || 0, leftRight = s.movieSideInsetPercent || 0;
        document.getElementById('movieEdgeStatus').hidden = !(topBottom || leftRight);
        if (topBottom || leftRight) text('movieEdgeStatus', 'Filmränder erkannt · oben/unten ' +
          topBottom + ' % · links/rechts ' + leftRight + ' %');
        document.getElementById('ppiDetail').hidden = !(ppi && ppi.points > 0);
        if (ppi && ppi.points > 0) text('ppiDetail', ppi.points + ' Messpunkte · ' +
          (ppi.readsPerSecond / ppi.points).toFixed(1).replace('.', ',') + ' Messungen/s je Punkt' +
          (ppi.areaSampling ? ' · Flächenabtastung aktiv' : ''));
      } else {
        connection(false);
        document.getElementById('ppiDetail').hidden = true;
        document.getElementById('movieEdgeStatus').hidden = true;
      }
      loadLanStatus();
      setTimeout(pollStatus, 1000);
    });
  }
  function connection(ok) { var e = document.getElementById('connection'); e.className = ok ? 'pill' : 'pill offline'; e.textContent = ok ? 'Dienst verbunden' : 'Dienst nicht erreichbar'; }
  function setMessage(v) { document.getElementById('message').textContent = v; }
  function text(id, v) { document.getElementById(id).textContent = v; }

  function isTextInput(e) {
    return e && e.tagName === 'INPUT' && e.type !== 'checkbox';
  }
  function lockInputs() {
    Array.prototype.forEach.call(document.querySelectorAll('input'), function (e) {
      if (!isTextInput(e)) return;
      e.readOnly = true;
      e.addEventListener('blur', function () { finishEdit(e, false); });
      e.addEventListener('focus', function () {
        if (e.readOnly) setMessage('↑/↓ navigieren · ←/→ ändern · OK zum Bearbeiten');
      });
    });
  }
  function beginEdit(e) {
    e.readOnly = false;
    e.classList.add('editing');
    setMessage('Eingabe aktiv · mit „Fertig“ übernehmen');
    setTimeout(function () { e.focus(); try { e.click(); } catch (_) {} }, 0);
  }
  function finishEdit(e, announce) {
    if (!isTextInput(e)) return;
    e.readOnly = true;
    e.classList.remove('editing');
    if (announce) setMessage('Wert übernommen · ↑/↓ zum nächsten Feld');
  }
  function moveFocus(direction) {
    var items = Array.prototype.slice.call(document.querySelectorAll('.focusable:not(:disabled)'));
    var i = items.indexOf(document.activeElement);
    i = i < 0 ? 0 : i + direction;
    if (i < 0) i = items.length - 1;
    if (i >= items.length) i = 0;
    items[i].focus();
    items[i].scrollIntoView({block:'center'});
  }
  function clamp(value, minimum, maximum) {
    if (!isNaN(minimum)) value = Math.max(minimum, value);
    if (!isNaN(maximum)) value = Math.min(maximum, value);
    return value;
  }
  function adjustControl(e, direction) {
    if (!e) return false;
    if (e.tagName === 'SELECT') {
      var next = e.selectedIndex + direction;
      if (next < 0) next = e.options.length - 1;
      if (next >= e.options.length) next = 0;
      e.selectedIndex = next;
      setMessage('Auswahl: ' + e.options[next].text);
      return true;
    }
    if (e.type === 'checkbox') {
      e.checked = direction > 0;
      setMessage(e.checked ? 'Ein' : 'Aus');
      return true;
    }
    if (e.type === 'number') {
      var value = parseFloat(e.value || '0');
      var step = parseFloat(e.getAttribute('step') || '1');
      value = clamp(value + direction * step, parseFloat(e.min), parseFloat(e.max));
      e.value = value;
      setMessage('Wert: ' + value);
      return true;
    }
    return false;
  }

  document.getElementById('save').addEventListener('click', save);
  document.getElementById('wledCheck').addEventListener('click', wledCheck);
  document.getElementById('lanStart').addEventListener('click', startLan);
  document.getElementById('lanStop').addEventListener('click', stopLan);
  document.getElementById('screenTest').addEventListener('click', function () { showScreenTest(0); });
  Array.prototype.forEach.call(document.querySelectorAll('.test'), function (b) { b.addEventListener('click', function () { test(b.getAttribute('data-color')); }); });
  document.addEventListener('keydown', function (e) {
    var active = document.activeElement;
    if (screenTestOverlay) {
      e.preventDefault();
      if (e.keyCode === 10009 || e.key === 'Escape') stopScreenTest();
      else if (!e.repeat && (e.key === 'ArrowLeft' || e.keyCode === 37)) showScreenTest(-1);
      else if (!e.repeat && (e.key === 'ArrowRight' || e.keyCode === 39 || e.keyCode === 13)) showScreenTest(1);
      return;
    }
    if (e.keyCode === 10009) {
      if (isTextInput(active) && !active.readOnly) {
        e.preventDefault(); finishEdit(active, true); active.focus(); return;
      }
      try { tizen.application.getCurrentApplication().exit(); } catch (_) {} return;
    }
    if (isTextInput(active) && !active.readOnly) return;
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp' || e.keyCode === 40 || e.keyCode === 38) {
      e.preventDefault(); moveFocus(e.key === 'ArrowDown' || e.keyCode === 40 ? 1 : -1); return;
    }
    if (e.key === 'ArrowLeft' || e.key === 'ArrowRight' || e.keyCode === 37 || e.keyCode === 39) {
      var direction = e.key === 'ArrowRight' || e.keyCode === 39 ? 1 : -1;
      if (active && active.id === 'lanStart' && direction > 0 && !document.getElementById('lanStop').disabled) {
        e.preventDefault(); document.getElementById('lanStop').focus();
      } else if (active && active.id === 'lanStop' && direction < 0) {
        e.preventDefault(); document.getElementById('lanStart').focus();
      } else if (adjustControl(active, direction)) e.preventDefault();
      return;
    }
    if (e.key === 'Enter' || e.keyCode === 13) {
      if (active && active.id === 'lanStart') { e.preventDefault(); if (!e.repeat) startLan(); return; }
      if (active && active.id === 'lanStop') { e.preventDefault(); if (!e.repeat && !active.disabled) stopLan(); return; }
      if (isTextInput(active)) { e.preventDefault(); beginEdit(active); return; }
      if (active && active.type === 'checkbox') {
        e.preventDefault(); active.checked = !active.checked; setMessage(active.checked ? 'Ein' : 'Aus'); return;
      }
      if (active && active.tagName === 'SELECT') { e.preventDefault(); adjustControl(active, 1); return; }
      if (active && active.tagName === 'BUTTON') { e.preventDefault(); active.click(); }
    }
  });
  document.addEventListener('visibilitychange', function () { if (document.hidden) stopScreenTest(); });
  window.addEventListener('load', function () {
    lockInputs();
    renderLanStatus(null);
    document.getElementById('lanStart').focus();
    launchService();
  });
}());
