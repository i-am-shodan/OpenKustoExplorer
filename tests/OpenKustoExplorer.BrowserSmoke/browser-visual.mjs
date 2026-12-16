import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { parseArgs } from "node:util";
import { chromium, firefox, webkit } from "playwright";
import { assertNonBlankScreenshot, compareScreenshots } from "./browser-validation.mjs";

const { values } = parseArgs({
  options: {
    engines: { type: "string", default: "chromium,webkit" },
    update: { type: "boolean", default: false },
    url: { type: "string", default: process.env.OPEN_KUSTO_EXPLORER_WEB_URL ?? "http://127.0.0.1:5216" }
  }
});
assert.ok(!values.update || !process.env.CI, "CI must never update visual baselines.");
const browserTypes = { chromium, firefox, webkit };
const engines = [...new Set(values.engines.split(","))];
assert.ok(engines.length > 0 && engines.every(engine => Object.hasOwn(browserTypes, engine)), "Unknown browser engine.");
const directory = path.dirname(fileURLToPath(import.meta.url));
const artifactDirectory = path.resolve(process.env.OPEN_KUSTO_EXPLORER_VISUAL_ARTIFACTS
  ?? path.join(directory, "artifacts", "visual"));
const baselineDirectory = path.join(directory, "visual-baselines", process.platform);
const viewports = [{ width: 1440, height: 1000 }, { width: 390, height: 844 }];
const results = [];
const failures = [];
fs.mkdirSync(artifactDirectory, { recursive: true });

const waitForHost = async () => {
  let lastFailure = "no response";
  for (let attempt = 0; attempt < 120; attempt++) {
    try {
      if ((await fetch(`${values.url}/healthz`, { signal: AbortSignal.timeout(2000) })).ok) {
        return;
      }
    } catch (error) {
      lastFailure = error.message;
    }

    await new Promise(resolve => setTimeout(resolve, 500));
  }

  throw new Error(`The Web host did not become ready at ${values.url}: ${lastFailure}`);
};

const invoke = (page, action) => page.waitForFunction(
  target => globalThis.openKustoExplorerInvokePerformanceFixture?.(target),
  action,
  { timeout: 120000, polling: 100 });

const paint = page => page.evaluate(() => new Promise(resolve => {
  requestAnimationFrame(() => requestAnimationFrame(resolve));
}));

const isRendered = bytes => {
  try {
    assertNonBlankScreenshot(bytes);
    return true;
  } catch {
    return false;
  }
};

// WebKit can present Avalonia frames late, including a blank first frame after the fixture reports ready.
const screenshotRenderedCanvas = async (page, actualPath) => {
  const deadline = Date.now() + 10000;
  let actual = await page.screenshot({ path: actualPath, animations: "disabled" });
  while (!isRendered(actual) && Date.now() < deadline) {
    await page.waitForTimeout(250);
    await paint(page);
    actual = await page.screenshot({ path: actualPath, animations: "disabled" });
  }

  return actual;
};

const capture = async (page, engine, viewport, state) => {
  // Let a late frame painted before the fixture became ready be replaced.
  await page.waitForTimeout(500);
  await paint(page);
  const name = `${viewport.width}x${viewport.height}-${state}.png`;
  const actualPath = path.join(artifactDirectory, `${engine}-${name}`);
  const baselinePath = path.join(baselineDirectory, engine, name);
  const canvas = page.locator("#out canvas").first();
  const bounds = await canvas.boundingBox();
  assert.ok(bounds && bounds.width >= viewport.width * 0.9 && bounds.height >= viewport.height * 0.9,
    `${engine} ${name}: the workbench canvas is incorrectly framed.`);
  const actual = await screenshotRenderedCanvas(page, actualPath);
  assertNonBlankScreenshot(actual, `${engine} ${name}`);
  if (values.update) {
    fs.mkdirSync(path.dirname(baselinePath), { recursive: true });
    fs.writeFileSync(baselinePath, actual);
    results.push({ engine, name, updated: true });
    return;
  }

  assert.ok(fs.existsSync(baselinePath), `Missing baseline: ${baselinePath}. Review an explicit 'npm run visual -- --update' run.`);
  const comparison = compareScreenshots(actual, fs.readFileSync(baselinePath));
  results.push({ engine, name, changedFraction: comparison.changedFraction });
  if (!comparison.matches) {
    fs.writeFileSync(path.join(artifactDirectory, `${engine}-${name.replace(".png", "-diff.png")}`), comparison.diff);
  }

  assert.ok(comparison.matches, `${engine} ${name}: ${(comparison.changedFraction * 100).toFixed(2)}% of pixels changed (limit 1%).`);
};

const chromiumArguments = ["--use-angle=swiftshader", "--enable-webgl", "--ignore-gpu-blocklist", "--disable-gpu-sandbox", "--enable-unsafe-swiftshader"];
const appUrl = () => `${values.url}/app/index.html?profile=1&fixture=performance`;
const retries = [];

// A cold host can take minutes to serve the WebAssembly payload once; warm it before timed captures.
const warmHost = async () => {
  const browser = await chromium.launch({ headless: true, args: chromiumArguments });
  try {
    const page = await (await browser.newContext()).newPage();
    await page.goto(appUrl(), { waitUntil: "domcontentloaded" });
    await page.locator(".startup").waitFor({ state: "detached", timeout: 600000 });
  } finally {
    await browser.close();
  }
};

// Startup stalls and never-presented canvases are engine/runner flakes; pixel differences are never retried.
const isEnvironmentalFailure = failure => failure.message.includes("Timeout 120000ms exceeded")
  || failure.message.includes("has no meaningful rendered content");

const captureViewport = async (browser, engine, viewport, attempt) => {
  const context = await browser.newContext({ viewport, colorScheme: "light", locale: "en-US", timezoneId: "UTC" });
  await context.tracing.start({ screenshots: true, snapshots: true });
  const page = await context.newPage();
  const errors = [];
  let failure;
  page.on("pageerror", error => errors.push(error.message));
  try {
    await page.goto(appUrl(), { waitUntil: "domcontentloaded" });
    await page.locator(".startup").waitFor({ state: "detached", timeout: 120000 });
    await invoke(page, "prepare");
    await capture(page, engine, viewport, "workbench");
    await invoke(page, "large-result-query");
    await paint(page);
    const queryStartedAt = await page.evaluate(() => {
      globalThis.openKustoExplorerResetPerformanceProfile();
      return performance.now();
    });
    await page.keyboard.press("F5");
    await page.waitForFunction(startTime => {
      const profile = JSON.parse(globalThis.openKustoExplorerGetPerformanceProfile());
      return [
        ["results.initial-page.paint", "rows:50"],
        ["results.first-row.paint", "row:0"]
      ].every(([name, outcome]) => profile.operations.some(operation => operation.name === name
        && operation.startTime >= startTime && operation.outcome === outcome));
    }, queryStartedAt, { timeout: 120000 });
    await invoke(page, "query-idle");
    await capture(page, engine, viewport, "results");
    assert.deepEqual(errors, []);
  } catch (error) {
    failure = { engine, viewport, attempt, message: error.stack ?? error.message,
      browserErrors: errors, pageText: await page.locator("body").innerText().catch(() => "Page unavailable") };
  } finally {
    await context.tracing.stop(failure
      ? { path: path.join(artifactDirectory, `${engine}-${viewport.width}x${viewport.height}-attempt${attempt}-trace.zip`) }
      : {});
    await context.close();
  }

  return failure;
};

try {
  await waitForHost();
  await warmHost();
  for (const engine of engines) {
    let browser;
    try {
      browser = await browserTypes[engine].launch({
        headless: true,
        ...(engine === "chromium" ? {
          args: chromiumArguments
        } : {}),
        ...(engine === "firefox" ? {
          firefoxUserPrefs: { "webgl.disabled": false, "webgl.force-enabled": true }
        } : {})
      });
      for (const viewport of viewports) {
        const resultCount = results.length;
        let failure = await captureViewport(browser, engine, viewport, 1);
        if (failure && isEnvironmentalFailure(failure)) {
          const reason = failure.message.split("\n")[0];
          results.length = resultCount;
          failure = await captureViewport(browser, engine, viewport, 2);
          retries.push({ engine, viewport, reason, recovered: !failure });
        }

        if (failure) {
          failures.push(failure);
        }
      }
    } catch (error) {
      failures.push({ engine, message: error.stack ?? error.message });
    } finally {
      await browser?.close();
    }
  }
} finally {
  fs.writeFileSync(path.join(artifactDirectory, "summary.json"), `${JSON.stringify({ results, retries, failures }, null, 2)}\n`);
}

console.log(JSON.stringify({ results, retries, failures }, null, 2));
assert.deepEqual(failures, [], "Browser visual regression checks failed; inspect the retained actual/diff images and traces.");