# doclens-mcp

[![npm](https://img.shields.io/npm/v/doclens-mcp.svg)](https://www.npmjs.com/package/doclens-mcp)
[![NuGet](https://img.shields.io/nuget/v/DocLensMcp.svg)](https://www.nuget.org/packages/DocLensMcp)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/pzalutski-pixel/doclens-mcp/blob/main/LICENSE)

An MCP server that lets AI agents find what a project's documents say about the task at hand,
however the question is worded, and hands back the passages themselves, cited by file, heading and
lines: keyword, fuzzy and vector search over a folder of Markdown, plain text and HTML, with the
embedding model run locally.

## Requirements

| | Needed for |
|---|---|
| **Node.js 18+** | this launcher, which downloads and runs the server binary |
| A folder of Markdown, plain text or HTML files | the corpus |
| 67 MB of disk for the default embedding model, fetched once | search by meaning; without it, search runs by words alone and says so |

## Quick Start

Fetch the embedding model once, then add the server to your client:

```bash
npx -y doclens-mcp models
```

```json
{
  "mcpServers": {
    "doclens": {
      "command": "npx",
      "args": ["-y", "doclens-mcp"],
      "env": { "DOCLENS_CORPUS_PATH": "/path/to/your/docs" }
    }
  }
}
```

In Claude Code the JSON goes in a project's `.mcp.json`. To use another model or data directory, give
`models` the same `DOCLENS_*` settings as the client.

## What this package does

Downloads the self-contained server binary for your platform from the matching GitHub release,
checks its SHA-256 against that release's `checksums.txt`, refuses a mismatch, and caches it inside
this package, in `vendor/<version>-<runtime identifier>/`. Later runs start the cached binary and
download nothing. Arguments and `SIGINT`, `SIGTERM` and `SIGHUP` are passed to the server, and the
launcher exits with its status. stdout carries the MCP protocol and nothing else.

Node's `fetch` does not read `HTTPS_PROXY`. Behind a proxy, download the release asset by hand, unpack
it, and set `DOCLENS_BINARY` to the `doclens` executable inside, with the `runtimes` folder left beside
it; the launcher then runs it and fetches nothing. Or install the .NET tool with
`dotnet tool install -g DocLensMcp` and give the client `doclens` as its command in place of this
launcher.

## Platforms

| Operating system | Architecture | Runtime identifier |
|---|---|---|
| Windows | x64 | `win-x64` |
| Windows | arm64 | `win-arm64` |
| Linux | x64 | `linux-x64` |
| Linux | arm64 | `linux-arm64` |
| macOS | x64 | `osx-x64` |
| macOS | arm64 | `osx-arm64` |

Node `>=18`. No .NET runtime is needed, because each asset is a self-contained binary.

## Why

An agent searching documents by the words it guessed misses what is written in other words, and a
misspelling finds nothing. DocLens answers with the documents' own words, never a summary of them.

| Without | With |
|---|---|
| `grep "work in staging"` — nothing, where the rule says "may not use the staging environment" | `search` — the rule and the memo that replaced it, first and second |
| `grep contracter` — a misspelling finds nothing | `search` — misspelled words read as the words the documents hold |
| Read whole files into the context | up to 8 passages, then pointers, within about 4,000 tokens |
| Quote from memory | each passage with its key, file, heading path, lines and date; `get` reads it again |
| Reload after every edit | changed files are read again on the next call |

## Tools

Five tools; four of them only read. A tool marked Read never changes the index; the table is
rendered from the published `tools/list` schemas.

<!-- npm-tools:start -->

| Tool | Access | What it returns |
|---|---|---|
| `map` | Read | Outline of the corpus: every document with its title, status and headings (each with its line range, piece count and the labels of its pieces that are numbered list items), and exact totals. |
| `search` | Read | Ranked keyword, fuzzy and vector search of the corpus: up to 8 passages, each piece whole and verbatim with key, source, heading, label, lines, file date and score, then one-line pointers (key, heading, label, lines, first sentence). |
| `load_corpus` | Write | Open or create the index for a corpus and synchronize it. |
| `get` | Read | Resolve a key to its content: a source id for the whole document, 'source#Heading / Path' for one section or 'source#Heading / Path@2' for its second piece, as map and search name them, or 'source:120-140' for those lines of the file as written. |
| `health_check` | Read | Server and corpus status: counts, sync mode and last verification, the formats this build reads, the schema version, and the embedding model and reranker with the state of each file. |

<!-- npm-tools:end -->

Every answer carries `meta.completeness`: `complete` when it is exact and every source was verified
during the call, otherwise `best_effort` with its `reasons`. `search` is always `best_effort`,
because ranking is not enumeration.

## Configuration

| Variable | Default | Description |
|---|---|---|
| `DOCLENS_CORPUS_PATH` | None | A directory of documents, loaded at start |
| `DOCLENS_INCLUDE` | `**/*.md,**/*.markdown,**/*.txt,**/*.html,**/*.htm` | Comma-separated globs saying which files under a corpus directory are documents |
| `DOCLENS_EXCLUDE` | `**/.*/**,**/node_modules/**,**/bin/**,**/obj/**,**/target/**,**/dist/**,**/build/**,**/out/**` | Comma-separated globs taken back out of the include list; `none` excludes nothing |
| `DOCLENS_MAX_FILE_BYTES` | `16777216` | Files larger than this, in bytes, are left out of the listing and reported |
| `DOCLENS_DATA_DIR` | per-OS application data directory | Where each corpus's index and vectors are kept (`corpora/<corpus id>/`) and the model files (`models/`); never inside the corpus |
| `DOCLENS_SYNC` | `strict` | `strict` verifies every answer against the sources; `manual` answers from the last `load_corpus` |
| `DOCLENS_TIMEOUT_SECONDS` | `30` | Time limit for one tool call; at most 86400 |
| `DOCLENS_LOAD_TIMEOUT_SECONDS` | `600` | Time limit for `load_corpus`, the startup load, and a call that must re-read more than half the corpus or more than 500 documents; at most 86400 |
| `DOCLENS_LOG_LEVEL` | `Information` | Logging verbosity on stderr: `Trace`, `Debug`, `Information`, `Warning`, `Error` |
| `DOCLENS_ABSOLUTE_PATHS` | `false` | `true` returns absolute source paths instead of paths relative to the corpus root |
| `DOCLENS_MAX_RESULTS` | `50` | The most results one answer lists: the pieces of a search page and the headings a `get` error names |
| `DOCLENS_EMBEDDINGS` | `local` | Where vectors come from: `local`, a model doclens runs itself; `endpoint`, an OpenAI-compatible `/v1/embeddings`; or `off` |
| `DOCLENS_EMBED_MODEL` | `bge-small-en-v1.5` | The local model: `bge-small-en-v1.5`, `nomic-embed-text-v1.5`, or `bge-m3` (multilingual); with `endpoint`, the endpoint's model |
| `DOCLENS_EMBED_ENDPOINT` | None | The OpenAI-compatible server for `DOCLENS_EMBEDDINGS=endpoint`; https unless it is on this machine |
| `DOCLENS_EMBED_API_KEY` | None | Bearer token sent to `DOCLENS_EMBED_ENDPOINT` |
| `DOCLENS_RERANK` | `off` | `local` runs a local reranker, a cross-encoder that scores a question and a passage together; `off` runs none |
| `DOCLENS_RERANK_MODEL` | `jina-reranker-v1-tiny-en` | The local reranker: `jina-reranker-v1-tiny-en` or `bge-reranker-v2-m3` |
| `DOCLENS_SEARCH_WEIGHTS` | `keyword:1,fuzzy:1,vector:1` | How much each list search merges counts: `keyword`, `fuzzy` (words near misspelled ones) and `vector` (by meaning), as comma-separated `list:weight`, each from 0 to 1000; 0 leaves a list out |
| `DOCLENS_KEYWORD_WEIGHTS` | `text:1,title:1,heading:0.5` | How much a keyword match counts in each part of a piece: its `text`, its document's `title` and its `heading` path, as comma-separated `column:weight`, each from 0 to 1000 |
| `DOCLENS_MODEL_DIR` | None | A folder already holding the model files; doclens then reads them there and never downloads |
| `DOCLENS_EMBED_THREADS` | half the processors, at most 8 | CPU threads each local model works with; at most the processors this machine has |
| `DOCLENS_ONE_SERVER_PER_CLIENT` | `on` | `on`: when one process starts a second server on a corpus, the newer asks the older to stop, and ends it if it still runs 30 seconds later; `off` keeps every server running, for a host that runs several sessions from one process |

Two more variables belong to this launcher rather than to the server:

| Variable | Default | Description |
|---|---|---|
| `DOCLENS_BINARY` | None | Runs this executable instead of downloading one |
| `DOCLENS_DOWNLOAD_TIMEOUT_MS` | `60000` | Bounds each download, in milliseconds |

## Documentation

Full tool reference, how search works, the models and the measured results:
[GitHub](https://github.com/pzalutski-pixel/doclens-mcp)
