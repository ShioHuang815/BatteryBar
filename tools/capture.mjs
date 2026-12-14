// Dev-only visual capture helper. Uses Edge + the Chrome DevTools Protocol
// directly, so no npm dependencies are required.
import { spawn } from "node:child_process";
import { mkdir, writeFile, rm } from "node:fs/promises";
import path from "node:path";
import process from "node:process";

const ROOT = path.resolve(import.meta.dirname, "..");
const EDGE = "C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe";
const PORT = 9333;
const PROFILE = path.join(ROOT, "tools", "edge-cdp-profile");

const captures = [
  {
    name: "preview-expanded",
    width: 336,
    height: 632,
    query: "preview=1&kb=42&mouse=53"
  },
  {
    name: "preview-critical",
    width: 336,
    height: 632,
    query: "preview=1&kb=8&mouse=18"
  },
  {
    name: "preview-charging",
    width: 336,
    height: 632,
    query: "preview=1&kb=74&kbCharging=1&mouse=96&mouseFull=1"
  },
  {
    name: "preview-unknown",
    width: 336,
    height: 632,
    query: "preview=1&absent=mouse&kb=42&kbStale=1&kbNote=%E9%94%AE%E7%9B%98%E4%BC%91%E7%9C%A0%EF%BC%8C%E6%8C%89%E4%BB%BB%E6%84%8F%E9%94%AE%E5%94%A4%E9%86%92"
  }
];

function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

async function fetchJson(url) {
  const response = await fetch(url);
  if (!response.ok) throw new Error(`HTTP ${response.status}: ${url}`);
  return response.json();
}

async function waitForEndpoint() {
  for (let i = 0; i < 80; i++) {
    try {
      const list = await fetchJson(`http://127.0.0.1:${PORT}/json/list`);
      const page = list.find((item) => item.type === "page");
      if (page) return page;
    } catch {}
    await sleep(150);
  }
  throw new Error("Edge DevTools endpoint did not start");
}

class Cdp {
  constructor(url) {
    this.nextId = 1;
    this.pending = new Map();
    this.events = [];
    this.errors = [];
    this.ws = new WebSocket(url);
  }

  async open() {
    await new Promise((resolve, reject) => {
      this.ws.addEventListener("open", resolve, { once: true });
      this.ws.addEventListener("error", reject, { once: true });
    });
    this.ws.addEventListener("message", (event) => {
      const msg = JSON.parse(String(event.data));
      if (msg.id) {
        const pending = this.pending.get(msg.id);
        if (pending) {
          this.pending.delete(msg.id);
          if (msg.error) pending.reject(new Error(msg.error.message));
          else pending.resolve(msg.result);
        }
      } else {
        this.events.push(msg);
        if (msg.method === "Runtime.exceptionThrown") {
          const details = msg.params.exceptionDetails;
          this.errors.push(details.exception?.description || details.text || "Runtime exception");
        }
        if (msg.method === "Log.entryAdded" && msg.params.entry.level === "error") {
          this.errors.push(msg.params.entry.text);
        }
      }
    });
  }

  send(method, params = {}) {
    const id = this.nextId++;
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject });
      this.ws.send(JSON.stringify({ id, method, params }));
    });
  }

  close() {
    this.ws.close();
  }
}

async function main() {
  await rm(PROFILE, { recursive: true, force: true });
  await mkdir(path.join(ROOT, "design"), { recursive: true });
  const browser = spawn(EDGE, [
    "--headless=new",
    "--disable-gpu",
    "--hide-scrollbars",
    "--no-first-run",
    "--no-default-browser-check",
    "--disable-background-networking",
    `--remote-debugging-port=${PORT}`,
    `--user-data-dir=${PROFILE}`,
    "about:blank"
  ], { stdio: "ignore" });

  try {
    const page = await waitForEndpoint();
    const cdp = new Cdp(page.webSocketDebuggerUrl);
    await cdp.open();
    await cdp.send("Page.enable");
    await cdp.send("Runtime.enable");
    await cdp.send("Log.enable");

    for (const capture of captures) {
      cdp.errors = [];
      await cdp.send("Emulation.setDeviceMetricsOverride", {
        width: capture.width,
        height: capture.height,
        deviceScaleFactor: 2,
        mobile: false
      });
      const fileUrl = `file:///${path.join(ROOT, "src", "wwwroot", "index.html").replace(/\\/g, "/")}?${capture.query}`;
      await cdp.send("Page.navigate", { url: fileUrl });
      await sleep(900);
      const metrics = await cdp.send("Runtime.evaluate", {
        expression: `(() => {
          const panel = document.querySelector('#panel');
          const body = document.body;
          const cards = [...document.querySelectorAll('.device-card')];
          return {
            layout: body.dataset.layout,
            viewport: [innerWidth, innerHeight],
            scroll: [document.documentElement.scrollWidth, document.documentElement.scrollHeight],
            panel: panel ? [panel.clientWidth, panel.clientHeight, panel.scrollHeight] : null,
            cards: cards.map(c => ({ role: c.dataset.role, level: c.dataset.level, rect: c.getBoundingClientRect().toJSON(), scrollW: c.scrollWidth, clientW: c.clientWidth })),
            prefs: document.querySelector('.prefs')?.getBoundingClientRect().toJSON(),
            footer: document.querySelector('.footer')?.getBoundingClientRect().toJSON(),
            firstDeviceName: cards[0]?.querySelector('[data-field="name"]')?.textContent,
            firstPercent: cards[0]?.querySelector('[data-field="percent"]')?.textContent,
            names: cards.map(c => {
              const n = c.querySelector('[data-field="name"]');
              return n ? { text: n.textContent, clientW: n.clientWidth, scrollW: n.scrollWidth } : null;
            }),
            debug: {
              hasMock: typeof window.BatteryBarMock,
              hasChrome: typeof window.chrome,
              hasWebview: !!(window.chrome && window.chrome.webview),
              webviewKeys: window.chrome && window.chrome.webview ? Object.keys(window.chrome.webview) : [],
              href: location.href,
              dialog: document.querySelector('.toast')?.textContent
            }
          };
        })()`,
        returnByValue: true
      });
      const result = await cdp.send("Page.captureScreenshot", {
        format: "png",
        fromSurface: true,
        captureBeyondViewport: false
      });
      const out = path.join(ROOT, "design", `${capture.name}.png`);
      await writeFile(out, Buffer.from(result.data, "base64"));
      console.log(`\n[${capture.name}] -> ${out}`);
      console.log(JSON.stringify(metrics.result.value, null, 2));
      if (cdp.errors.length) console.log("ERRORS:", cdp.errors);
    }
    cdp.close();
  } finally {
    browser.kill();
  }
}

main().catch((error) => {
  console.error(error);
  process.exit(1);
});
