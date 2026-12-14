// Dev-only helper: inspect and screenshot the running BatteryBar WebView2
// through its opt-in remote debugging port.
import { writeFile } from "node:fs/promises";
import path from "node:path";
import process from "node:process";

const port = Number(process.argv[2] || 9555);
const outPath = process.argv[3] || path.resolve(import.meta.dirname, "..", "design", "live-expanded.png");
const action = process.argv[4] || "";

async function main() {
  const targets = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
  const target = targets.find((t) => t.type === "page" && t.url.includes("batterybar.local"));
  if (!target) throw new Error("BatteryBar WebView2 target not found");
  const ws = new WebSocket(target.webSocketDebuggerUrl);
  await new Promise((resolve, reject) => {
    ws.addEventListener("open", resolve, { once: true });
    ws.addEventListener("error", reject, { once: true });
  });
  let nextId = 1;
  const pending = new Map();
  ws.addEventListener("message", (event) => {
    const msg = JSON.parse(String(event.data));
    if (msg.id && pending.has(msg.id)) {
      const p = pending.get(msg.id);
      pending.delete(msg.id);
      if (msg.error) p.reject(new Error(msg.error.message));
      else p.resolve(msg.result);
    }
  });
  const send = (method, params = {}) =>
    new Promise((resolve, reject) => {
      const id = nextId++;
      pending.set(id, { resolve, reject });
      ws.send(JSON.stringify({ id, method, params }));
    });

  await send("Page.enable");
  await send("Runtime.enable");
  if (action) {
    await send("Runtime.evaluate", { expression: action, awaitPromise: true, returnByValue: true });
  }
  await new Promise((r) => setTimeout(r, 450));
  const metrics = await send("Runtime.evaluate", {
    expression: `(() => {
      const cards = [...document.querySelectorAll('.device-card')];
      return {
        title: document.title,
        href: location.href,
        layout: document.body.dataset.layout,
        viewport: [innerWidth, innerHeight],
        dpr: devicePixelRatio,
        scroll: [document.documentElement.scrollWidth, document.documentElement.scrollHeight],
        panelScroll: document.querySelector('#panel')?.scrollHeight,
        cards: cards.map(c => ({
          role: c.dataset.role, level: c.dataset.level,
          name: c.querySelector('[data-field="name"]')?.textContent,
          brand: c.querySelector('[data-field="brand"]')?.textContent,
          percent: c.querySelector('[data-field="percent"]')?.textContent,
          state: c.querySelector('[data-field="stateLabel"]')?.textContent,
          note: c.querySelector('[data-field="note"]')?.textContent,
          rect: c.getBoundingClientRect().toJSON()
        })),
        rail: [...document.querySelectorAll('.rail-device')].map(r => ({ role: r.dataset.role, level: r.dataset.level, percent: r.querySelector('.rail-percent')?.textContent })),
        settings: [...document.querySelectorAll('.pref-toggle')].map(b => [b.dataset.setting, b.getAttribute('aria-checked')]),
        interval: document.querySelector('.segmented .is-active')?.dataset.interval,
        updated: document.querySelector('#updatedText')?.textContent,
        toast: document.querySelector('#toast')?.textContent,
        hasWebView: !!(window.chrome && window.chrome.webview)
      };
    })()`,
    returnByValue: true
  });
  console.log(JSON.stringify(metrics.result.value, null, 2));
  const shot = await send("Page.captureScreenshot", { format: "png", fromSurface: true });
  await writeFile(outPath, Buffer.from(shot.data, "base64"));
  console.log("screenshot -> " + outPath);
  ws.close();
}

main().catch((error) => {
  console.error(error);
  process.exit(1);
});
