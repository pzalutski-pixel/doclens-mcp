"use strict";
// The launcher end to end, with a fake server in place of the released binary:
// DOCLENS_BINARY is node itself and the "server" is the script below, so the
// whole spawn path runs without a download. What is proven here is the one
// thing a stdio MCP launcher can break by saying anything at all: stdout
// carries the child's bytes and nothing else.

const { test } = require("node:test");
const assert = require("node:assert/strict");
const { spawn } = require("node:child_process");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");

const LAUNCHER = path.join(__dirname, "..", "bin", "doclens-mcp.js");

const FAKE_SERVER = `
process.stderr.write("fake doclens: started\\n");
let input = "";
process.stdin.on("data", (chunk) => { input += chunk; });
process.stdin.on("end", () => {
  process.stdout.write(JSON.stringify({ jsonrpc: "2.0", id: 1, result: { echoed: input.trim(), argv: process.argv.slice(2) } }) + "\\n");
  process.exit(Number(process.env.FAKE_EXIT_CODE ?? 0));
});
`;

function withFakeServer(run) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "doclens-launcher-"));
  const script = path.join(dir, "fake-server.js");
  fs.writeFileSync(script, FAKE_SERVER);
  return Promise.resolve(run(script)).finally(() => fs.rmSync(dir, { recursive: true, force: true }));
}

function runLauncher(script, args, input, env = {}) {
  return new Promise((resolve, reject) => {
    const child = spawn(process.execPath, [LAUNCHER, script, ...args], {
      env: { ...process.env, DOCLENS_BINARY: process.execPath, ...env },
      stdio: ["pipe", "pipe", "pipe"]
    });
    let stdout = "";
    let stderr = "";
    child.stdout.on("data", (c) => { stdout += c; });
    child.stderr.on("data", (c) => { stderr += c; });
    child.on("error", reject);
    child.on("exit", (code, signal) => resolve({ stdout, stderr, code, signal }));
    child.stdin.end(input);
  });
}

test("stdout carries the server's bytes and nothing the launcher has to say", async () => {
  await withFakeServer(async (script) => {
    const request = '{"jsonrpc":"2.0","id":1,"method":"tools/list"}';
    const { stdout, stderr, code } = await runLauncher(script, ["--corpus", "a path with spaces"], request + "\n");

    assert.equal(code, 0);
    const lines = stdout.split("\n").filter((l) => l.length > 0);
    assert.equal(lines.length, 1, `stdout must be exactly one JSON-RPC line, got:\n${stdout}`);
    const reply = JSON.parse(lines[0]);
    assert.equal(reply.result.echoed, request, "the request reached the server unaltered");
    assert.deepEqual(reply.result.argv, ["--corpus", "a path with spaces"],
      "arguments reach the server as an array; a shell would have split the path");
    assert.match(stderr, /fake doclens: started/, "the server's own diagnostics still reach stderr");
  });
});

test("the launcher exits with the server's exit code", async () => {
  await withFakeServer(async (script) => {
    const { code, stdout } = await runLauncher(script, [], "{}\n", { FAKE_EXIT_CODE: "17" });
    assert.equal(code, 17);
    assert.ok(stdout.includes('"jsonrpc"'), "the answer still came through before the exit");
  });
});
