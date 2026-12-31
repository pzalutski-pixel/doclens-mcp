# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.1.2] - 2026-12-30

### Changed

- **The .NET tool is one NuGet package, `DocLensMcp`, for every platform.** Versions 1.1.0 and 1.1.1
  were seven: one for each platform and one that named them. It runs on .NET 10, which comes with the
  SDK that installs it.

### Fixed

- **On Windows the .NET tool's command is `doclens.exe`**, not a `.cmd` file, so a client starts it as
  `doclens`, without `cmd /c`.

## [1.1.1] - 2026-12-30

### Fixed

- **The npm launcher unpacks its download on Windows when started from Git Bash**, whose own `tar` cannot.

## [1.1.0] - 2026-12-30

The first version published as packages. DocLens is an MCP server that lets an AI agent find what a
project's documents say about a question, however it is worded, and answers with the passages as they
are written, each cited to its file, heading and lines. Nothing in an answer is generated.

- **Tested:** CI runs the tests on Linux (x64 and arm64), Windows and macOS, some of them with the
  default embedding model, and loads that model in the published binary, the installed .NET tool and
  the npm launcher.
- **Requirements:** Node.js 18 or later for `npx`, or the .NET 10 SDK to install the tool, or neither
  for a release binary. The models run on the CPU.
- **Distribution:** `doclens-mcp` on npm, `DocLensMcp` on NuGet, self-contained binaries for Windows,
  Linux and macOS on x64 and arm64 on the GitHub release, and `io.github.pzalutski-pixel/doclens` in
  the MCP Registry.

### Added

- **`search` says how good its evidence is.** Each passage's `found` names the searches that ranked it:
  `words`, `spelling` or `meaning`. A note says when no piece holds any of the question's words, and
  another names the words no document holds and what each was read as.
- **`path` on `search` and `map`** limits them to one folder or document.
- **A key or path that names nothing** is answered with up to five closest ones, and a folder with no
  documents with the files it holds instead, by extension.
- **A document's `status` and `date`, as its front matter states them,** in every answer that speaks of
  the document.
- **`doclens --help` and `doclens --version`.**
- **`doclens eval --data`** keeps the index and vectors between runs. The public fixtures gain a set of
  125 Rust RFCs with 60 questions, and `eval/run.sh` scores them all with and without the model.

### Changed

- **`map` is an overview, not a listing.** It answers in one page of about 4,000 tokens whatever the
  folder's size, at the deepest level that fits: headings, documents or folders. A folder of 231
  documents that took 23 pages takes one.
- **Tables are cut only between their rows**, in Markdown and HTML, and each later piece carries the
  table's header row, which searches match too. A term of an HTML definition list stays with its
  definitions.
- **The day a file was saved is called `modified`**, not `date`.
- **Search answers no longer repeat a passage's document and heading**, which its key holds, or give a
  score, so more passages fit a page.
- **An eval baseline records how its pieces were cut and embedded**, and a run is compared only with
  scores of its own setup (exit code 3 when there are none).
- **The README** fetches the embedding model before setting up the client; eval results are in
  `eval/README.md`.

### Fixed

- **Servers set to read different files of one folder no longer share an index.** One told to leave
  files out could answer from them while another server read them.
- **A damaged index is built again** from the documents, instead of failing every load.
- **A `DOCLENS_CORPUS_PATH` that cannot be opened** is explained in every tool's answer, with what to
  write instead, and the hint for a missing model names the npx command too.
- **Text deleted from a document is erased from the index**, not only hidden from the answers.
- **A Markdown document's front matter is searched and given by `get`**, its lists included. Search used
  to say that no document held words that stood only there.
- **HTML text is parted at the start and end of every block element**, so words of neighbouring elements
  no longer run together, and `rowspan` and `colspan` leave each cell in its own column.
- **`get` on a heading gives its subsections with it**, and a text that is cut is no longer called
  complete: the answer says after which line it stops and gives the key that reads on.
- **`map`, `load_corpus` and `health_check` say how many files of document types DocLens does not read**
  lie beside the documents.
- **An argument a tool does not have is refused**, instead of being ignored.
- **A question about nothing in the documents** no longer returns the nearest passages without a word.
- **Folders the exclude list covers whole are not entered.** Beside a `node_modules` of 30,000 files a
  search took about 600 milliseconds and now takes about 4.
- **A search cursor used with another question is refused**, instead of being answered as if the
  ranking had moved.
- **The build no longer fails when a security advisory is published** for a dependency: a weekly run
  reports it instead. YamlDotNet is updated to 18.1.2 for GHSA-r5w3-c3gf-w53h.

### Removed

- **The `@start-end` form of a key.** `path:120-140` reads lines of a file.
- **`doclens.xml`** is no longer in the packages.

## [1.0.0] - 2026-11-29

The source was made public. No package was published for this version.

### Added

- **Five MCP tools over stdio:** `map`, `search`, `get`, `load_corpus` and `health_check`.
- **A folder of Markdown, plain text and HTML as the corpus**, synchronized on every call: only the
  files whose size or modification time changed are read again.
- **Pieces** of at most 400 tokens, cut at headings, paragraphs, list items and sentences, each keyed
  `path#Heading / Sub@n` with the lines of the file it came from and the file's date; a piece of a
  numbered list item is labelled with the item's number and first words.
- **`search` merges three ranked lists** by weighted reciprocal rank fusion: keyword (SQLite FTS5,
  BM25 over text, title and heading path, each weighted by `DOCLENS_KEYWORD_WEIGHTS`, Porter
  stemming), fuzzy (misspelled words replaced by the nearest corpus words) and vector (a local
  embedding model). An optional local reranker reorders the first 30. Answers are up to 8 passages as
  written, then pointers, within about 4,000 tokens.
- **`get`** reads a piece, a section, a whole document or a range of lines of a file.
- **`map`** outlines the corpus, every document with its headings, line ranges and piece counts, a
  page of about 4,000 tokens at a time with a cursor to the next.
- **Local models run in process on the CPU** through LLamaSharp: `bge-small-en-v1.5` (default),
  `nomic-embed-text-v1.5` and the multilingual `bge-m3`, and the rerankers `jina-reranker-v1-tiny-en`
  and `bge-reranker-v2-m3`. An OpenAI-compatible embeddings endpoint can be used instead.
- **`doclens models`** downloads the configured models from pinned Hugging Face commits, checks each
  against its SHA-256, and with `--check` runs each once.
- **`doclens eval`** scores search against a fixture's gold questions, as written, reworded and
  misspelled, and holds a run to a committed baseline.
- **Every answer states its completeness** (`complete` or `best_effort`, with reasons) and its size.
- **Each corpus keeps its index and vectors in a folder of its own** in the data directory, outside
  the corpus; the model files are shared.
- **One server per corpus for each client.** A server stops when its client or the process that
  started it is gone, and a newer server of the same corpus from the same client stops the older one
  (`DOCLENS_ONE_SERVER_PER_CLIENT=off` keeps both).
- **The server answers at once while `DOCLENS_CORPUS_PATH` loads**; tool calls wait for the load
  within their time limit, and a model downloaded after the server started is used from the next call.
