import assert from "node:assert/strict";
import pixelmatch from "pixelmatch";
import { PNG } from "pngjs";

export const assertNonBlankScreenshot = (bytes, label = "screenshot") => {
  const image = PNG.sync.read(bytes);
  const colors = new Map();
  let opaquePixels = 0;
  for (let offset = 0; offset < image.data.length; offset += 4) {
    if (image.data[offset + 3] >= 240) {
      opaquePixels++;
    }

    const color = ((image.data[offset] >> 4) << 8)
      | ((image.data[offset + 1] >> 4) << 4)
      | (image.data[offset + 2] >> 4);
    colors.set(color, (colors.get(color) ?? 0) + 1);
  }

  const pixelCount = image.width * image.height;
  const dominantPixels = Math.max(...colors.values());
  assert.ok(opaquePixels / pixelCount >= 0.9, `${label} is mostly transparent.`);
  assert.ok(1 - dominantPixels / pixelCount >= 0.02, `${label} has no meaningful rendered content.`);
  return image;
};

export const compareScreenshots = (actualBytes, baselineBytes, maximumChangedFraction = 0.01) => {
  assert.ok(Number.isFinite(maximumChangedFraction)
    && maximumChangedFraction >= 0 && maximumChangedFraction <= 1, "Invalid visual difference threshold.");
  const actual = assertNonBlankScreenshot(actualBytes, "Actual screenshot");
  const baseline = assertNonBlankScreenshot(baselineBytes, "Baseline screenshot");
  assert.equal(actual.width, baseline.width, "Visual baseline width changed.");
  assert.equal(actual.height, baseline.height, "Visual baseline height changed.");
  const diff = new PNG({ width: actual.width, height: actual.height });
  const changedPixels = pixelmatch(actual.data, baseline.data, diff.data, actual.width, actual.height, {
    threshold: 0.2,
    includeAA: false
  });
  const changedFraction = changedPixels / (actual.width * actual.height);
  return {
    changedFraction,
    diff: PNG.sync.write(diff),
    matches: changedFraction <= maximumChangedFraction
  };
};

export const summarizeMemoryGrowth = (samples, limits) => {
  assert.ok(samples.length >= 2, "Memory acceptance requires a baseline and at least one later sample.");
  const metrics = {};
  const violations = [];
  for (const name of ["usedJsHeap", "backingStorageSize"]) {
    assert.ok(Number.isFinite(limits[name]) && limits[name] >= 0, `Invalid ${name} growth budget.`);
    assert.ok(samples.every(sample => Number.isFinite(sample[name]) && sample[name] >= 0),
      `Missing or invalid ${name} measurement; memory acceptance cannot be skipped.`);
    const startBytes = samples[0][name];
    const endBytes = samples.at(-1)[name];
    const growthBytes = Math.max(0, endBytes - startBytes);
    metrics[name] = {
      startBytes,
      endBytes,
      growthBytes,
      peakBytes: Math.max(...samples.map(sample => sample[name])),
      maximumGrowthBytes: limits[name]
    };
    if (growthBytes > limits[name]) {
      violations.push({ name, growthBytes, maximumGrowthBytes: limits[name] });
    }
  }

  return { metrics, violations };
};