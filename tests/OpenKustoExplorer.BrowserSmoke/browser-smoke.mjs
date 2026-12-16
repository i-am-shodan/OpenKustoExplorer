import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { chromium } from "playwright";
import { assertNonBlankScreenshot } from "./browser-validation.mjs";

const baseUrl = process.env.OPEN_KUSTO_EXPLORER_WEB_URL ?? "http://127.0.0.1:5216";
const artifactDirectory = process.env.OPEN_KUSTO_EXPLORER_SMOKE_ARTIFACTS;
const browserChannel = process.env.OPEN_KUSTO_EXPLORER_BROWSER_CHANNEL;
const importOnly = process.env.OPEN_KUSTO_EXPLORER_IMPORT_ONLY === "1";
const profileDirectory = fs.mkdtempSync(path.join(os.tmpdir(), "oke-browser-smoke-"));
const browser = await chromium.launch({
  ...(browserChannel ? { channel: browserChannel } : {}),
  headless: true,
  args: [
    "--use-angle=swiftshader",
    "--enable-webgl",
    "--ignore-gpu-blocklist",
    "--disable-gpu-sandbox",
    "--enable-unsafe-swiftshader"
  ]
});

const waitForHost = async () => {
  let lastFailure = "no response";
  for (let attempt = 0; attempt < 120; attempt++) {
    try {
      const response = await fetch(`${baseUrl}/healthz`);
      if (response.ok) {
        return;
      }

      lastFailure = `HTTP ${response.status}: ${await response.text()}`;
    } catch (error) {
      lastFailure = error?.message ?? String(error);
    }

    await new Promise(resolve => setTimeout(resolve, 500));
  }

  throw new Error(`The Web host did not become ready at ${baseUrl}: ${lastFailure}`);
};

const invokeFixtureAction = async (page, target, timeout = 30000) => {
  try {
    await page.waitForFunction(
      fixtureTarget => globalThis.openKustoExplorerInvokePerformanceFixture(fixtureTarget),
      target,
      { polling: 100, timeout });
  } catch (error) {
    throw new Error(
      `The Browser fixture target '${target}' was not available within ${timeout} milliseconds.`,
      { cause: error });
  }
};

// On CI, an Enter pressed straight after a fixture moves focus is occasionally not delivered to Avalonia;
// re-focus and press again until the expected follow-up target appears.
const activateUntil = async (page, focusTarget, readyTarget, attempts = 3) => {
  for (let attempt = 1; ; attempt++) {
    await invokeFixtureAction(page, focusTarget);
    await page.keyboard.press("Enter");
    try {
      await invokeFixtureAction(page, readyTarget, 10000);
      return;
    } catch (error) {
      if (attempt >= attempts) {
        throw error;
      }
    }
  }
};

const verifyShardDialog = async viewport => {
  const context = await browser.newContext({ viewport });
  const page = await context.newPage();
  const errors = [];
  page.on("pageerror", error => errors.push(error.message));
  try {
    await page.goto(`${baseUrl}/app/index.html?profile=1&fixture=performance`, { waitUntil: "domcontentloaded" });
    await page.locator(".startup").waitFor({ state: "detached", timeout: 120000 });
    await invokeFixtureAction(page, "shard-open");
    await invokeFixtureAction(page, "shard-update");
    await invokeFixtureAction(page, "shard-start");
    await page.keyboard.press("Control+A");
    await page.keyboard.type("2026-10-20T00:00:00Z");
    await invokeFixtureAction(page, "shard-end");
    await page.keyboard.press("Control+A");
    await page.keyboard.type("2026-10-20T06:00:00Z");
    await invokeFixtureAction(page, "shard-size");
    await page.keyboard.press("Control+A");
    await page.keyboard.type("2");
    await page.keyboard.press("Tab");
    await invokeFixtureAction(page, "shard-edited");
    await captureScreenshot(page, `shard-dialog-${viewport.width}x${viewport.height}.png`);
    assert.deepEqual(errors, []);
  } finally {
    await context.close();
  }
};

const verifyAgentPane = async viewport => {
  const context = await browser.newContext({ viewport });
  const page = await context.newPage();
  const errors = [];
  const approvals = [];
  const replies = [];
  const answers = [];
  let expectedRun;
  const contextId = randomUUID();
  const approvalId = randomUUID();
  const rejectedApprovalId = randomUUID();
  const questionId = randomUUID();
  const timeId = randomUUID();
  page.on("pageerror", error => errors.push(error.message));
  page.on("console", message => {
    if (message.type() === "error") {
      errors.push(message.text());
    }
  });

  try {
    await page.route("**/api/v1/copilot/models", route => route.fulfill({
      json: { version: 1, providerKind: 1, providerDisplayName: "Synthetic host", models: [{ id: "synthetic-deployment", displayName: "Synthetic deployment" }] }
    }));
    await page.route("**/api/v1/agent/run", async route => {
      const request = route.request().postDataJSON();
      expectedRun = request.runId;
      assert.equal(route.request().method(), "POST");
      assert.equal(request.goal, "Inspect approved retained evidence.");
      assert.equal(request.shareResults, true);
      assert.equal(request.autonomousQueries, false);
      assert.equal(request.timeWindowApproved, false);
      assert.ok(request.clientCapabilities.includes("workspace.search"));
      assert.ok(request.clientCapabilities.includes("conversation.ask"));
      const frontend = JSON.stringify({ runId: request.runId, actionId: contextId, action: "workspace.search", parameters: JSON.stringify({ query: "Alert timeline" }) });
      const time = JSON.stringify({ runId: request.runId, actionId: timeId, action: "conversation.time", parameters: "{}" });
      const question = JSON.stringify({ runId: request.runId, actionId: questionId, action: "conversation.ask", parameters: JSON.stringify({ question: "Which events should I focus on within the agreed seven-day period?", options: ["Failed sign-ins", "All sign-ins", "Privileged accounts"] }) });
      const events = [
        { type: "RUN_STARTED", threadId: request.runId, runId: request.runId },
        { type: "TOOL_CALL_START", toolCallId: timeId, toolCallName: "oke.context" },
        { type: "TOOL_CALL_ARGS", toolCallId: timeId, delta: time },
        { type: "TOOL_CALL_END", toolCallId: timeId },
        { type: "TOOL_CALL_START", toolCallId: contextId, toolCallName: "oke.context" },
        { type: "TOOL_CALL_ARGS", toolCallId: contextId, delta: frontend },
        { type: "TOOL_CALL_END", toolCallId: contextId },
        { type: "CUSTOM", name: "oke.activity", value: { runId: request.runId, phase: "Tool", message: "investigate\nGoal: Inspect approved retained evidence.\nClusters: cluster.kusto.windows.net\nTask: Compare the retained alert timeline with failed sign-ins.", occurredAtUtc: new Date().toISOString() } },
        { type: "CUSTOM", name: "oke.activity", value: { runId: request.runId, phase: "Investigator.delta", message: "### Investigation plan\n\nI found the **retained alert timeline**. ", occurredAtUtc: new Date().toISOString() } },
        { type: "CUSTOM", name: "oke.activity", value: { runId: request.runId, phase: "Investigator.delta", message: "I will check the requested time range next.", occurredAtUtc: new Date().toISOString() } },
        { type: "TOOL_CALL_START", toolCallId: questionId, toolCallName: "oke.context" },
        { type: "TOOL_CALL_ARGS", toolCallId: questionId, delta: question },
        { type: "TOOL_CALL_END", toolCallId: questionId },
        { type: "CUSTOM", name: "oke.activity", value: { runId: request.runId, phase: "Approval", message: `${approvalId}\nPlease approve access to https://public.example/reviewed-source\n\nThe exact address will be sent to this site.`, occurredAtUtc: new Date().toISOString() } },
        { type: "CUSTOM", name: "oke.activity", value: { runId: request.runId, phase: "Approval", message: `${rejectedApprovalId}\nPlease approve access to https://public.example/other-source\n\nThe exact address will be sent to this site.`, occurredAtUtc: new Date().toISOString() } },
        { type: "CUSTOM", name: "oke.result", value: { version: 1, runId: request.runId, report: "Reviewed synthetic Browser investigation; no backend evidence was claimed.\n\n## Findings\n\n- **Context reviewed:** retained alert timeline.\n- *Limitation:* this is a synthetic display fixture.\n\n```kql\nEvents | count\n```\n\n| Signal | Count |\n| --- | --- |\n| Synthetic events | 3 |", partial: true, evidence: [], dashboardCatalog: { version: 2, dashboards: [] } } },
        { type: "RUN_FINISHED", threadId: request.runId, runId: request.runId }
      ];
      await route.fulfill({ status: 200, contentType: "text/event-stream", headers: { "cache-control": "no-store" }, body: events.map(event => `data: ${JSON.stringify(event)}\n\n`).join("") });
    });
    await page.route("**/api/v1/agent/*/context/*", async route => {
      const reply = route.request().postDataJSON();
      if (route.request().url().endsWith(`/${expectedRun}/context/${timeId}`)) {
        const period = JSON.parse(reply.result);
        assert.equal(Date.parse(period.endUtc) - Date.parse(period.startUtc), 7 * 24 * 60 * 60 * 1000);
      } else if (route.request().url().endsWith(`/${expectedRun}/context/${questionId}`)) {
        assert.equal(reply.result, "Focus on failed sign-ins.");
        answers.push(reply.result);
      } else {
        assert.ok(route.request().url().endsWith(`/${expectedRun}/context/${contextId}`));
        assert.ok(reply.result.includes("Alert timeline"));
        replies.push(reply.result);
      }
      await route.fulfill({ status: 204 });
    });
    await page.route("**/api/v1/agent/*/approval/*", async route => {
      assert.ok([approvalId, rejectedApprovalId].some(identifier => route.request().url().endsWith(`/${expectedRun}/approval/${identifier}`)));
      approvals.push(route.request().postDataJSON().approved);
      await route.fulfill({ status: 204 });
    });
    await page.goto(`${baseUrl}/app/index.html?profile=1&fixture=performance`, { waitUntil: "domcontentloaded" });
    await page.locator(".startup").waitFor({ state: "detached", timeout: 120000 });
    await invokeFixtureAction(page, "agent-pane");
    await invokeFixtureAction(page, "agent-settings-collapsed");
    await captureScreenshot(page, `agent-settings-collapsed-${viewport.width}x${viewport.height}.png`);
    await invokeFixtureAction(page, "agent-settings");
    await captureScreenshot(page, `agent-settings-expanded-${viewport.width}x${viewport.height}.png`);
    await invokeFixtureAction(page, "agent-goal");
    await page.keyboard.type("Inspect approved retained evidence.");
    await invokeFixtureAction(page, "agent-framed");
    await captureScreenshot(page, `agent-scope-${viewport.width}x${viewport.height}.png`);
    await invokeFixtureAction(page, "agent-prepare-run");
    await invokeFixtureAction(page, "agent-start");
    await invokeFixtureAction(page, "agent-awaiting-question");
    await invokeFixtureAction(page, "agent-settings-collapsed");
    assert.ok(expectedRun);
    await invokeFixtureAction(page, "agent-question-framed");
    await captureScreenshot(page, `agent-question-${viewport.width}x${viewport.height}.png`);
    await invokeFixtureAction(page, "agent-question-options");
    await page.keyboard.press("Home");
    await page.keyboard.press("ArrowDown");
    assert.ok(expectedRun);
    await captureScreenshot(page, `agent-question-choice-${viewport.width}x${viewport.height}.png`);
    await page.keyboard.press("Enter");
    await invokeFixtureAction(page, "agent-awaiting-followup");
    await invokeFixtureAction(page, "agent-question-framed");
    await captureScreenshot(page, `agent-question-followup-${viewport.width}x${viewport.height}.png`);
    await invokeFixtureAction(page, "agent-question-custom");
    await page.keyboard.type("Focus on failed sign-ins.");
    await page.keyboard.press("Enter");
    await invokeFixtureAction(page, "agent-awaiting-approval");
    await invokeFixtureAction(page, "agent-approval-framed");
    await captureScreenshot(page, `agent-approval-${viewport.width}x${viewport.height}.png`);
    await invokeFixtureAction(page, "agent-approve");
    await page.waitForFunction(() => globalThis.openKustoExplorerInvokePerformanceFixture("agent-rejection-ready"));
    await invokeFixtureAction(page, "agent-approval-framed");
    await captureScreenshot(page, `agent-reject-${viewport.width}x${viewport.height}.png`);
    await invokeFixtureAction(page, "agent-reject");
    await invokeFixtureAction(page, "agent-report-ready");
    await invokeFixtureAction(page, "agent-report");
    await invokeFixtureAction(page, "agent-markdown");
    await captureScreenshot(page, `agent-report-${viewport.width}x${viewport.height}.png`);
    assert.deepEqual(approvals, [true, false]);
    assert.equal(replies.length, 1);
    assert.deepEqual(answers, ["Focus on failed sign-ins."]);
    await invokeFixtureAction(page, "agent-extensions");
    await captureScreenshot(page, `agent-extensions-${viewport.width}x${viewport.height}.png`);
    await invokeFixtureAction(page, "agent-history");
    await captureScreenshot(page, `agent-history-${viewport.width}x${viewport.height}.png`);
    assert.deepEqual(errors, []);
  } finally {
    await context.close();
  }
};

const verifyAgentQueryAuthoring = async viewport => {
  const context = await browser.newContext({ viewport });
  const page = await context.newPage();
  const errors = [];
  let requests = 0;
  const proposalId = randomUUID();
  page.on("pageerror", error => errors.push(error.message));
  try {
    await page.route("**/api/v1/copilot/models", route => route.fulfill({
      json: { version: 1, providerKind: 1, providerDisplayName: "Synthetic host", models: [{ id: "synthetic-deployment", displayName: "Synthetic deployment" }] }
    }));
    await page.route("**/api/v1/agent/run", async route => {
      requests++;
      const request = route.request().postDataJSON();
      assert.equal(request.goal, "Write a daily event-count query.");
      assert.equal(request.timeWindowApproved, false);
      assert.ok(request.targets.length > 0);
      const result = {
        version: 2, runId: request.runId, report: "Complete KQL is schema-validated; not executed.", partial: false,
        evidence: [], dashboardCatalog: { version: 2, dashboards: [] },
        queries: [{ id: proposalId, target: request.targets[0], title: "Daily events", query: "print Events=42" }],
        tasks: [{ id: "query", description: "Write daily event-count KQL", kind: 0, requiresExecution: false, artifactId: proposalId }]
      };
      const events = [
        { type: "RUN_STARTED", threadId: request.runId, runId: request.runId },
        { type: "CUSTOM", name: "oke.result", value: result },
        { type: "RUN_FINISHED", threadId: request.runId, runId: request.runId }
      ];
      await route.fulfill({ status: 200, contentType: "text/event-stream", body: events.map(event => `data: ${JSON.stringify(event)}\n\n`).join("") });
    });
    await page.goto(`${baseUrl}/app/index.html?profile=1&fixture=performance`, { waitUntil: "domcontentloaded" });
    await page.locator(".startup").waitFor({ state: "detached", timeout: 120000 });
    await invokeFixtureAction(page, "agent-pane");
    await invokeFixtureAction(page, "agent-goal");
    await page.keyboard.type("Write a daily event-count query.");
    await invokeFixtureAction(page, "agent-prepare-run");
    await invokeFixtureAction(page, "agent-start");
    await invokeFixtureAction(page, "agent-query-ready");
    await invokeFixtureAction(page, "agent-query-proposal");
    await captureScreenshot(page, `agent-query-${viewport.width}x${viewport.height}.png`);
    await invokeFixtureAction(page, "agent-query-open");
    await page.keyboard.press("Enter");
    await invokeFixtureAction(page, "agent-query-opened");
    assert.equal(requests, 1);
    assert.deepEqual(errors, []);
  } finally {
    await context.close();
  }
};

const verifyVisualizationWorkspace = async viewport => {
  const context = await browser.newContext({ viewport });
  const page = await context.newPage();
  const errors = [];
  page.on("pageerror", error => errors.push(error.message));
  page.on("console", message => {
    if (message.type() === "error") {
      errors.push(message.text());
    }
  });

  try {
    await page.goto(`${baseUrl}/app/index.html?profile=1&fixture=performance`, { waitUntil: "domcontentloaded" });
    await page.locator(".startup").waitFor({ state: "detached", timeout: 120000 });
    await invokeFixtureAction(page, "visualization-open");
    await invokeFixtureAction(page, "visualization-images");
    await invokeFixtureAction(page, "visualization-example");
    await captureScreenshot(page, `visualization-gallery-${viewport.width}x${viewport.height}.png`);
    await invokeFixtureAction(page, "large-result-query");
    await invokeFixtureAction(page, "run-query");
    await invokeFixtureAction(page, "query-idle");
    await invokeFixtureAction(page, "visualization-pivot");
    await invokeFixtureAction(page, "visualization-pivot-ready");
    await invokeFixtureAction(page, "visualization-picker-collapsed");
    await invokeFixtureAction(page, "visualization-add-slice");
    await invokeFixtureAction(page, "visualization-select-group");
    await captureScreenshot(page, `visualization-timepivot-${viewport.width}x${viewport.height}.png`);
    await invokeFixtureAction(page, "visualization-open");
    await invokeFixtureAction(page, "visualization-images");
    await invokeFixtureAction(page, "visualization-open-example");
    await invokeFixtureAction(page, "visualization-example-ready");
    assert.deepEqual(errors, []);
  } finally {
    await context.close();
  }
};

const verifyRecordingLifecycle = async () => {
  const context = await browser.newContext({ viewport: { width: 1440, height: 1000 } });
  const page = await context.newPage();
  const errors = [];
  page.on("pageerror", error => errors.push(error.message));
  page.on("console", message => {
    if (message.type() === "error") {
      errors.push(message.text());
    }
  });

  try {
    await page.goto(
      `${baseUrl}/app/index.html?profile=1&fixture=performance`,
      { waitUntil: "domcontentloaded" });
    await page.locator(".startup").waitFor({ state: "detached", timeout: 120000 });
    await invokeFixtureAction(page, "record-large-result");
    await invokeFixtureAction(page, "recording-ready", 120000);
    await invokeFixtureAction(page, "activate-sessions");
    await page.evaluate(async () => {
      await new Promise(resolve => requestAnimationFrame(resolve));
      await new Promise(resolve => requestAnimationFrame(resolve));
    });
    await captureScreenshot(page, "recording-localhost-query-table-1440x1000.png");
    assert.deepEqual(errors, []);
  } finally {
    await context.close();
  }
};

const captureScreenshot = async (page, name) => {
  if (!artifactDirectory) {
    return;
  }

  fs.mkdirSync(artifactDirectory, { recursive: true });
  const screenshotPath = path.join(artifactDirectory, name);
  const screenshot = await page.screenshot({ path: screenshotPath });
  assertNonBlankScreenshot(screenshot, name);
};

const verifyDashboardTimeRange = async viewport => {
  const context = await browser.newContext({ viewport });
  const page = await context.newPage();
  const errors = [];
  page.on("pageerror", error => errors.push(error.message));
  page.on("console", message => {
    if (message.type() === "error") {
      errors.push(message.text());
    }
  });

  try {
    await page.goto(
      `${baseUrl}/app/index.html?profile=1&fixture=performance`,
      { waitUntil: "domcontentloaded" });
    await page.locator(".startup").waitFor({ state: "detached", timeout: 120000 });
    await page.waitForFunction(
      () => typeof globalThis.openKustoExplorerInvokePerformanceFixture === "function",
      null,
      { timeout: 30000 });

    const canvas = page.locator("#out canvas").first();
    await canvas.waitFor({ state: "visible", timeout: 30000 });
    const bounds = await canvas.boundingBox();
    assert.ok(
      bounds
        && bounds.width >= viewport.width * 0.9
        && bounds.height >= viewport.height * 0.9,
      `The ${viewport.width}x${viewport.height} Avalonia canvas is not correctly framed.`);

    await activateUntil(page, "dashboard", "create-dashboard");
    await activateUntil(page, "create-dashboard", "dashboard-name");
    await page.keyboard.press("ControlOrMeta+A");
    await page.keyboard.type(`Parity smoke ${viewport.width}`);
    await page.keyboard.press("Enter");
    await invokeFixtureAction(page, "dashboard-time-range");
    await captureScreenshot(page, `dashboard-${viewport.width}x${viewport.height}.png`);

    await invokeFixtureAction(page, "open-custom-time-range");
    await invokeFixtureAction(page, "custom-time-range-start-date");
    await captureScreenshot(page, `dashboard-custom-${viewport.width}x${viewport.height}.png`);
    assert.deepEqual(errors, []);
  } finally {
    await context.close();
  }
};

const verifyCollapsibleLayout = async viewport => {
  const context = await browser.newContext({ viewport, hasTouch: true });
  const page = await context.newPage();
  const errors = [];
  page.on("pageerror", error => errors.push(error.message));
  const expectRows = async (tabs, toolbar) => {
    await page.waitForFunction(
      expected => globalThis.openKustoExplorerInvokePerformanceFixture("query-tabs") === expected.tabs
        && globalThis.openKustoExplorerInvokePerformanceFixture("run-options") === expected.toolbar,
      { tabs, toolbar },
      { timeout: 30000 });
  };
  const toggle = async target => {
    await invokeFixtureAction(page, target);
    await page.keyboard.press("Space");
  };

  try {
    await page.goto(`${baseUrl}/app/index.html?profile=1&fixture=performance`, { waitUntil: "domcontentloaded" });
    await page.locator(".startup").waitFor({ state: "detached", timeout: 120000 });
    await expectRows(true, true);
    await toggle("query-tabs-toggle");
    await expectRows(false, true);
    await toggle("query-toolbar-toggle");
    await expectRows(false, false);
    await captureScreenshot(page, `collapsed-workbench-${viewport.width}x${viewport.height}.png`);

    await page.setViewportSize({ width: viewport.height, height: viewport.width });
    await expectRows(false, false);
    if (!await page.evaluate(() => globalThis.openKustoExplorerInvokePerformanceFixture("explorer-open"))) {
      await toggle("connections");
    }

    await invokeFixtureAction(page, "explorer-open");
    await toggle("explorer-collapse");
    await invokeFixtureAction(page, "explorer-closed");
    await page.setViewportSize(viewport);
    await invokeFixtureAction(page, "explorer-closed");
    await expectRows(false, false);
    await toggle("query-tabs-toggle");
    await expectRows(true, false);
    await toggle("query-toolbar-toggle");
    await expectRows(true, true);
    await captureScreenshot(page, `restored-workbench-${viewport.width}x${viewport.height}.png`);
    assert.deepEqual(errors, []);
  } finally {
    await context.close();
  }
};

const verifyExplorerResizeAndRunMenu = async () => {
  const context = await browser.newContext({ viewport: { width: 1440, height: 1000 } });
  const page = await context.newPage();
  const errors = [];
  page.on("pageerror", error => errors.push(error.message));
  page.on("console", message => {
    if (message.type() === "error") {
      errors.push(message.text());
    }
  });

  try {
    await page.goto(
      `${baseUrl}/app/index.html?profile=1&fixture=performance`,
      { waitUntil: "domcontentloaded" });
    await page.locator(".startup").waitFor({ state: "detached", timeout: 120000 });
    await page.waitForFunction(
      () => typeof globalThis.openKustoExplorerGetExplorerPaneWidth === "function",
      null,
      { timeout: 30000 });
    const canvas = page.locator("#out canvas").first();
    const bounds = await canvas.boundingBox();
    assert.ok(bounds, "The Avalonia canvas has no bounds.");
    const initialWidth = await page.evaluate(() => globalThis.openKustoExplorerGetExplorerPaneWidth());
    await page.mouse.move(bounds.x + 48 + initialWidth - 2, bounds.y + 420);
    await page.mouse.down();
    await page.mouse.move(bounds.x + 48 + initialWidth + 120, bounds.y + 420, { steps: 8 });
    await page.mouse.up();
    const resizedWidth = await page.evaluate(() => globalThis.openKustoExplorerGetExplorerPaneWidth());
    assert.ok(resizedWidth >= initialWidth + 80, "Dragging did not widen Explorer.");

    await invokeFixtureAction(page, "run-options");
    await page.keyboard.press("Alt+ArrowDown");
    await invokeFixtureAction(page, "run-options-open");
    await captureScreenshot(page, "run-menu-explorer-resized-1440x1000.png");
    assert.deepEqual(errors, []);
  } finally {
    await context.close();
  }
};

const verifyProfileGuidance = async viewport => {
  const context = await browser.newContext({ viewport });
  const page = await context.newPage();
  const errors = [];
  page.on("pageerror", error => errors.push(error.message));
  page.on("console", message => {
    if (message.type() === "error") {
      errors.push(message.text());
    }
  });

  try {
    await page.goto(`${baseUrl}/app/index.html`, { waitUntil: "domcontentloaded" });
    await page.locator(".startup").waitFor({ state: "detached", timeout: 120000 });
    await page.evaluate(() => {
      globalThis.browserSmokeCanceledProfile = globalThis.openKustoExplorerSelectProfile();
    });
    const dialog = page.locator("#kusto-profile-import");
    await dialog.waitFor({ state: "visible" });
    const bounds = await dialog.boundingBox();
    assert.ok(
      bounds
        && bounds.x >= 0
        && bounds.y >= 0
        && bounds.x + bounds.width <= viewport.width
        && bounds.y + bounds.height <= viewport.height,
      `The profile guidance does not fit the ${viewport.width}x${viewport.height} viewport.`);
    await captureScreenshot(page, `kusto-profile-import-${viewport.width}x${viewport.height}.png`);
    await page.locator("#kusto-profile-cancel").click();
    assert.equal(await page.evaluate(() => globalThis.browserSmokeCanceledProfile), "");
    assert.deepEqual(errors, []);
  } finally {
    await context.close();
  }
};

try {
  const connectionFilePath = path.join(profileDirectory, "UserConnections.xml");
  const groupFilePath = path.join(profileDirectory, "UserConnectionGroups.xml");
  const nestedConnectionDirectory = path.join(profileDirectory, "Connections");
  const nestedConnectionFilePath = path.join(nestedConnectionDirectory, "UserConnections.xml");
  const recoveryDirectory = path.join(profileDirectory, "Recovery");
  const recoveryFilePath = path.join(recoveryDirectory, "Recovered.kebak");
  fs.mkdirSync(nestedConnectionDirectory);
  fs.mkdirSync(recoveryDirectory);
  fs.writeFileSync(
    connectionFilePath,
    "<ArrayOfServerDescriptionBase><ServerDescriptionBase><Name>Contoso</Name><ConnectionString>Data Source=https://contoso.kusto.windows.net</ConnectionString></ServerDescriptionBase></ArrayOfServerDescriptionBase>",
    "utf8");
  fs.writeFileSync(
    nestedConnectionFilePath,
    "<ArrayOfServerDescriptionBase><ServerDescriptionBase><Name>Fabrikam</Name><ConnectionString>Data Source=https://fabrikam.kusto.windows.net</ConnectionString></ServerDescriptionBase></ArrayOfServerDescriptionBase>",
    "utf8");
  fs.writeFileSync(
    groupFilePath,
    "<ArrayOfServerGroupDescription><ServerGroupDescription><Name>Imported</Name><Details>C:\\Users\\Ada\\AppData\\Local\\Kusto.Explorer\\Connections\\UserConnections.xml</Details></ServerGroupDescription></ArrayOfServerGroupDescription>",
    "utf8");
  fs.writeFileSync(recoveryFilePath, "{}", "utf8");
  const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
  const errors = [];
  page.on("pageerror", error => errors.push(error.message));
  page.on("console", message => {
    if (message.type() === "error") {
      errors.push(message.text());
    }
  });

  await waitForHost();
  if (!importOnly) {
    await verifyAgentPane({ width: 1440, height: 1000 });
    await verifyAgentPane({ width: 390, height: 844 });
    await verifyAgentQueryAuthoring({ width: 1440, height: 1000 });
    await verifyAgentQueryAuthoring({ width: 390, height: 844 });
  }

  await page.goto(`${baseUrl}/app/index.html`, { waitUntil: "domcontentloaded" });
  try {
    await page.locator(".startup").waitFor({ state: "detached", timeout: 120000 });
  } catch (error) {
    const startupText = await page.locator(".startup").innerText().catch(() => "Startup screen unavailable");
    throw new Error(
      `Browser startup failed: ${startupText}\nBrowser errors: ${JSON.stringify(errors)}`,
      { cause: error });
  }
  const canvas = page.locator("#out canvas").first();
  await canvas.waitFor({ state: "visible", timeout: 30000 });
  const bounds = await canvas.boundingBox();
  assert.ok(bounds && bounds.width >= 800 && bounds.height >= 500, "The Avalonia canvas is not usable.");

  await page.evaluate(() => {
    globalThis.browserSmokeDirectoryPicker = globalThis.showDirectoryPicker;
    globalThis.browserSmokeDirectoryPickerCalls = 0;
    globalThis.showDirectoryPicker = () => {
      globalThis.browserSmokeDirectoryPickerCalls++;
      throw new DOMException("Directory access blocked", "SecurityError");
    };
    globalThis.browserSmokeProfile = globalThis.openKustoExplorerSelectProfile();
  });
  const profileDialog = page.locator("#kusto-profile-import");
  await profileDialog.waitFor({ state: "visible" });
  assert.match(await page.locator("#kusto-profile-path").textContent(), /%LOCALAPPDATA%\\Kusto\.Explorer/);
  await captureScreenshot(page, "kusto-profile-import-1440x1000.png");
  const profileFileChooserPromise = page.waitForEvent("filechooser");
  await page.locator("#kusto-profile-choose-files").click();
  const profileFileChooser = await profileFileChooserPromise;
  await profileFileChooser.setFiles([connectionFilePath, nestedConnectionFilePath, groupFilePath]);
  await page.locator("#kusto-profile-status").getByText("3 profile files and 0 recovery files selected").waitFor();
  assert.equal(await page.locator("#kusto-profile-import-selected").isEnabled(), true);

  const recoveryFileChooserPromise = page.waitForEvent("filechooser");
  await page.locator("#kusto-profile-choose-recovery").click();
  const recoveryFileChooser = await recoveryFileChooserPromise;
  await recoveryFileChooser.setFiles(recoveryFilePath);
  await page.locator("#kusto-profile-status").getByText("3 profile files and 1 recovery file selected").waitFor();
  await page.locator("#kusto-profile-import-selected").click();
  const selectedProfile = JSON.parse(await page.evaluate(() => globalThis.browserSmokeProfile));
  assert.equal(selectedProfile.length, 4);
  const selectedConnectionPaths = selectedProfile
    .filter(file => file.path.toLowerCase().endsWith("userconnections.xml"))
    .map(file => file.path);
  assert.equal(selectedConnectionPaths.length, 2);
  assert.equal(new Set(selectedConnectionPaths.map(value => value.toLowerCase())).size, 2);
  assert.ok(selectedProfile.some(file => file.path === "UserConnectionGroups.xml"));
  assert.ok(selectedProfile.some(file => file.path === "Recovery/Recovered.kebak"));
  assert.equal(await page.evaluate(() => globalThis.browserSmokeDirectoryPickerCalls), 0);
  assert.equal(await profileDialog.isVisible(), false);
  await page.evaluate(() => {
    globalThis.showDirectoryPicker = globalThis.browserSmokeDirectoryPicker;
    delete globalThis.browserSmokeDirectoryPicker;
    delete globalThis.browserSmokeDirectoryPickerCalls;
  });

  const storageResult = await page.evaluate(async () => {
    const partition = `ci-smoke-${crypto.randomUUID()}`;
    const original = "{\"version\":1,\"clusters\":[]}";
    await globalThis.openKustoExplorerStorageWrite(partition, "connections", original);
    await globalThis.openKustoExplorerStorageWrite(partition, "recorded-sessions", "{\"version\":1}");
    await globalThis.openKustoExplorerStorageDelete(partition, "recorded-sessions");
    const deletedRecording = await globalThis.openKustoExplorerStorageRead(partition, "recorded-sessions");
    const backup = await globalThis.openKustoExplorerStorageCreateBackup(partition);
    await globalThis.openKustoExplorerStorageClear(partition);
    const cleared = await globalThis.openKustoExplorerStorageRead(partition, "connections");
    await globalThis.openKustoExplorerStorageRestoreBackup(partition, backup);
    const restored = await globalThis.openKustoExplorerStorageRead(partition, "connections");

    globalThis.openKustoExplorerShowToast("Browser smoke", "Toast delivery is active");
    const toast = document.querySelector(".browser-toast");
    if (!toast) {
      throw new Error("The Browser toast was not added to the live region.");
    }

    const toastText = toast?.textContent ?? "";
    toast?.querySelector("button")?.click();
    const toastDismissed = !toast?.isConnected;
    await globalThis.openKustoExplorerStorageClear(partition);
    return { cleared, deletedRecording, restored, toastDismissed, toastText };
  });

  assert.equal(storageResult.cleared, "");
  assert.equal(storageResult.deletedRecording, "");
  assert.equal(storageResult.restored, "{\"version\":1,\"clusters\":[]}");
  assert.match(storageResult.toastText, /Browser smoke/);
  assert.equal(storageResult.toastDismissed, true);
  assert.deepEqual(errors, []);
  await verifyProfileGuidance({ width: 390, height: 844 });
  if (!importOnly) {
    await verifyCollapsibleLayout({ width: 1024, height: 768 });
    await verifyCollapsibleLayout({ width: 768, height: 1024 });
    await verifyCollapsibleLayout({ width: 390, height: 844 });
    await verifyExplorerResizeAndRunMenu();
    await verifyRecordingLifecycle();
    await verifyDashboardTimeRange({ width: 1440, height: 1000 });
    await verifyDashboardTimeRange({ width: 390, height: 844 });
    await verifyVisualizationWorkspace({ width: 1440, height: 1000 });
    await verifyVisualizationWorkspace({ width: 390, height: 844 });
    await verifyShardDialog({ width: 1440, height: 1000 });
    await verifyShardDialog({ width: 390, height: 844 });
  }
} finally {
  await browser.close();
  fs.rmSync(profileDirectory, { recursive: true, force: true });
}