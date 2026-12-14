(function () {
  "use strict";

  // The mock is only used when the page is opened in a normal browser.
  // Inside the packaged desktop app window.chrome.webview exists and this
  // file does nothing at all.
  if (window.chrome && window.chrome.webview && window.chrome.webview.postMessage) return;

  var params = new URLSearchParams(window.location.search);
  var timers = [];

  function pct(key, fallback) {
    var raw = params.get(key);
    if (raw === null || raw === "") return fallback;
    if (raw === "null") return null;
    var n = Number(raw);
    return isFinite(n) ? Math.max(0, Math.min(100, Math.round(n))) : fallback;
  }

  function flag(key, fallback) {
    var raw = params.get(key);
    if (raw === null || raw === "") return fallback;
    return raw === "1" || raw === "true";
  }

  function classify(percent, charging, full) {
    if (percent === null) return "unknown";
    if (charging) return "charging";
    if (full) return "full";
    if (percent <= 10) return "critical";
    if (percent <= 25) return "low";
    if (percent <= 60) return "medium";
    return "high";
  }

  function device(role, defaults) {
    var prefix = role === "keyboard" ? "kb" : "mouse";
    if ((params.get("absent") || "").split(",").indexOf(role) !== -1) {
      return {
        role: role,
        present: false,
        brand: "",
        name: "",
        percent: null,
        state: "unknown",
        source: "",
        note: params.get(prefix + "Note") || "",
        stale: false,
        charging: false
      };
    }
    var percent = pct(prefix, defaults.percent);
    var charging = flag(prefix + "Charging", false);
    var full = flag(prefix + "Full", false);
    var state = params.get(prefix + "State") || classify(percent, charging, full);
    return {
      role: role,
      present: true,
      brand: params.get(prefix + "Brand") || defaults.brand,
      name: params.get(prefix + "Name") || defaults.name,
      percent: percent,
      state: state,
      source: params.get(prefix + "Source") || defaults.source,
      note: params.get(prefix + "Note") || "",
      stale: flag(prefix + "Stale", false),
      charging: state === "charging"
    };
  }

  function buildState() {
    return {
      type: "state",
      scanning: flag("scanning", false),
      updatedAt: new Date().toISOString(),
      devices: [
        device("keyboard", {
          percent: 42,
          brand: "CHERRY",
          name: "MX 3.0S Pokemon",
          source: "Cherry HID"
        }),
        device("mouse", {
          percent: 53,
          brand: "LOGITECH",
          name: "G502 X LIGHTSPEED",
          source: "Logitech HID++"
        })
      ],
      settings: {
        autoStart: flag("autoStart", true),
        topMost: flag("topMost", true),
        pollInterval: Number(params.get("interval") || 30)
      }
    };
  }

  var state = buildState();
  var receive = null;

  function push(message) {
    if (receive) receive(JSON.parse(JSON.stringify(message)));
  }

  function toast(text) {
    push({ type: "toast", text: text });
  }

  function handle(message) {
    if (!message || typeof message !== "object") return;
    if (message.type === "ready") {
      push(state);
      return;
    }
    if (message.type === "refresh") {
      if (state.scanning) return;
      state.scanning = true;
      push(state);
      timers.push(window.setTimeout(function () {
        state.scanning = false;
        state.updatedAt = new Date().toISOString();
        state.devices[0].percent = pct("kb", state.devices[0].percent === null ? 42 : state.devices[0].percent);
        state.devices[1].percent = pct("mouse", state.devices[1].percent === null ? 53 : state.devices[1].percent);
        push(state);
        toast("电量已更新");
      }, 720));
      return;
    }
    if (message.type === "collapse") {
      toast("浏览器预览保留面板；桌面版中会收起并回到任务栏");
      return;
    }
    if (message.type === "setSetting") {
      var key = message.key;
      if (key === "autoStart" || key === "topMost") {
        state.settings[key] = !!message.value;
        push(state);
        toast(key === "autoStart" ? (message.value ? "已开启开机自启" : "已关闭开机自启") : (message.value ? "侧栏将保持置顶" : "已取消保持置顶"));
      } else if (key === "pollInterval") {
        state.settings.pollInterval = Number(message.value);
        push(state);
        toast("自动刷新间隔设为 " + message.value + " 秒");
      }
      return;
    }
    if (message.type === "quit") {
      toast("浏览器预览模式不会退出桌面应用");
    }
  }

  window.BatteryBarMock = {
    install: function (receiveFn) {
      receive = receiveFn;
      window.addEventListener("batterybar:send", function (event) {
        handle(event.detail);
      });
      timers.push(window.setTimeout(function () {
        push(state);
      }, 40));
    }
  };
})();
