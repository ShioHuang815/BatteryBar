// Dev-only: evaluate JavaScript in the running BatteryBar page via its
// opt-in WebView2 remote debugging port.
// Usage: node tools/cdp-eval.mjs <port> "<expression>" [waitMs]
import process from "node:process";

const port = Number(process.argv[2] || 9555);
const expression = process.argv[3] || "document.title";
const waitMs = Number(process.argv[4] || 200);

async function main() {
  const targets = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
  const target = targets.find((t) => t.type === "page" && t.url.includes("batterybar.local"));
  if (!target) throw new Error("BatteryBar page target not found");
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
  const result = await send("Runtime.evaluate", { expression, returnByValue: true, awaitPromise: true });
  if (result.exceptionDetails) {
    console.error(JSON.stringify(result.exceptionDetails, null, 2));
    process.exitCode = 1;
  } else {
    console.log(JSON.stringify(result.result.value, null, 2));
  }
  if (waitMs > 0) await new Promise((r) => setTimeout(r, waitMs));
  ws.close();
}

main().catch((error) => {
  console.error(error);
  process.exit(1);
});
