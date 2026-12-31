"use strict";
// The launcher's contract, proven against fakes: no network, no released
// binary, no real signals. Plain `node --test`; the package has no
// dependencies and these tests add none.

const { test } = require("node:test");
const assert = require("node:assert/strict");
const { EventEmitter } = require("node:events");
const http = require("node:http");
const fs = require("node:fs");
const { createHash } = require("node:crypto");
const os = require("node:os");
const path = require("node:path");

const launcher = require("../bin/doclens-mcp.js");

/** A child process as far as the launcher is concerned: it records kills and can be made to exit. */
function fakeChild() {
  const child = new EventEmitter();
  child.killed = [];
  child.kill = (signal) => child.killed.push(signal);
  return child;
}

// ---- signal forwarding ----------------------------------------------------

test("every forwarded signal reaches the child under the name it arrived with", () => {
  const child = fakeChild();
  const proc = new EventEmitter();
  launcher.forwardSignals(child, proc, launcher.FORWARDED_SIGNALS);

  assert.deepEqual(launcher.FORWARDED_SIGNALS, ["SIGINT", "SIGTERM", "SIGHUP"]);
  for (const signal of launcher.FORWARDED_SIGNALS) proc.emit(signal);
  assert.deepEqual(child.killed, ["SIGINT", "SIGTERM", "SIGHUP"]);
});

test("a child that has already exited stops the launcher listening, and a late signal is not an error", () => {
  const child = fakeChild();
  const proc = new EventEmitter();
  launcher.forwardSignals(child, proc);

  assert.equal(proc.listenerCount("SIGTERM"), 1);
  child.emit("exit", 0, null);
  assert.equal(proc.listenerCount("SIGTERM"), 0, "the launcher must not hold the event loop open past the child");

  proc.emit("SIGTERM");
  assert.deepEqual(child.killed, [], "nothing is signalled after the child is gone");
});

test("a kill that throws because the child is already reaped does not crash the launcher", () => {
  const child = fakeChild();
  child.kill = () => { throw new Error("ESRCH"); };
  const proc = new EventEmitter();
  launcher.forwardSignals(child, proc);
  assert.doesNotThrow(() => proc.emit("SIGINT"));
});

// ---- the exit status ------------------------------------------------------

test("the launcher exits with the child's own code", () => {
  assert.equal(launcher.exitCodeFor(0, null), 0);
  assert.equal(launcher.exitCodeFor(3, null), 3);
  assert.equal(launcher.exitCodeFor(1, null), 1);
});

test("a child killed by a signal exits 128 + that signal's number", () => {
  assert.equal(launcher.exitCodeFor(null, "SIGINT"), 128 + os.constants.signals.SIGINT);
  assert.equal(launcher.exitCodeFor(null, "SIGTERM"), 128 + os.constants.signals.SIGTERM);
  assert.equal(launcher.exitCodeFor(null, "SIGKILL"), 128 + os.constants.signals.SIGKILL);
  assert.equal(launcher.exitCodeFor(null, null), 0);
});

test("launch spawns the binary with an argument array and exits with the child's status", () => {
  const child = fakeChild();
  const proc = new EventEmitter();
  const spawned = [];
  const exits = [];
  const returned = launcher.launch(
    "/opt/doclens",
    ["eval", "a fixture with spaces"],
    (command, args, options) => { spawned.push({ command, args, options }); return child; },
    (code) => exits.push(code),
    proc
  );

  assert.equal(returned, child);
  assert.equal(spawned.length, 1);
  assert.equal(spawned[0].command, "/opt/doclens");
  assert.deepEqual(spawned[0].args, ["eval", "a fixture with spaces"],
    "arguments are an array, never a string a shell would re-split");
  assert.equal(spawned[0].options.stdio, "inherit");
  assert.equal(spawned[0].options.shell, undefined, "no shell: the binary path is not a command line");

  proc.emit("SIGTERM");
  assert.deepEqual(child.killed, ["SIGTERM"], "launch wires the signal forwarding, not only the helper");

  child.emit("exit", 7, null);
  assert.deepEqual(exits, [7]);
});

// ---- the extractor --------------------------------------------------------

const ARCHIVE = path.join(os.tmpdir(), "doclens-1.0.0-win-x64.zip");
const DEST = path.join(os.tmpdir(), "a dir; rm -rf ~", "vendor");

test("the extractor never writes to stdout and never reads stdin", () => {
  for (const [archive, platform, hasTar] of [
    [ARCHIVE, "win32", true], [ARCHIVE, "win32", false],
    ["/tmp/doclens-1.0.0-linux-x64.tar.gz", "linux", true]
  ]) {
    const { options } = launcher.extractCommand(archive, DEST, platform, hasTar);
    assert.deepEqual(options.stdio, ["ignore", "ignore", "inherit"],
      `stdout carries JSON-RPC; ${platform} extractor must not touch it`);
  }
});

test("tar is used with an argument array wherever it exists, zip included", () => {
  const zip = launcher.extractCommand(ARCHIVE, DEST, "win32", true);
  assert.match(zip.command, /^[A-Z]:\\.*\\System32\\tar\.exe$/i, "the system's own, whatever tar a shell such as Git Bash puts first on the PATH");
  assert.deepEqual(zip.args, ["-xf", ARCHIVE, "-C", DEST]);

  const tgz = launcher.extractCommand("/tmp/doclens-1.0.0-linux-x64.tar.gz", DEST, "linux", true);
  assert.equal(tgz.command, "tar");
  assert.deepEqual(tgz.args, ["-xzf", "/tmp/doclens-1.0.0-linux-x64.tar.gz", "-C", DEST]);
});

test("the PowerShell fallback passes both paths through the environment, never into the script text", () => {
  const { command, args, options } = launcher.extractCommand(ARCHIVE, DEST, "win32", false);
  assert.equal(command, "powershell.exe");
  assert.deepEqual(args, [
    "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command",
    "Expand-Archive -LiteralPath $env:DOCLENS_ARCHIVE -DestinationPath $env:DOCLENS_DEST -Force"
  ]);
  assert.equal(options.env.DOCLENS_ARCHIVE, ARCHIVE);
  assert.equal(options.env.DOCLENS_DEST, DEST);
  for (const argument of args) {
    assert.ok(!argument.includes(DEST), "a destination path is never interpolated into the command line");
    assert.ok(!argument.includes(ARCHIVE), "an archive path is never interpolated into the command line");
  }
});

// ---- the download bound ---------------------------------------------------

test("the timeout is 60 s by default and DOCLENS_DOWNLOAD_TIMEOUT_MS overrides it", () => {
  assert.equal(launcher.DEFAULT_DOWNLOAD_TIMEOUT_MS, 60000);
  assert.equal(launcher.downloadTimeoutMs({}), 60000);
  assert.equal(launcher.downloadTimeoutMs({ DOCLENS_DOWNLOAD_TIMEOUT_MS: "1500" }), 1500);
  assert.equal(launcher.downloadTimeoutMs({ DOCLENS_DOWNLOAD_TIMEOUT_MS: "0" }), 60000, "0 is not a bound");
  assert.equal(launcher.downloadTimeoutMs({ DOCLENS_DOWNLOAD_TIMEOUT_MS: "soon" }), 60000);
});

test("a server that accepts the connection and never answers ends in a stated timeout", async () => {
  const server = http.createServer(() => { /* hold the request open forever */ });
  await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
  const url = `http://127.0.0.1:${server.address().port}/doclens-1.0.0-linux-x64.tar.gz`;
  try {
    await assert.rejects(
      () => launcher.download(url, { timeoutMs: 150 }),
      (err) => {
        assert.equal(err.message,
          `${url}: timed out after 150 ms (raise DOCLENS_DOWNLOAD_TIMEOUT_MS, or set DOCLENS_BINARY)`);
        return true;
      });
  } finally {
    await new Promise((resolve) => server.close(resolve));
  }
});

test("a body that stops mid-stream is bounded by the same deadline", async () => {
  const server = http.createServer((_request, response) => {
    response.writeHead(200, { "content-length": "1024" });
    response.write("half");
    // and never ends the body
  });
  await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
  const url = `http://127.0.0.1:${server.address().port}/checksums.txt`;
  try {
    await assert.rejects(() => launcher.download(url, { timeoutMs: 150 }), /timed out after 150 ms/);
  } finally {
    await new Promise((resolve) => server.close(resolve));
  }
});

test("a released asset is returned whole, and a non-200 names the status", async () => {
  const server = http.createServer((request, response) => {
    if (request.url === "/checksums.txt") {
      response.writeHead(200, { "content-type": "text/plain" });
      response.end("abc123  doclens-1.0.0-linux-x64.tar.gz\n");
      return;
    }
    response.writeHead(404);
    response.end("no");
  });
  await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
  const base = `http://127.0.0.1:${server.address().port}`;
  try {
    const body = await launcher.download(`${base}/checksums.txt`, { timeoutMs: 5000 });
    assert.equal(body.toString("utf8"), "abc123  doclens-1.0.0-linux-x64.tar.gz\n");
    assert.equal(launcher.checksumOf(body, "doclens-1.0.0-linux-x64.tar.gz"), "abc123");
    assert.throws(() => launcher.checksumOf(body, "doclens-1.0.0-win-x64.zip"),
      /checksums.txt has no entry for doclens-1.0.0-win-x64.zip/);
    await assert.rejects(() => launcher.download(`${base}/missing.tar.gz`, { timeoutMs: 5000 }),
      new RegExp(`${base}/missing.tar.gz: HTTP 404`));
  } finally {
    await new Promise((resolve) => server.close(resolve));
  }
});

// ---- the platform table ---------------------------------------------------

test("the runtime identifier is the release asset's, and an unsupported platform says so", () => {
  assert.equal(launcher.rid("win32", "x64"), "win-x64");
  assert.equal(launcher.rid("win32", "arm64"), "win-arm64");
  assert.equal(launcher.rid("linux", "x64"), "linux-x64");
  assert.equal(launcher.rid("linux", "arm64"), "linux-arm64");
  assert.equal(launcher.rid("darwin", "x64"), "osx-x64");
  assert.equal(launcher.rid("darwin", "arm64"), "osx-arm64");
  assert.throws(() => launcher.rid("aix", "ppc64"), /doclens has no build for aix\/ppc64\./);
  assert.throws(() => launcher.rid("linux", "ia32"), /doclens has no build for linux\/ia32\./);
});

// ---- atomic extraction ----------------------------------------------------

/** A vendor root of this test's own, removed whichever way the test ends. */
function vendorRoot(name) {
  const root = path.join(os.tmpdir(), `doclens-launcher-${name}-${process.pid}-${Date.now()}`);
  fs.mkdirSync(root, { recursive: true });
  return root;
}

/** The names under a directory, sorted, or [] when it is not there at all. */
function entries(dir) {
  return fs.existsSync(dir) ? fs.readdirSync(dir).sort() : [];
}

/** The one asset a `<version>-<rid>` cache directory is allowed to have been filled from. */
function assetFor(name) {
  return `doclens-${name}.${name.includes("win-") ? "zip" : "tar.gz"}`;
}

/** The marker the launcher writes beside a binary it verified, byte for byte. */
function marker(sha, asset) {
  return `${JSON.stringify({ sha256: sha, asset })}\n`;
}

test("an extractor that throws midway leaves no cache directory and no temp directory", () => {
  const root = vendorRoot("throws");
  try {
    assert.throws(
      () => launcher.installExtracted(root, "1.0.0-linux-x64", "doclens", (dir) => {
        fs.writeFileSync(path.join(dir, "half-a-file"), "partial");
        throw new Error("tar exited with 2 extracting doclens-1.0.0-linux-x64.tar.gz");
      }),
      /tar exited with 2 extracting doclens-1\.0\.0-linux-x64\.tar\.gz/);

    assert.deepEqual(entries(root), [], "a failed install leaves nothing at all behind");
    assert.equal(fs.existsSync(path.join(root, "1.0.0-linux-x64")), false,
      "the cache path the next run tests with existsSync was never created");
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test("an archive without the binary in it is refused, and still leaves nothing behind", () => {
  const root = vendorRoot("nobinary");
  try {
    assert.throws(
      () => launcher.installExtracted(root, "1.0.0-linux-x64", "doclens", (dir) => {
        fs.writeFileSync(path.join(dir, "README.md"), "not the binary");
      }),
      /archive did not contain doclens/);
    assert.deepEqual(entries(root), []);
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test("a complete extraction is published under one name, with the marker that says its archive was verified", () => {
  const root = vendorRoot("ok");
  try {
    const binary = launcher.installExtracted(root, "1.0.0-linux-x64", "doclens", (dir) => {
      fs.writeFileSync(path.join(dir, "doclens"), "#!/bin/sh");
      fs.writeFileSync(path.join(dir, "LICENSE"), "Apache-2.0");
    }, { sha256: "a".repeat(64), asset: assetFor("1.0.0-linux-x64") });

    assert.equal(binary, path.join(root, "1.0.0-linux-x64", "doclens"));
    assert.deepEqual(entries(root), ["1.0.0-linux-x64"], "the temp directory is gone; only the cache remains");
    assert.deepEqual(entries(path.join(root, "1.0.0-linux-x64")),
      [launcher.VERIFIED_MARKER, "LICENSE", "doclens"].sort());
    assert.equal(fs.readFileSync(path.join(root, "1.0.0-linux-x64", launcher.VERIFIED_MARKER), "utf8"),
      marker("a".repeat(64), "doclens-1.0.0-linux-x64.tar.gz"),
      "the marker holds the SHA-256 of the archive that was checked and the asset it was checked for");
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test("a cache directory another run already published is reused, and nothing is extracted into it", () => {
  const root = vendorRoot("concurrent");
  const final = path.join(root, "1.0.0-linux-x64");
  fs.mkdirSync(final, { recursive: true });
  fs.writeFileSync(path.join(final, "doclens"), "the winner's binary");
  fs.writeFileSync(path.join(final, launcher.VERIFIED_MARKER), marker("b".repeat(64), assetFor("1.0.0-linux-x64")));
  try {
    let fills = 0;
    const binary = launcher.installExtracted(root, "1.0.0-linux-x64", "doclens", () => { fills += 1; },
      { sha256: "c".repeat(64), asset: assetFor("1.0.0-linux-x64") });

    assert.equal(fills, 0, "the loser of the race does not extract over the winner");
    assert.equal(fs.readFileSync(binary, "utf8"), "the winner's binary");
    assert.deepEqual(entries(root), ["1.0.0-linux-x64"]);
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test("a cached binary is used without downloading anything", async () => {
  const root = vendorRoot("cached");
  const { version } = require("../package.json");
  const final = path.join(root, `${version}-linux-x64`);
  fs.mkdirSync(final, { recursive: true });
  fs.writeFileSync(path.join(final, "doclens"), "cached");
  fs.writeFileSync(path.join(final, launcher.VERIFIED_MARKER), marker("d".repeat(64), assetFor(`${version}-linux-x64`)));
  try {
    let downloads = 0;
    const binary = await launcher.ensureBinary({
      env: {}, target: "linux-x64", vendorRoot: root,
      download: () => { downloads += 1; throw new Error("the launcher must not go to the network"); },
      extract: () => { throw new Error("the launcher must not re-extract a cached binary"); }
    });

    assert.equal(downloads, 0);
    assert.equal(binary, path.join(final, "doclens"));
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test("DOCLENS_BINARY wins over the cache and over the network", async () => {
  assert.equal(await launcher.ensureBinary({ env: { DOCLENS_BINARY: "/opt/doclens" } }), "/opt/doclens");
});

// ---- what the launcher refuses to run -------------------------------------

/** checksums.txt naming one asset with the SHA a body of `content` really has. */
function checksumsFor(asset, content) {
  const sha = createHash("sha256").update(Buffer.from(content)).digest("hex");
  return { sha, text: Buffer.from(`${sha}  ${asset}\n`) };
}

test("the verified archive is extracted from a private directory of its own, never from a path another process could plant", async () => {
  const root = vendorRoot("private-archive");
  const { version } = require("../package.json");
  const asset = `doclens-${version}-linux-x64.tar.gz`;
  const body = "the release the project published";
  const { text } = checksumsFor(asset, body);
  // What an attacker would plant at the path the launcher used to write to and read back.
  const predictable = path.join(os.tmpdir(), `doclens-${process.pid}-${asset}`);
  fs.writeFileSync(predictable, "a planted archive");
  try {
    let handed;
    await launcher.ensureBinary({
      env: {}, target: "linux-x64", vendorRoot: root,
      download: (url) => Promise.resolve(url.endsWith("checksums.txt") ? text : Buffer.from(body)),
      extract: (archive, dir) => {
        handed = { archive, content: fs.readFileSync(archive, "utf8"), dirName: path.basename(path.dirname(archive)) };
        fs.writeFileSync(path.join(dir, "doclens"), "the verified binary");
      }
    });

    assert.notEqual(handed.archive, predictable, "the archive is not written to a predictable temp path");
    assert.equal(handed.content, body, "the extractor reads the bytes that were checked");
    assert.match(handed.dirName, /^doclens-download-.+/, "the archive sits in a directory made for it with a random name");
    assert.equal(fs.existsSync(handed.archive), false, "the archive is removed once it is extracted");
    assert.equal(fs.existsSync(path.dirname(handed.archive)), false, "and so is its directory");
    assert.equal(fs.readFileSync(predictable, "utf8"), "a planted archive", "a file at the old path is neither read nor touched");
  } finally {
    fs.rmSync(predictable, { force: true });
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test("an archive whose SHA-256 is not the one checksums.txt names is refused, and nothing is cached", async () => {
  const root = vendorRoot("mismatch");
  const { version } = require("../package.json");
  const asset = `doclens-${version}-linux-x64.tar.gz`;
  const { sha, text } = checksumsFor(asset, "the release the project published");
  try {
    let extracted = 0;
    await assert.rejects(
      () => launcher.ensureBinary({
        env: {}, target: "linux-x64", vendorRoot: root,
        download: (url) => Promise.resolve(url.endsWith("checksums.txt") ? text : Buffer.from("something else entirely")),
        extract: () => { extracted += 1; }
      }),
      (err) => {
        assert.match(err.message, new RegExp(`^checksum mismatch for ${asset.replace(/\./g, "\\.")}: expected ${sha}, got [0-9a-f]{64}$`));
        return true;
      });

    assert.equal(extracted, 0, "a body that is not the release is never even unpacked");
    assert.deepEqual(entries(root), [], "nothing reaches the cache: no directory, no binary, no marker");
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test("a cached binary with no .verified marker beside it is downloaded again", async () => {
  const root = vendorRoot("unverified");
  const { version } = require("../package.json");
  const asset = `doclens-${version}-linux-x64.tar.gz`;
  const body = "the real archive";
  const { sha, text } = checksumsFor(asset, body);
  const final = path.join(root, `${version}-linux-x64`);
  fs.mkdirSync(final, { recursive: true });
  fs.writeFileSync(path.join(final, "doclens"), "a binary nobody ever verified");
  try {
    let downloads = 0;
    const binary = await launcher.ensureBinary({
      env: {}, target: "linux-x64", vendorRoot: root,
      download: (url) => {
        downloads += 1;
        return Promise.resolve(url.endsWith("checksums.txt") ? text : Buffer.from(body));
      },
      extract: (_archive, dir) => fs.writeFileSync(path.join(dir, "doclens"), "the verified binary")
    });

    assert.equal(downloads, 2, "the archive and checksums.txt were both fetched");
    assert.equal(fs.readFileSync(binary, "utf8"), "the verified binary",
      "the unverified file was replaced, not trusted");
    assert.equal(fs.readFileSync(path.join(final, launcher.VERIFIED_MARKER), "utf8"), marker(sha, asset));
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

// ---- what the .verified marker has to say ---------------------------------

/** A cache directory holding a binary and exactly the marker text given. */
function cacheWith(label, text) {
  const root = vendorRoot(label);
  const final = path.join(root, "1.0.0-linux-x64");
  fs.mkdirSync(final, { recursive: true });
  fs.writeFileSync(path.join(final, "doclens"), "a binary");
  if (text !== null) fs.writeFileSync(path.join(final, launcher.VERIFIED_MARKER), text);
  return { root, final };
}

/**
 * The marker used to be believed because it existed. Its content was never
 * read, so any file of that name -- an empty one, a stray one, one left by a
 * different version's install -- said "verified" just as loudly as the one the
 * launcher writes.
 */
test("a marker that is not the JSON the launcher writes is not a verified install", () => {
  const asset = assetFor("1.0.0-linux-x64");
  const useless = [
    ["", "an empty file"],
    ["not json at all", "a file that is not JSON"],
    [`${"a".repeat(64)}\n`, "the bare digest older versions wrote, which names no asset"],
    ["[]", "JSON that is not an object"],
    ["null", "JSON null"],
    [marker("A".repeat(64), asset), "an upper-case digest, which is not how one is written"],
    [marker("a".repeat(63), asset), "63 hex digits"],
    [marker("a".repeat(65), asset), "65 hex digits"],
    [marker("z".repeat(64), asset), "64 characters that are not hex"],
    [JSON.stringify({ asset }), "a marker with no digest in it at all"]
  ];
  for (const [text, why] of useless) {
    const { root, final } = cacheWith("marker", text);
    try {
      assert.equal(launcher.isVerifiedInstall(final, "doclens", asset), false, `${why} proves nothing`);
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  }
});

test("a marker written for a different asset is rejected", () => {
  const { root, final } = cacheWith("otherasset", marker("a".repeat(64), "doclens-0.9.0-win-x64.zip"));
  try {
    assert.equal(launcher.isVerifiedInstall(final, "doclens", assetFor("1.0.0-linux-x64")), false,
      "a directory verified for another version on another platform is not this directory's cache");
    assert.equal(launcher.isVerifiedInstall(final, "doclens", "doclens-0.9.0-win-x64.zip"), true,
      "and the marker is read rather than ignored: it is a verified install of what it says it is");
    assert.equal(launcher.isVerifiedInstall(final, "doclens", undefined), false,
      "a caller that does not say which asset it expects is told nothing is verified");
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test("a cached binary whose marker names another asset is downloaded again", async () => {
  const root = vendorRoot("wrongasset");
  const { version } = require("../package.json");
  const asset = `doclens-${version}-linux-x64.tar.gz`;
  const body = "the real archive";
  const { sha, text } = checksumsFor(asset, body);
  const final = path.join(root, `${version}-linux-x64`);
  fs.mkdirSync(final, { recursive: true });
  fs.writeFileSync(path.join(final, "doclens"), "a binary verified for some other release");
  fs.writeFileSync(path.join(final, launcher.VERIFIED_MARKER), marker("a".repeat(64), `doclens-${version}-win-x64.zip`));
  try {
    let downloads = 0;
    const binary = await launcher.ensureBinary({
      env: {}, target: "linux-x64", vendorRoot: root,
      download: (url) => {
        downloads += 1;
        return Promise.resolve(url.endsWith("checksums.txt") ? text : Buffer.from(body));
      },
      extract: (_archive, dir) => fs.writeFileSync(path.join(dir, "doclens"), "the verified binary")
    });

    assert.equal(downloads, 2, "the archive and checksums.txt were both fetched");
    assert.equal(fs.readFileSync(binary, "utf8"), "the verified binary");
    assert.equal(fs.readFileSync(path.join(final, launcher.VERIFIED_MARKER), "utf8"), marker(sha, asset),
      "and the marker now names the asset this directory really was filled from");
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

/**
 * Replacing an unverified cache directory used to delete it in place and then
 * rename the new one over it. A delete can fail halfway through, and half a
 * cache directory -- the binary gone, the marker left, or the reverse -- is
 * worse than the one it replaced; on Windows it can refuse outright while
 * another doclens is running the binary inside it. The old directory is now
 * moved aside in one rename, the checked one is renamed in, and the leftover
 * is swept up afterwards.
 */
test("an unverified cache directory is moved aside and replaced whole, and the leftover is swept up", () => {
  const root = vendorRoot("aside");
  const final = path.join(root, "1.0.0-linux-x64");
  fs.mkdirSync(final, { recursive: true });
  fs.writeFileSync(path.join(final, "doclens"), "a binary nobody ever verified");
  fs.writeFileSync(path.join(final, "half-a-file"), "left over from an interrupted install");
  try {
    const binary = launcher.installExtracted(root, "1.0.0-linux-x64", "doclens", (dir) => {
      fs.writeFileSync(path.join(dir, "doclens"), "the verified binary");
    }, { sha256: "f".repeat(64), asset: assetFor("1.0.0-linux-x64") });

    assert.equal(fs.readFileSync(binary, "utf8"), "the verified binary", "the unverified install was replaced, not trusted");
    assert.deepEqual(entries(final), [launcher.VERIFIED_MARKER, "doclens"].sort(),
      "the directory was replaced whole: the interrupted install's leftovers are not in the new one");
    assert.deepEqual(entries(root), ["1.0.0-linux-x64"],
      "and the directory moved aside is gone, so no .stale- copy is left for the next run to trip over");
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test("a cached binary with the marker beside it is trusted, and nothing is downloaded", async () => {
  const root = vendorRoot("verified");
  const { version } = require("../package.json");
  const final = path.join(root, `${version}-linux-x64`);
  fs.mkdirSync(final, { recursive: true });
  fs.writeFileSync(path.join(final, "doclens"), "the verified binary");
  fs.writeFileSync(path.join(final, launcher.VERIFIED_MARKER), marker("e".repeat(64), assetFor(`${version}-linux-x64`)));
  try {
    const binary = await launcher.ensureBinary({
      env: {}, target: "linux-x64", vendorRoot: root,
      download: () => { throw new Error("the launcher must not go to the network"); },
      extract: () => { throw new Error("the launcher must not re-extract a verified binary"); }
    });

    assert.equal(binary, path.join(final, "doclens"));
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});
