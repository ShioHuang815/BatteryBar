(function () {
  "use strict";

  var STATE_LABELS = {
    high: "电量充足",
    medium: "电量尚可",
    low: "电量偏低",
    critical: "即将耗尽",
    charging: "正在充电",
    full: "电量已满",
    unknown: "未读取"
  };

  var ROLE_LABELS = { keyboard: "键盘", mouse: "鼠标" };
  var ROLE_EN = { keyboard: "KEYBOARD", mouse: "MOUSE" };
  var ROLES = ["keyboard", "mouse"];
  var DEFAULT_NAMES = { keyboard: "未检测到键盘", mouse: "未检测到鼠标" };
  var DEFAULT_NOTES = {
    keyboard: "连接兼容的无线键盘后自动读取",
    mouse: "连接兼容的无线鼠标后自动读取"
  };

  var isWebView = !!(window.chrome && window.chrome.webview && window.chrome.webview.postMessage);
  var state = null;
  var toastTimer = 0;
  var scanResetTimer = 0;
  var lastKnown = { keyboard: null, mouse: null };

  function $(selector, root) {
    return (root || document).querySelector(selector);
  }

  function $all(selector, root) {
    return Array.prototype.slice.call((root || document).querySelectorAll(selector));
  }

  function send(message) {
    if (isWebView) {
      window.chrome.webview.postMessage(message);
    } else {
      window.dispatchEvent(new CustomEvent("batterybar:send", { detail: message }));
    }
  }

  function classify(percent, charging, full) {
    if (percent === null || percent === undefined || isNaN(percent)) return "unknown";
    if (charging) return "charging";
    if (full) return "full";
    if (percent <= 10) return "critical";
    if (percent <= 25) return "low";
    if (percent <= 60) return "medium";
    return "high";
  }

  function normalizePercent(value) {
    if (value === null || value === undefined || value === "") return null;
    var n = Number(value);
    if (!isFinite(n)) return null;
    return Math.max(0, Math.min(100, Math.round(n)));
  }

  function normalizeDevice(raw, role) {
    var d = raw || {};
    var present = d.present !== false && ROLES.indexOf(role) !== -1;
    var percent = present ? normalizePercent(d.percent) : null;
    var stateName = d.state;
    if (stateName === "charging" && d.charging === false) stateName = null;
    if (!stateName || !Object.prototype.hasOwnProperty.call(STATE_LABELS, stateName)) {
      stateName = present ? classify(percent, !!d.charging, !!d.full) : "unknown";
    }
    if (!present || percent === null) {
      stateName = "unknown";
    }
    return {
      role: role,
      present: present,
      brand: (d.brand || "").toString().trim(),
      name: (d.name || "").toString().trim(),
      percent: percent,
      state: stateName,
      source: (d.source || "").toString().trim(),
      note: (d.note || "").toString().trim(),
      stale: !!d.stale,
      charging: stateName === "charging"
    };
  }

  function normalizeState(raw) {
    var s = raw || {};
    var rawDevices = Array.isArray(s.devices) ? s.devices : [];
    var byRole = {};
    rawDevices.forEach(function (item) {
      if (item && ROLES.indexOf(item.role) !== -1) byRole[item.role] = item;
    });
    var settings = s.settings || {};
    return {
      scanning: !!s.scanning,
      updatedAt: s.updatedAt || null,
      devices: {
        keyboard: normalizeDevice(byRole.keyboard, "keyboard"),
        mouse: normalizeDevice(byRole.mouse, "mouse")
      },
      settings: {
        autoStart: settings.autoStart !== false,
        topMost: settings.topMost !== false,
        pollInterval: [15, 30, 60].indexOf(Number(settings.pollInterval)) !== -1 ? Number(settings.pollInterval) : 30
      }
    };
  }

  function shapeSvg(shapeId, className) {
    return '<svg class="' + className + '" viewBox="0 0 16 16" aria-hidden="true"><use href="#' + shapeId + '"></use></svg>';
  }

  function setMeter(container, percent, cells) {
    if (!container) return;
    var items = container.querySelectorAll("i");
    var step = 100 / cells;
    for (var i = 0; i < items.length; i++) {
      var fillEl = items[i].querySelector("b");
      if (!fillEl) continue;
      var fill = 0;
      if (percent !== null) {
        fill = Math.max(0, Math.min(1, (percent - i * step) / step));
      }
      fillEl.style.setProperty("--fill", (fill * 100).toFixed(2) + "%");
    }
  }

  function timeLabel(updatedAt, scanning) {
    if (scanning) return "正在刷新读数…";
    if (!updatedAt) return "等待首次读取";
    var t = new Date(updatedAt).getTime();
    if (!isFinite(t)) return "等待首次读取";
    var diff = (Date.now() - t) / 1000;
    if (diff >= 0 && diff < 60) return "刚刚更新";
    var d = new Date(t);
    var hh = ("0" + d.getHours()).slice(-2);
    var mm = ("0" + d.getMinutes()).slice(-2);
    return hh + ":" + mm + " 更新";
  }

  function renderDevice(device, scanning, hasSnapshot) {
    var card = $('.device-card[data-role="' + device.role + '"]');
    var level = device.state;
    var label = STATE_LABELS[level] || STATE_LABELS.unknown;
    var bootScan = scanning && !hasSnapshot && !device.present;

    if (bootScan) {
      label = "正在读取";
    } else if (scanning && device.percent === null && device.present) {
      label = "正在读取";
    }

    if (card) {
      card.dataset.level = level;
      card.classList.toggle("is-stale", device.stale && device.present && device.percent !== null);
      var pctEl = $('[data-field="percent"]', card);
      var brandEl = $('[data-field="brand"]', card);
      var nameEl = $('[data-field="name"]', card);
      var labelEl = $('[data-field="stateLabel"]', card);
      var noteEl = $('[data-field="note"]', card);
      var shapeEl = $(".state-shape", card);
      var meterEl = $(".meter", card);
      var flagUse = $(".reading-flag use", card);

      if (pctEl) pctEl.textContent = device.percent === null ? "--" : String(device.percent);
      if (brandEl) {
        var brandText = device.brand || ROLE_EN[device.role];
        if (!device.present) brandText = ROLE_EN[device.role];
        brandEl.textContent = brandText.toUpperCase();
      }
      if (nameEl) {
        var nameText = device.name;
        if (!device.present) nameText = bootScan ? "正在识别…" : DEFAULT_NAMES[device.role];
        else if (!nameText) nameText = "正在识别设备…";
        nameEl.textContent = nameText;
        nameEl.title = nameText;
      }
      if (labelEl) {
        var text = label;
        if (device.stale && device.present && device.percent !== null) text += " · 稍旧";
        labelEl.textContent = text;
      }
      if (shapeEl) shapeEl.firstElementChild.setAttribute("href", "#shape-" + level);
      if (meterEl) {
        var n = device.percent === null ? 0 : Math.max(0, Math.min(10, Math.ceil(device.percent / 10)));
        meterEl.setAttribute("aria-label", ROLE_LABELS[device.role] + "电量 " + (device.percent === null ? "尚未读取" : device.percent + "%，" + label) + "，共 10 格");
      }
      if (flagUse) flagUse.setAttribute("href", "#icon-bolt");
      if (noteEl) {
        var noteText;
        if (device.stale) noteText = device.note || "读数可能已过期";
        else if (!device.present) noteText = bootScan ? "正在读取接收器" : (device.note || DEFAULT_NOTES[device.role]);
        else if (device.percent === null) noteText = device.note || "已找到设备 · 等待电量";
        else noteText = device.source || "设备上报";
        noteEl.textContent = noteText;
        noteEl.title = noteText;
      }
      setMeter(meterEl, device.percent, 10);
    }

  }

  function renderSettings(settings) {
    $all(".pref-toggle").forEach(function (button) {
      var key = button.dataset.setting;
      var on = !!settings[key];
      button.setAttribute("aria-checked", on ? "true" : "false");
    });
    $all(".segmented button").forEach(function (button) {
      var active = Number(button.dataset.interval) === settings.pollInterval;
      button.classList.toggle("is-active", active);
      button.setAttribute("aria-pressed", active ? "true" : "false");
    });
  }

  function render() {
    if (!state) return;
    document.body.dataset.scanning = state.scanning ? "true" : "false";
    document.body.dataset.updatedAt = state.updatedAt || "";

    ROLES.forEach(function (role) {
      renderDevice(state.devices[role], state.scanning, !!state.updatedAt);
    });
    renderSettings(state.settings);

    var updated = $("#updatedText");
    if (updated) updated.textContent = timeLabel(state.updatedAt, state.scanning);

    var liveText = $("#liveText");
    var liveBadge = $("#liveBadge");
    if (liveText) liveText.textContent = state.scanning ? "读取中" : "实时";
    if (liveBadge) liveBadge.classList.toggle("is-scanning", state.scanning);

    var refreshBtn = $("#refreshBtn");
    var refreshLabel = $("#refreshLabel");
    if (refreshBtn) refreshBtn.classList.toggle("is-loading", state.scanning);
    if (refreshBtn) refreshBtn.disabled = state.scanning;
    if (refreshLabel) refreshLabel.textContent = state.scanning ? "读取中" : "刷新";
  }

  function showToast(text) {
    var toast = $("#toast");
    if (!toast || !text) return;
    window.clearTimeout(toastTimer);
    toast.textContent = text;
    toast.classList.add("is-visible");
    toastTimer = window.setTimeout(function () {
      toast.classList.remove("is-visible");
    }, 2400);
  }

  function receive(message) {
    if (!message || typeof message !== "object") return;
    if (message.type === "toast") {
      showToast(message.text || "");
      return;
    }
    if (message.type === "state" || message.devices || message.settings) {
      var incoming = message.type === "state" ? (message.state || message) : message;
      state = normalizeState(incoming || {});
      render();
      return;
    }
    if (message.scanning !== undefined && state) {
      state.scanning = !!message.scanning;
      render();
    }
  }

  function collapsePanel() {
    window.clearTimeout(scanResetTimer);
    send({ type: "collapse" });
  }

  function bindUi() {
    window.addEventListener("keydown", function (event) {
      if (event.key === "Tab") document.body.classList.add("using-keyboard");
    }, true);
    window.addEventListener("mousedown", function () {
      document.body.classList.remove("using-keyboard");
    }, true);

    var collapseBtn = $("#collapseBtn");
    if (collapseBtn) {
      collapseBtn.addEventListener("click", function () {
        collapsePanel();
      });
    }

    window.addEventListener("keydown", function (event) {
      if (event.key === "Escape") collapsePanel();
    });

    $all(".pref-toggle").forEach(function (button) {
      button.addEventListener("click", function () {
        var key = button.dataset.setting;
        var next = button.getAttribute("aria-checked") !== "true";
        button.setAttribute("aria-checked", next ? "true" : "false");
        window.clearTimeout(scanResetTimer);
        send({ type: "setSetting", key: key, value: next });
      });
    });

    $all(".segmented button").forEach(function (button) {
      button.addEventListener("click", function () {
        var value = Number(button.dataset.interval);
        send({ type: "setSetting", key: "pollInterval", value: value });
      });
    });

    var refreshBtn = $("#refreshBtn");
    if (refreshBtn) {
      refreshBtn.addEventListener("click", function () {
        if (refreshBtn.disabled) return;
        // Respond immediately; the host echoes the real scanning state next.
        refreshBtn.classList.add("is-loading");
        refreshBtn.disabled = true;
        if (refreshLabel) refreshLabel.textContent = "读取中";
        send({ type: "refresh" });
      });
    }

    var quitBtn = $("#quitBtn");
    if (quitBtn) {
      quitBtn.addEventListener("click", function () {
        send({ type: "quit" });
      });
    }
  }

  function boot() {
    bindUi();

    if (isWebView) {
      window.chrome.webview.addEventListener("message", function (event) {
        receive(event.data);
      });
      send({ type: "ready" });
    } else if (window.BatteryBarMock && typeof window.BatteryBarMock.install === "function") {
      window.BatteryBarMock.install(receive);
    }
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", boot);
  } else {
    boot();
  }
})();
