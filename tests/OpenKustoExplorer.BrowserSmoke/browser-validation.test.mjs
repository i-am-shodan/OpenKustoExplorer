import assert from "node:assert/strict";
import { test } from "node:test";
import { PNG } from "pngjs";
import { assertNonBlankScreenshot, compareScreenshots, summarizeMemoryGrowth } from "./browser-validation.mjs";

const image = (foreground = [0, 80, 120], filled = true, alpha = 255) => {
  const png = new PNG({ width: 80, height: 40 });
  png.data.fill(255);
  for (let row = 0; row < png.height; row++) {
    for (let column = 0; column < png.width; column++) {
      const offset = (row * png.width + column) * 4;
      if (filled && column < png.width / 2) {
        png.data[offset] = foreground[0];
        png.data[offset + 1] = foreground[1];
        png.data[offset + 2] = foreground[2];
      }

      png.data[offset + 3] = alpha;
    }
  }

  return PNG.sync.write(png);
};

test("blank, transparent, and malformed screenshots fail", () => {
  assert.throws(() => assertNonBlankScreenshot(image(undefined, false)), /rendered content/);
  assert.throws(() => assertNonBlankScreenshot(image(undefined, true, 0)), /transparent/);
  assert.throws(() => assertNonBlankScreenshot(Buffer.from("not a PNG")));
});

test("identical rendered screenshots match their baseline", () => {
  const bytes = image();
  const comparison = compareScreenshots(bytes, bytes);
  assert.equal(comparison.matches, true);
  assert.equal(comparison.changedFraction, 0);
});

test("meaningful visual regressions produce a failing pixel diff", () => {
  const comparison = compareScreenshots(image([180, 20, 20]), image());
  assert.equal(comparison.matches, false);
  assert.ok(comparison.changedFraction > 0.4);
  assert.equal(PNG.sync.read(comparison.diff).width, 80);
});

test("visual difference thresholds cannot disable validation accidentally", () => {
  for (const threshold of [-1, Number.NaN, Number.POSITIVE_INFINITY, 2]) {
    assert.throws(() => compareScreenshots(image(), image(), threshold), /threshold/);
  }
});

test("memory growth at the exact budget passes and temporary peaks are reported", () => {
  const summary = summarizeMemoryGrowth([
    { usedJsHeap: 100, backingStorageSize: 200 },
    { usedJsHeap: 1000, backingStorageSize: 2000 },
    { usedJsHeap: 110, backingStorageSize: 220 }
  ], { usedJsHeap: 10, backingStorageSize: 20 });
  assert.deepEqual(summary.violations, []);
  assert.equal(summary.metrics.usedJsHeap.peakBytes, 1000);
  assert.equal(summary.metrics.usedJsHeap.growthBytes, 10);
});

test("retained JavaScript and backing-store growth both fail their own budgets", () => {
  const summary = summarizeMemoryGrowth([
    { usedJsHeap: 100, backingStorageSize: 200 },
    { usedJsHeap: 111, backingStorageSize: 221 }
  ], { usedJsHeap: 10, backingStorageSize: 20 });
  assert.equal(summary.violations.length, 2);
});

test("memory metrics and budgets must be present, finite, and non-negative", () => {
  const baseline = { usedJsHeap: 100, backingStorageSize: 200 };
  const limits = { usedJsHeap: 10, backingStorageSize: 20 };
  assert.throws(() => summarizeMemoryGrowth([baseline], limits), /baseline/);
  assert.throws(() => summarizeMemoryGrowth([baseline, { usedJsHeap: 101 }], limits), /cannot be skipped/);
  assert.throws(() => summarizeMemoryGrowth([baseline, { ...baseline, usedJsHeap: Number.NaN }], limits));
  assert.throws(() => summarizeMemoryGrowth([baseline, baseline], { ...limits, usedJsHeap: -1 }));
});