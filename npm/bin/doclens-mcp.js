#!/usr/bin/env node
// Launcher for the doclens MCP server. Downloads the self-contained binary for
// this platform from the matching GitHub release once, verifies its SHA-256
// against the release's checksums.txt, caches it next to this package, and
// runs it with stdio inherited. No .NET runtime is needed on the machine.
//
// stdout belongs to the MCP protocol: this file never writes to it. Every
// message it has of its own goes to stderr.
//
// DOCLENS_BINARY=/path/to/doclens   runs that binary instead. This is also the
//   escape hatch behind a proxy or an air-gapped network: download a release
//   asset by hand and point at it. Node's fetch does not read HTTPS_PROXY.
// DOCLENS_DOWNLOAD_TIMEOUT_MS=60000 bounds each download.

const { spawn, spawnSync } = require("child_process");
const { createHash, randomBytes } = require("crypto");
const fs = require("fs");
const os = require("os");
const path = require("path");
const { version } = require("../package.json");

const REPO = "pzalutski-pixel/doclens-mcp";
// Written inside the cache directory once an archive's SHA-256 has been
// checked against checksums.txt: `{ "sha256": "<64 hex>", "asset": "<name>" }`,
// the digest that was checked and the asset it was checked for. The checksums
// cover the archive, not the binary inside it, so the binary itself cannot be
// re-hashed on a later run; what a later run can do is refuse to trust a
// directory that carries no record of ever having been verified, or one whose
// record is for a different archive. A directory whose binary has no such
// record beside it, or a record for another archive, is not run: the archive
// is downloaded and checked again.
const VERIFIED_MARKER = ".verified";
const DEFAULT_DOWNLOAD_TIMEOUT_MS = 60_000;
// The signals a parent is expected to pass down. SIGHUP matters when a client
// closes the terminal that started it; without forwarding, the server survives
// as an orphan holding the corpus index open.
const FORWARDED_SIGNALS = ["SIGINT", "SIGTERM", "SIGHUP"];

function rid(platform = process.platform, architecture = process.arch) {
  const arch = { x64: "x64", arm64: "arm64" }[architecture];
  const target = { win32: "win", linux: "linux", darwin: "osx" }[platform];
  if (!arch || !target) throw new Error(`doclens has no build for ${platform}/${architecture}.`);
  return `${target}-${arch}`;
}

/** The exit status a parent owes its caller: the child's own code, or 128 + the signal that killed it. */
function exitCodeFor(code, signal) {
  if (typeof code === "number") return code;
  if (!signal) return 0;
  return 128 + (os.constants.signals[signal] ?? 1);
}

/**
 * Passes SIGINT/SIGTERM/SIGHUP down to the child and stops listening once it is
 * gone, so the launcher never keeps the event loop alive on its own. The child
 * decides what a signal means; the launcher only refuses to swallow it.
 */
function forwardSignals(child, proc = process, signals = FORWARDED_SIGNALS) {
  const handlers = signals.map((signal) => {
    const handler = () => {
      try {
        child.kill(signal);
      } catch {
        // The child is already gone; its 'exit' has the last word.
      }
    };
    proc.on(signal, handler);
    return { signal, handler };
  });
  const stop = () => {
    for (const { signal, handler } of handlers) proc.removeListener(signal, handler);
  };
  child.once("exit", stop);
  return stop;
}

function launch(binary, argv = process.argv.slice(2), spawnFn = spawn, exit = (c) => process.exit(c), proc = process) {
  const child = spawnFn(binary, argv, { stdio: "inherit" });
  forwardSignals(child, proc);
  child.on("exit", (code, signal) => exit(exitCodeFor(code, signal)));
  child.on("error", (err) => {
    process.stderr.write(`Error: failed to start doclens: ${err.message}\n`);
    exit(1);
  });
  return child;
}

function downloadTimeoutMs(env = process.env) {
  const configured = Number.parseInt(env.DOCLENS_DOWNLOAD_TIMEOUT_MS ?? "", 10);
  return Number.isInteger(configured) && configured > 0 ? configured : DEFAULT_DOWNLOAD_TIMEOUT_MS;
}

/**
 * One asset, with a bound. A release download that hangs must not hang the MCP
 * client that is waiting for initialize, so the request and the body read share
 * one deadline and the failure says which one it was.
 */
async function download(url, { timeoutMs = downloadTimeoutMs(), fetchImpl = fetch } = {}) {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), timeoutMs);
  try {
    const response = await fetchImpl(url, { redirect: "follow", signal: controller.signal });
    if (!response.ok) throw new Error(`${url}: HTTP ${response.status}`);
    return Buffer.from(await response.arrayBuffer());
  } catch (err) {
    if (controller.signal.aborted) {
      throw new Error(`${url}: timed out after ${timeoutMs} ms (raise DOCLENS_DOWNLOAD_TIMEOUT_MS, or set DOCLENS_BINARY)`);
    }
    throw err;
  } finally {
    clearTimeout(timer);
  }
}

/**
 * The tar to run. On Windows it is the system's own, by its full path: Git Bash puts GNU tar first on the PATH, which
 * reads no zip and takes the C: of a path for a machine's name.
 */
function tarCommand(platform = process.platform) {
  return platform === "win32" ? path.win32.join(process.env.SystemRoot || "C:\\Windows", "System32", "tar.exe") : "tar";
}

function tarAvailable(run = spawnSync) {
  const probe = run(tarCommand(), ["--version"], { stdio: "ignore" });
  return !probe.error && probe.status === 0;
}

/**
 * The extractor, as a command and an argument array — never a shell string. A
 * cache path holds a version and a platform, but it also holds whatever the
 * user's home directory is called, and quoting that into a shell line is how a
 * directory named `a'; rm -rf ~; '` becomes an incident. Windows 10 and 11 ship
 * bsdtar, which reads zip as well as tar.gz; where it is missing, PowerShell's
 * Expand-Archive is given the two paths through the environment, so the script
 * text is a constant with nothing interpolated into it either.
 *
 * stdio is ['ignore', 'ignore', 'inherit']: the extractor must never write a
 * byte to the stdout the MCP client is reading, and its stdin is not a pipe
 * anyone will feed.
 */
function extractCommand(archive, dir, platform = process.platform, hasTar = tarAvailable()) {
  const stdio = ["ignore", "ignore", "inherit"];
  if (archive.endsWith(".zip") && platform === "win32" && !hasTar) {
    return {
      command: "powershell.exe",
      args: [
        "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command",
        "Expand-Archive -LiteralPath $env:DOCLENS_ARCHIVE -DestinationPath $env:DOCLENS_DEST -Force"
      ],
      options: { stdio, env: { ...process.env, DOCLENS_ARCHIVE: archive, DOCLENS_DEST: dir } }
    };
  }
  return {
    command: tarCommand(platform),
    args: [archive.endsWith(".zip") ? "-xf" : "-xzf", archive, "-C", dir],
    options: { stdio }
  };
}

function extract(archive, dir, run = spawnSync) {
  fs.mkdirSync(dir, { recursive: true });
  const { command, args, options } = extractCommand(archive, dir);
  const result = run(command, args, options);
  if (result.error) throw result.error;
  if (result.status !== 0) throw new Error(`${command} exited with ${result.status} extracting ${path.basename(archive)}`);
}

function checksumOf(checksums, asset) {
  const entry = checksums.toString("utf8").split("\n").map((l) => l.trim().split(/\s+/))
    .find(([, name]) => name === asset || name === `*${asset}`);
  if (!entry) throw new Error(`checksums.txt has no entry for ${asset}`);
  return entry[0];
}

/**
 * Publishes an extracted archive at `<vendorRoot>/<name>` and returns the path
 * of the binary inside it. The cache directory a later run tests with
 * existsSync must never be a half-written one, so nothing is written there:
 * `fill` extracts into a `.tmp-<random>` directory beside it on the same
 * filesystem, the binary is checked for while the directory is still private,
 * and the whole directory is then moved into place with one rename.
 *
 * On any failure the temp directory is removed, so a broken download leaves
 * nothing behind at all. A rename that fails because another doclens finished
 * first is not a failure: that run's directory is the one everybody uses, and
 * this one's temp directory is simply discarded.
 */
function installExtracted(vendorRoot, name, exe, fill, verified) {
  const final = path.join(vendorRoot, name);
  const binary = path.join(final, exe);
  const asset = verified && verified.asset;
  if (isVerifiedInstall(final, exe, asset)) return binary;

  fs.mkdirSync(vendorRoot, { recursive: true });
  const tmp = path.join(vendorRoot, `.tmp-${randomBytes(8).toString("hex")}`);
  fs.mkdirSync(tmp);
  try {
    fill(tmp);
    if (!fs.existsSync(path.join(tmp, exe))) throw new Error(`archive did not contain ${exe}`);
    // The marker is written while the directory is still private, so it is
    // published by the same rename as the binary: there is no moment where one
    // exists without the other.
    if (verified) fs.writeFileSync(path.join(tmp, VERIFIED_MARKER), `${JSON.stringify(verified)}\n`);
    try {
      fs.renameSync(tmp, final);
    } catch {
      // A rename that fails because something is already there has two causes.
      // Another run finished first: that directory is verified, it is the one
      // everybody uses, and this one's is discarded. Or what is there is not a
      // verified install of this archive -- a binary with no marker beside it,
      // or a marker for another archive -- and it is replaced by the one that
      // was just checked.
      //
      // Replaced by moving it aside and renaming the new one in, never by
      // deleting it in place: a delete of a cache directory can fail halfway
      // through, and half a cache directory -- the marker gone and the binary
      // left, or the reverse -- is worse than the one it replaced. On Windows
      // it can also simply refuse, because another doclens is running the
      // binary inside it. A rename is one operation, the good directory is in
      // place before the old one is touched again, and the leftover is swept
      // up afterwards.
      if (!isVerifiedInstall(final, exe, asset)) {
        const aside = `${final}.stale-${randomBytes(8).toString("hex")}`;
        fs.renameSync(final, aside);
        try {
          fs.renameSync(tmp, final);
        } catch (again) {
          if (!isVerifiedInstall(final, exe, asset)) throw again;
        } finally {
          // Best effort: the aside directory is nobody's cache any more, and a
          // handle still open on it is not a reason to fail an install that
          // has already succeeded.
          try {
            fs.rmSync(aside, { recursive: true, force: true });
          } catch {
            // Swept up by the next install, or by the user; never by failing here.
          }
        }
      }
    }
  } finally {
    fs.rmSync(tmp, { recursive: true, force: true });
  }
  return binary;
}

/**
 * Whether a cache directory holds the binary and a marker saying that *this*
 * archive was verified into it.
 *
 * The marker is a record, not a proof. checksums.txt covers the archive, not
 * the binary unpacked out of it, so nothing a later run can compute would tell
 * it whether the bytes on disk are still the ones that were checked: whoever
 * can write to the cache directory can write the binary and the marker alike,
 * so write access to the cache is exactly trust in the binary this launcher
 * runs. Anyone who can reach it can already replace the file that gets
 * executed, and no marker scheme changes that.
 *
 * What the marker can do is refuse a directory nobody ever verified, and one
 * verified for something else. So the fast path computes nothing and hashes
 * nothing -- it requires the marker to parse, to carry a 64-hex digest, and to
 * name the asset this `<version>-<rid>` directory is supposed to hold. A
 * marker for another version or another platform is rejected, and the archive
 * is fetched and checked again.
 */
function isVerifiedInstall(dir, exe, asset) {
  if (!fs.existsSync(path.join(dir, exe))) return false;
  let marker;
  try {
    marker = JSON.parse(fs.readFileSync(path.join(dir, VERIFIED_MARKER), "utf8"));
  } catch {
    return false; // absent, unreadable, or not the JSON this launcher writes
  }
  if (!marker || !/^[0-9a-f]{64}$/.test(marker.sha256)) return false;
  return typeof asset === "string" && marker.asset === asset;
}

async function ensureBinary(deps = {}) {
  const env = deps.env ?? process.env;
  if (env.DOCLENS_BINARY) return env.DOCLENS_BINARY;

  const target = deps.target ?? rid();
  const fetch = deps.download ?? download;
  const unpack = deps.extract ?? extract;
  const exe = target.startsWith("win") ? "doclens.exe" : "doclens";
  const vendorRoot = deps.vendorRoot ?? path.join(__dirname, "..", "vendor");
  // One name for the cache directory and one asset it may hold, derived from
  // the same version and RID, so the marker inside a `<version>-<rid>`
  // directory can only ever name that directory's own archive.
  const name = `${version}-${target}`;
  const ext = target.startsWith("win") ? "zip" : "tar.gz";
  const asset = `doclens-${name}.${ext}`;
  const cached = path.join(vendorRoot, name);
  if (isVerifiedInstall(cached, exe, asset)) return path.join(cached, exe);

  const base = `https://github.com/${REPO}/releases/download/v${version}`;
  process.stderr.write(`doclens: downloading ${asset} ...\n`);
  const [archive, checksums] = await Promise.all([fetch(`${base}/${asset}`), fetch(`${base}/checksums.txt`)]);

  const expected = checksumOf(checksums, asset);
  const actual = createHash("sha256").update(archive).digest("hex");
  // Nothing is written anywhere before this line passes: a mismatched archive
  // leaves no temp file, no cache directory and no marker.
  if (actual !== expected) throw new Error(`checksum mismatch for ${asset}: expected ${expected}, got ${actual}`);

  // The archive is written into a directory of its own with a random name,
  // which only this user can enter, and created exclusively ("wx"): no other
  // process can have put a file there first, or swap one in between the
  // checksum above and the extraction below. A predictable path in the shared
  // temp directory could be.
  const own = fs.mkdtempSync(path.join(os.tmpdir(), "doclens-download-"));
  const tmp = path.join(own, asset);
  let binary;
  try {
    fs.writeFileSync(tmp, archive, { flag: "wx", mode: 0o600 });
    binary = installExtracted(vendorRoot, name, exe, (dir) => unpack(tmp, dir), { sha256: actual, asset });
  } finally {
    fs.rmSync(own, { recursive: true, force: true });
  }
  if (!target.startsWith("win")) fs.chmodSync(binary, 0o755);
  return binary;
}

function main() {
  ensureBinary().then((binary) => launch(binary)).catch((err) => {
    process.stderr.write(`Error: could not obtain the doclens binary: ${err.message}\n` +
      `Install it another way: 'dotnet tool install --global DocLensMcp', or download a release asset from ` +
      `https://github.com/${REPO}/releases and set DOCLENS_BINARY.\n`);
    process.exit(1);
  });
}

if (require.main === module) main();

module.exports = {
  DEFAULT_DOWNLOAD_TIMEOUT_MS, FORWARDED_SIGNALS, VERIFIED_MARKER,
  checksumOf, download, downloadTimeoutMs, ensureBinary, exitCodeFor, extract, extractCommand, forwardSignals,
  installExtracted, isVerifiedInstall, launch, main, rid
};
