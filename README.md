# DocLens: what your project's documents say, found and cited

[![GitHub Release](https://img.shields.io/github/v/release/pzalutski-pixel/doclens-mcp)](https://github.com/pzalutski-pixel/doclens-mcp/releases)
[![NuGet](https://img.shields.io/nuget/v/DocLensMcp.svg)](https://www.nuget.org/packages/DocLensMcp)
[![npm](https://img.shields.io/npm/v/doclens-mcp.svg)](https://www.npmjs.com/package/doclens-mcp)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](LICENSE)

An MCP server that lets an AI agent find what a project's growing body of writing — design notes,
decision records, specifications, runbooks, meeting notes — says about the task at hand, however the
question is worded, and hands back the passages themselves, each cited to its file, heading and lines.

## Why

An agent reading documents with `grep` finds only the words it guessed, spelled the way it spelled
them. A rule written as "contractors may not use the staging environment" is invisible to a search
for "work in staging", and a misspelled word finds nothing at all. Reading every file instead fills
the context with text that does not answer the question.

DocLens searches the documents three ways at once — by their words, by the words nearest misspelled
ones, and by meaning — and answers with the passages as they are written. Measured with the default
settings on the bundled [`examples/handbook`](examples/handbook), four files (`README.md`,
`policies/access.md`, `memos/2026-03-contractor-staging.md` and `runbooks/staging.md`) in which a 2024
policy keeps contractors out of staging and a 2026 memo replaces that rule:

| Approach | Result |
|----------|--------|
| `grep -ri "work in staging"` | Nothing: no document says it in those words |
| `grep -ri contracter` | Nothing: the word is misspelled |
| `search("may a contractor work in staging")` | First the 2024 rule (`policies/access.md`, line 11), then the 2026 memo that replaces it (`memos/2026-03-contractor-staging.md`, lines 7–9), each the whole paragraph with its key, its lines, the day the file was saved and which searches found it |
| `search("can contracters use the staging enviroment")` | The same two first: the misspelled words are read as the words the handbook holds |
| `search("who signs off when an outside worker needs the test environment")` | The rule, the runbook step that attaches the sponsor's approval, then the memo, found by meaning: it holds none of the question's words but *an* and *the*, and keyword search alone does not find it |

That principle — *the documents' own words, never a summary of them* — runs through every tool.
`search` ranks and quotes, `get` reads a piece, a section, a document or a range of lines as written,
and nothing is generated: no language model writes, shortens or judges an answer, so an answer costs
no model tokens and never says what the documents do not.

## Requirements

| | Needed for |
|---|---|
| **Node.js 18+** for `npx`, the **.NET 10 SDK** to install the NuGet tool, or neither for a release binary | running the server |
| A folder of Markdown, plain text or HTML files | the corpus |
| 67 MB of disk for the default embedding model, fetched once by `doclens models` | search by meaning; without it, search runs by words alone and says so |

Release binaries are self-contained, for Windows, Linux and macOS on x64 and arm64. No GPU is needed:
the models run on the CPU, inside the server's own process.

## Install

Two steps: fetch the embedding model once, then add the server to your client.

**npx** (recommended). The launcher downloads the self-contained binary for your platform from the
GitHub release, checks it against the release's `checksums.txt`, and caches it.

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

**NuGet** (a .NET tool). `dotnet tool install` takes the package for your platform,
`DocLensMcp.<runtime identifier>`, which holds the same self-contained binary as the release archive,
so no .NET runtime is needed to run it.

```bash
dotnet tool install -g DocLensMcp
doclens models
```

```json
{
  "mcpServers": {
    "doclens": { "command": "doclens", "env": { "DOCLENS_CORPUS_PATH": "/path/to/your/docs" } }
  }
}
```

On Windows the installed command is a `doclens.cmd` shim, which a client that starts its command
without a shell cannot run: use `"command": "cmd", "args": ["/c", "doclens"]` there.

**Release binary.** Download the archive for your platform from
[Releases](https://github.com/pzalutski-pixel/doclens-mcp/releases), check it against `checksums.txt`,
unpack it, and use the `doclens` executable as the command, with the `runtimes` folder beside it, where
it loads llama.cpp from; `doclens models` fetches the model. Set `DOCLENS_BINARY` to it and the npm
launcher runs it instead of downloading one.

In Claude Code the JSON goes in a project's `.mcp.json`; restart the session so the tools load.
`DOCLENS_CORPUS_PATH` loads the corpus as the server starts; the server answers the client at once, and
a tool call waits for the load within `DOCLENS_TIMEOUT_SECONDS`. Without it, call `load_corpus` first.
To use another model or data directory, give `models` the same `DOCLENS_*` settings as the client.
Without the model the server still runs: it searches by words alone and says so in every search answer.

`doclens --help` lists the commands, and `doclens --version` prints the version.

## How it works

1. **Orient.** `map` answers in one page of about 4,000 tokens, however large the folder, at the
   deepest level that fits: every document with its headings, or every document, or the folders they lie
   in. Pass a folder or a document as `path` to see that part deeper.
2. **Find.** `search` takes the question as an agent would ask it and returns up to 8 passages, each a
   whole piece as written, then one-line pointers to the next pieces.
3. **Read.** `get` reads a key from `map` or `search` — a piece, its section, the whole document — or
   `source:first-last`, those lines of the file exactly as written.
4. **Edit the documents.** There is nothing to reload. In the default `strict` sync mode every call
   but `health_check` first lists the folder, compares each file's size and modification time with
   the index, and reads again only the files that changed: over a 4-file corpus a second `map`
   answers in about 2 milliseconds with nothing changed and about 7 after one edit; over 300 files,
   in about 20 and 60.

**Pieces.** Each document is cut at its headings into sections, and each section into pieces of at most
400 tokens, counted by the embedding model's own tokenizer (four characters to a token while no local
model is loaded). Whole paragraphs, list items and tables are joined while they fit, and a list item of
at least a quarter of a piece (100 tokens) is a piece of its own. What is too large for one piece is
cut by what it is: a paragraph at its sentences, a list item at its own paragraphs and nested items, a
table between its rows, a code block at its lines. A piece never crosses a heading. Its key is
`path#Heading / Sub@n`: the file's path in the folder, its heading path, and its place under that
heading. A Markdown document's front matter is a piece of its own, `path#@1`, found by everything it
states but the title, which the document's other pieces carry. Every piece keeps the lines of the file
it came from. A piece of a numbered list item keeps its label, the item's number and first words, and
each later piece of a table that was cut keeps the table's header row beside its text, so its values
never lose the names of their columns.

**Three lists, one ranking.** A search runs three ranked lists and merges them by weighted reciprocal
rank fusion (k = 60), each weighted by `DOCLENS_SEARCH_WEIGHTS`. A passage's `found` says which of them
ranked it: `words` (the keyword list), `spelling` (fuzzy) or `meaning` (vector).

```mermaid
flowchart LR
    Q["question"]
    K["<b>keyword</b><br/>SQLite FTS5 · BM25<br/>Porter stems"]
    F["<b>fuzzy</b><br/>misspelled words<br/>replaced by the nearest"]
    V["<b>vector</b><br/>local embedding model<br/>exact cosine"]
    M["<b>merge</b><br/>weighted reciprocal<br/>rank fusion"]
    R["<b>rerank</b><br/>optional, first 30"]
    P["<b>page</b><br/>8 passages, then pointers<br/>about 4,000 tokens"]

    Q --> K & F & V
    K & F & V --> M --> R --> P

    classDef step fill:#f5f7fa,stroke:#4a6785,stroke-width:1px,color:#1b2733;
    class Q,K,F,V,M,R,P step;
```

- **keyword** is BM25 over each piece's text (its table header with it), its document's title and its
  heading path; a word in the title counts as much as one in the text, and a word in the heading path,
  which every piece of its section shares, half as much. Every word is folded to lower case without
  its diacritics and reduced to its Porter stem.
- **fuzzy** is the same search with each word the corpus does not hold replaced by up to three corpus
  words, compared by their stems: within one edit, or two for a stem of more than five letters, and
  never for a stem of less than three. It is empty when no word needed replacing.
- **vector** embeds the question with the local model and compares it with the vector of every piece.
  Pieces are embedded in the background after a load and after each edit, so no call waits for the
  model; a piece without a vector yet is still found by the other two lists. The first load of a corpus
  embeds all of it: 125 documents of about 2,500 pieces took some 3 minutes with the default model on
  4 processor threads. After that only what changed is embedded.
- With `DOCLENS_RERANK=local`, a cross-encoder reads the question with each of the first 30 merged
  pieces and reorders them, within 1.5 seconds; when that runs out, the merged order stands and the
  answer says why.

**The page.** The first pieces of a page, at most 8, are passages, whole and in the document's own words,
only trailing spaces and repeated blank lines left out (`path:first-last` gives the lines exactly as
written); the rest are pointers (key, lines, first sentence) that `get` reads. An answer stays within about 4,000 tokens:
passages that would pass it are given as pointers instead, and if even the pointers do not fit, the
page ends early and `nextCursor` goes on from there.

**How good the evidence is.** Search by meaning always has a nearest piece, even for a question the
documents say nothing about, so the answer says what it knows. A note says when no piece holds any of
the question's words, and that the passages are then only the nearest in meaning and may be unrelated.
Another names the words no document holds, and what each was read as when it was taken for a
misspelling. Notes also say what a page left out, and when the ranking moved since the page before, as
it does while pieces gain vectors; a piece already shown is not shown again.

**One folder.** `path` limits a search to a folder or a document, `docs/design` or
`docs/design/map.md`; a key names its document. The whole search happens there, so a small folder still
fills a page. An argument a tool does not have is refused, never ignored.

Two conventions apply throughout:

- **`completeness: complete`** means the answer is exact, leaves nothing out and every source was
  verified during the call. Anything less is `best_effort`, and `reasons` says why: a text that was cut,
  a file that could not be read, a model file not downloaded yet, pieces still waiting for vectors, or,
  in `map`, files of document types DocLens does not read. `search` is always `best_effort`, because
  ranking is not enumeration.
- **Every answer states its size** in `meta.size`, approximately: one token for every four characters.

Several servers can open one corpus at once, one per client session. Servers that would fill an index
alike share one: the same build of DocLens, the same embedding model or none, and the same
`DOCLENS_INCLUDE`, `DOCLENS_EXCLUDE` and `DOCLENS_MAX_FILE_BYTES`. Any other keeps an index of its own,
so no server ever answers from files it was told to leave out. Servers with the same model share the
corpus's vectors, so no text is embedded twice.

## Tools

Five tools; four of them only read.

| Tool | Description |
|------|-------------|
| `map` | An overview of the corpus, or of the folder or document `path` names, in about 4,000 tokens: every document with its headings if they fit, else every document, else the folders, each with how many documents are under it. Call it first. A document's own map adds its numbered items and its front matter's other fields. `detail` asks for a level (`headings`, `documents` or `folders`), paged with `cursor` when it is long. Totals are exact. |
| `search` | Up to 8 passages for a question, each a whole piece with its key, lines, what found it, and its document's `status`, `date` and `modified` day, then one-line pointers to the next pieces, all within about 4,000 tokens. `path` searches one folder or document, `limit` sets the pieces on a page (20 by default) and `cursor` turns it. Notes say what was left out and which words were not found. Always `best_effort`. |
| `get` | The text of a key: `docs/a.md` for the whole document, `docs/a.md#Heading / Sub` for a section with its subsections, `docs/a.md#Heading / Sub@2` for its second piece, `docs/a.md:120-140` for those lines of the file as written. A text longer than `maxChars` (20,000 by default) is cut, and the answer says after which line and gives the key that reads on. |
| `load_corpus` | Opens a folder as the corpus and synchronizes its index; `force: true` reads every file again. Not needed when `DOCLENS_CORPUS_PATH` is set. |
| `health_check` | Server and corpus status: counts, sync mode and last verification, the formats this build reads, each model with the state of its file, and how many pieces wait for a vector. Does not synchronize. |

`DOCLENS_CORPUS_PATH` is a folder, written as a full path (`/srv/handbook`, `C:\docs`). A URL is refused:
"A corpus is a directory." For a file, or a folder that is not there, every tool's answer says so and
what to write instead. `DOCLENS_INCLUDE` decides which files in it are documents, by default
`**/*.md`, `**/*.markdown`, `**/*.txt`, `**/*.html`, `**/*.htm`, and DocLens reads
`text/markdown`, `text/plain`, `text/html`. A document's key starts with its path in the folder, with
forward slashes. A file the globs take in that is in no format DocLens reads is listed with a warning,
never skipped in silence. A folder with no documents says which files it holds instead, by extension.
A folder that `DOCLENS_EXCLUDE` covers whole, as it does `node_modules` by default, is never entered.
A key or a path that names nothing is answered with the closest ones there are.

A Markdown document's title is the `title` of its YAML or TOML front matter, or else its first
top-level heading. Its front matter's `status` and `date` are given as written, a list as its values
with commas between them, in every answer that speaks of the document, and left out when it states
none. `modified` is the day the file was last saved, which says nothing of when its text was true. An
HTML document's title is its first `<h1>`. A plain-text file's title is its first line, when that line
stands alone and is at most 120 characters. A document with no title is called by its file name,
without the extension.

## Models

The local models run inside the server through [LLamaSharp](https://github.com/SciSharp/LLamaSharp),
the .NET binding of llama.cpp, on the CPU. Each file is pinned to a commit of the Hugging Face repository
that publishes it and checked against its SHA-256 before first use.

| Model | Chosen by | Size | Dimensions | Token window | Licence |
|-------|-----------|------|------------|--------------|---------|
| `bge-small-en-v1.5` (default) | `DOCLENS_EMBED_MODEL` | 67 MB | 384 | 512 | MIT |
| `nomic-embed-text-v1.5` | `DOCLENS_EMBED_MODEL` | 146 MB | 768 | 2,048 | Apache-2.0 |
| `bge-m3`, multilingual: a question in one language finds passages in another | `DOCLENS_EMBED_MODEL` | 635 MB | 1,024 | 8,192 | MIT |
| `jina-reranker-v1-tiny-en` (default) | `DOCLENS_RERANK_MODEL` | 68 MB | a score | 1,024 | Apache-2.0 |
| `bge-reranker-v2-m3` | `DOCLENS_RERANK_MODEL` | 636 MB | a score | 1,024 | Apache-2.0 |

`doclens models` downloads the configured models — the embedding model while `DOCLENS_EMBEDDINGS` is
`local`, the reranker while `DOCLENS_RERANK` is `local` — into the data directory's `models` folder,
resuming a download that stopped, checks each file's SHA-256 and prints where it is.
`doclens models --check` then loads each model and runs it once on a fixed question and passage,
printing its dimensions and timings. With `DOCLENS_MODEL_DIR` set, the files are read from that folder
and never downloaded. The server itself never downloads: until a file is there, search runs by words
alone, and each search answer's `reasons` names the file and the command that fetches it; the first
call after the file arrives opens the corpus again with the model.

`DOCLENS_EMBEDDINGS=endpoint` takes vectors from an OpenAI-compatible `/v1/embeddings` server instead,
named by `DOCLENS_EMBED_ENDPOINT`, with `DOCLENS_EMBED_MODEL` as that server's model; plain `http` is
allowed only to this machine, since `DOCLENS_EMBED_API_KEY` goes on every request. `off` runs search by
words alone.

## Configuration

| Variable | Description | Default |
|----------|-------------|---------|
| `DOCLENS_CORPUS_PATH` | A directory of documents, loaded at start | None |
| `DOCLENS_INCLUDE` | Comma-separated globs saying which files under a corpus directory are documents | `**/*.md,**/*.markdown,**/*.txt,**/*.html,**/*.htm` |
| `DOCLENS_EXCLUDE` | Comma-separated globs taken back out of the include list; `none` excludes nothing | `**/.*/**,**/node_modules/**,**/bin/**,**/obj/**,**/target/**,**/dist/**,**/build/**,**/out/**` |
| `DOCLENS_MAX_FILE_BYTES` | Files larger than this, in bytes, are left out of the listing and reported | `16777216` |
| `DOCLENS_DATA_DIR` | Where each corpus's index and vectors are kept, in a folder of its own, and the model files; never inside the corpus | per-OS application data directory |
| `DOCLENS_SYNC` | `strict` verifies every answer against the sources; `manual` answers from the last `load_corpus` | `strict` |
| `DOCLENS_TIMEOUT_SECONDS` | Time limit for one tool call; at most 86400 | `30` |
| `DOCLENS_LOAD_TIMEOUT_SECONDS` | Time limit for `load_corpus`, the startup load, and a call that must re-read more than half the corpus or more than 500 documents; at most 86400 | `600` |
| `DOCLENS_LOG_LEVEL` | Logging verbosity on stderr: `Trace`, `Debug`, `Information`, `Warning`, `Error` | `Information` |
| `DOCLENS_ABSOLUTE_PATHS` | `true` returns absolute source paths instead of paths relative to the corpus root | `false` |
| `DOCLENS_MAX_RESULTS` | The most results one answer lists: the pieces of a search page and the headings a `get` error names | `50` |
| `DOCLENS_EMBEDDINGS` | Where vectors come from: `local`, a model doclens runs itself; `endpoint`, an OpenAI-compatible `/v1/embeddings`; or `off` | `local` |
| `DOCLENS_EMBED_MODEL` | The local model: `bge-small-en-v1.5`, `nomic-embed-text-v1.5`, or `bge-m3` (multilingual); with `endpoint`, the endpoint's model | `bge-small-en-v1.5` |
| `DOCLENS_EMBED_ENDPOINT` | The OpenAI-compatible server for `DOCLENS_EMBEDDINGS=endpoint`; https unless it is on this machine | None |
| `DOCLENS_EMBED_API_KEY` | Bearer token sent to `DOCLENS_EMBED_ENDPOINT` | None |
| `DOCLENS_RERANK` | `local` runs a local reranker, a cross-encoder that scores a question and a passage together; `off` runs none | `off` |
| `DOCLENS_RERANK_MODEL` | The local reranker: `jina-reranker-v1-tiny-en` or `bge-reranker-v2-m3` | `jina-reranker-v1-tiny-en` |
| `DOCLENS_SEARCH_WEIGHTS` | How much each list search merges counts: `keyword`, `fuzzy` (words near misspelled ones) and `vector` (by meaning), as comma-separated `list:weight`, each from 0 to 1000; 0 leaves a list out | `keyword:1,fuzzy:1,vector:1` |
| `DOCLENS_KEYWORD_WEIGHTS` | How much a keyword match counts in each part of a piece: its `text`, its document's `title` and its `heading` path, as comma-separated `column:weight`, each from 0 to 1000 | `text:1,title:1,heading:0.5` |
| `DOCLENS_MODEL_DIR` | A folder already holding the model files; doclens then reads them there and never downloads | None |
| `DOCLENS_EMBED_THREADS` | CPU threads each local model works with; at most the processors this machine has | half the processors, at most 8 |
| `DOCLENS_ONE_SERVER_PER_CLIENT` | `on`: when one process starts a second server on a corpus, set to list the same files, the newer asks the older to stop, and ends it if it still runs 30 seconds later; `off` keeps every server running, for a host that runs several sessions from one process | `on` |

A value that cannot be used is replaced, by its default or the nearest value allowed, with a warning on
stderr at startup that `health_check` repeats.

## Where data lives

Nothing is written into the corpus. Everything DocLens keeps is in the data directory:
`DOCLENS_DATA_DIR`, or `%LOCALAPPDATA%\doclens` on Windows, `~/Library/Application Support/doclens` on
macOS, and `$XDG_DATA_HOME/doclens` or `~/.local/share/doclens` on Linux. A data directory inside the
corpus is refused.

```
<data directory>/
├── corpora/
│   └── <corpus id>/                        one folder per corpus, such as handbook-0e21921c
│       ├── index.<tag>.db                  its SQLite index, one per build, model and set of files
│       ├── vectors-<tag>-v<n>.db           its vectors, one per embedding model
│       └── server-<pid>.json               a record of each server running on it
└── models/                                 the model files, shared by every corpus
```

A corpus id is the folder's name and a short hash of the folder's real path, so two folders never share
anything and one folder reached two ways is one corpus; `load_corpus` takes a `corpusId`, a name of your
own in place of the folder's. The index and the vectors are caches, built again from the documents when
they are missing or damaged. A server tidies only the folder of the corpus it opens: an index of another
build, model or set of files, or vectors of another model, goes once nothing has written to it for 14
days.

What you delete from a document leaves the index too: the next call that reads the change erases the
text from the index's files. In an index of more than 8 MB a fragment can stay in unused space until
the corpus is next loaded. The vector file never holds text; the vector of a deleted text stays in it
for up to 14 days.

A server stops when its input ends, when the process that started it ends, or when it gets SIGINT,
SIGTERM or SIGHUP, and answers the call in progress first. When one process starts a second server on a
corpus with the same files, as a client restarting its MCP connection can without stopping the first,
the newer server asks the older one to stop, and ends it 30 seconds later if it is still running.
Servers started by other processes, such as another client session, are left alone. Under the npm
launcher, or `cmd /c`, each server is started by a process of its own, so this applies only when the
client starts `doclens` itself.

## Measuring search

`doclens eval <fixture>` asks `search` every gold question of a fixture three ways — as written,
reworded and misspelled — and scores the page an agent reads, its passages and then its pointers:
recall@8 over the passages, recall@20 over the whole page, MRR and nDCG@10, per configuration and way
of asking, with the median and 95th percentile of each search's time, the time to index and the peak
memory. It scores five configurations: `keyword`; `fuzzy`, keyword merged with the fuzzy list;
`vector`, the embedding model's list alone; `hybrid`, all three at `DOCLENS_SEARCH_WEIGHTS`, as the
server runs; and `hybrid+rerank`, the same with the reranker. A configuration whose model is not on
disk is skipped, saying why.

```bash
doclens eval eval/fixtures/scheduler --baseline eval/baselines/scheduler.json
doclens eval eval/fixtures/handbook --corpus examples/handbook --only keyword,fuzzy
```

`--baseline <file>` fails the run when a quality metric falls more than 0.005 below the baseline, or,
with a model, whose vectors differ a little between processors, by more than one search counts for.
`--write-baseline <file>` writes one. A baseline records how its pieces were cut and embedded, and a run
is compared only with scores of its own setup; when the file has none, nothing is compared and the exit
code is 3. `--configurations <file>` adds named configurations, each a set of `DOCLENS_*` settings, so
models and weights are compared without changing code:
`{ "configurations": [ { "name": "nomic", "settings": { "DOCLENS_EMBED_MODEL": "nomic-embed-text-v1.5" } } ] }`.
`--only <name,...>` runs only those, `--data <folder>` keeps the index and vectors for the next run, and
`--json` prints one JSON object.

[`eval/README.md`](eval/README.md) describes the public fixtures, five small ones and one of 125 Rust
RFCs, with every configuration's scores and the one command that runs them all.

## What DocLens does not do

Worth knowing before you trust a result:

- **It does not decide what is in force.** It finds and quotes; it does not judge which of two
  passages governs. Asked about contractors and staging, it returns the 2024 rule and the 2026 memo
  that replaces it, and the memo's own words say which one stands.
- **It reads Markdown, plain text and HTML only.** PDF, Word, slides, reStructuredText, AsciiDoc and MDX
  are not read; `map`, `load_corpus` and `health_check` say how many such files lie beside the documents.
- **No session transcripts.** It reads the files in the folder and nothing else; an agent's
  conversations are not a source.
- **It does not run page scripts.** HTML is read as the file holds it, so text a page's JavaScript
  would build is not there.
- **Word search needs spaces between words.** In Chinese and Japanese text, keyword and fuzzy search
  match only a whole run of characters between punctuation, so those documents are found by meaning
  alone, and the default model is an English one: use `DOCLENS_EMBED_MODEL=bge-m3`.
- **`search` ranks; it never enumerates.** A passage that answers may sit below the first page; `map`
  and `get` are the exact tools.
- **An edit that keeps a file's size and modification time is invisible** until its next change;
  `load_corpus` with `force: true` reads every file again.
- **A file that two calls in a row run out of time reading is set aside**, named in each answer's
  `reasons`, until it changes or `load_corpus` with `force: true` reads it under the load's longer
  limit.
- **A heading of more than 200 characters is read as text** of the section above it, with a warning.
  A heading is part of the key of every piece under it, and keys are carried whole, so a paragraph
  written as a heading would be repeated in every answer that points into its section. The text is
  still searched.
- **One corpus per server at a time.** `load_corpus` switches the server to another folder.

## Architecture

```mermaid
flowchart TD
    Client["<b>MCP Client</b> (AI Agent)"]
    Server["<b>DocLens</b><br/>JSON-RPC 2.0 over stdio · 5 tools<br/>sources verified on every call"]
    Index["<b>Index</b><br/>SQLite, one folder per corpus<br/>pieces · FTS5 · vector cache"]
    Models["<b>Models</b><br/>llama.cpp through LLamaSharp<br/>in process, on the CPU"]
    Sources["<b>Sources</b><br/>a folder of documents"]

    Client <-->|"stdin/stdout"| Server
    Server <--> Index
    Server --> Models
    Sources -->|"read, never written"| Server

    classDef svc fill:#eef4fb,stroke:#4a6785,stroke-width:1px,color:#1b2733;
    classDef ext fill:#f5f7fa,stroke:#8a94a6,stroke-width:1px,color:#1b2733;
    class Server,Index,Models svc;
    class Client,Sources ext;
```

The MCP protocol is implemented directly over stdio, and the server is one .NET process with its
libraries inside it: Microsoft.Data.Sqlite, Markdig, AngleSharp, YamlDotNet, Tomlyn and LLamaSharp.
Layers under `src/` — Domain, Configuration, Storage, Ingestion, Providers, Application (Queries),
Contracts, Tools, Protocol, Eval — with the direction of every dependency between them enforced by
tests.

## Contributing

```bash
git clone https://github.com/pzalutski-pixel/doclens-mcp.git
cd doclens-mcp
dotnet build DocLensMcp.slnx
dotnet test tests/DocLensMcp.Tests
dotnet format DocLensMcp.slnx --verify-no-changes
```

The tests use stand-in models and need no model files, except a few that run the server as you would,
with the default model: they are skipped unless `DOCLENS_TEST_MODEL_DIR` names the folder that holds
it. CI runs all of them on Linux (x64 and arm64), Windows and macOS, and scores every public fixture
against its baselines without a model and with the default one. It also publishes the self-contained
binary and drives it over stdio, packs and installs the .NET tool, and installs the npm package, and in
each of the three it downloads the default model and runs it once.

## License

Apache License 2.0 — see [LICENSE](LICENSE), [NOTICE](NOTICE) and
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

<!-- mcp-name: io.github.pzalutski-pixel/doclens -->
