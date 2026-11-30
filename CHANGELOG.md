# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.0] - 2026-11-29

The first public release. DocLens is an MCP server that lets an AI agent find what a project's
documents say about a question, however it is worded, and answers with the passages as they are
written, each cited to its file, heading and lines. Nothing in an answer is generated.

- **Tested:** CI runs the tests on Linux (x64 and arm64), Windows and macOS, and loads the default
  embedding model in the published binary, the installed .NET tool and the npm launcher.
- **Requirements:** Node.js 18 or later for `npx`, or the .NET 10 SDK to install the tool, or neither
  for a release binary. The models run on the CPU.
- **Distribution:** `doclens-mcp` on npm, `DocLensMcp` on NuGet, self-contained binaries for Windows,
  Linux and macOS on x64 and arm64 on the GitHub release, and `io.github.pzalutski-pixel/doclens` in
  the MCP Registry.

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
