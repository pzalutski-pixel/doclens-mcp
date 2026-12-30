# Measuring search

Each fixture is a folder of documents and a `gold.json`: questions, each asked three ways (as written, reworded and
misspelled), and the exact quotes that answer them. `doclens eval` asks `search` every one and scores the page an agent
reads; the main README says what it reports.

| Fixture | Documents | What it is for |
|---|---|---|
| `scheduler` | 4 | Design notes of one small system, whose older notes use other names for the same things |
| `adr` | 17 | Decision records in three folders, some of them replaced by later ones |
| `handbook` | 4 | The bundled example, [`examples/handbook`](../examples/handbook): a policy, the memo that replaces it and a runbook |
| `numbered` | 1 | A specification written as one long numbered list, whose items are found by what they decide |
| `planted` | 1 | A page whose answers share few words with the questions, or stand in more than one place |
| `rfcs` | 125 | A folder of real size: the [Rust RFCs](https://github.com/rust-lang/rfcs) numbered 1500 to 2199, about 2,500 pieces |

The first five are in [`fixtures`](fixtures) and are small, so one passage a place lower moves their scores a lot: they
show that something changed. `rfcs` shows how search does among documents that are all about the same few subjects. Its
questions are in [`fetched/rfcs`](fetched/rfcs); its documents are not in this repository. `run.sh` fetches them at the
commit [`fetched/rfcs/corpus`](fetched/rfcs/corpus) names. 7 of its 60 questions are answered in a table, 13 in a list,
6 in a code block and the rest in prose.

The RFCs are their authors' work. Their repository is moving to Apache-2.0 or MIT, and not all of it is there yet. None
of the documents is in this repository. `gold.json` quotes single lines of them, to say where an answer stands.

A question often has more than one good answer among the RFCs. Beside those found while writing it, the answers come from
a pool: the first 8 pieces that each configuration in the tables below gave for each way of asking, put together per
question with no note of which configuration gave them. One reader turned most of them down by their document and
heading, read whole those that could hold an answer, and accepted a piece when it answers the question by itself. An
answer that no configuration put in its first 8 may be missing and counts for none of them, so the scores say how these
configurations compare, not what share of all the answers each finds.

## Running it

With the Release build made (`dotnet build DocLensMcp.slnx -c Release`), from bash, which on Windows is Git Bash:

```bash
eval/run.sh                    # every fixture against its baselines
eval/run.sh scheduler rfcs     # these alone
eval/run.sh --write            # every baseline written anew
```

It scores each fixture twice: without an embedding model (`DOCLENS_EMBEDDINGS=off`), by `keyword` and `fuzzy`, and with
the default one, which it downloads first if it is not on disk, by `vector` and `hybrid` too. It keeps the fetched
documents and every vector it makes in `artifacts/eval`: the first run embeds the RFCs, which takes minutes, and a later
one only the pieces that changed.

One file in [`baselines`](baselines) holds a fixture's scores for both, each under how its pieces were cut and the model
that embedded them. The model's tokenizer decides where pieces end, so scores with a model and without one are of
different pieces. `doclens eval --baseline` finds the scores of its own setup in the file, whichever machine it runs on,
and when the file has none it compares nothing, says so, and exits with 3; 1 is a score that fell and 2 a run that could
not be made. So one fixture runs by hand the same way with a model or without:

```bash
dotnet src/bin/Release/net10.0/doclens.dll eval eval/fixtures/scheduler --baseline eval/baselines/scheduler.json
```

A change that moves the scores on purpose comes with its baselines written anew and the tables below, which a test holds
to the baselines and prints when they differ.

## Results

Recall@8 / MRR / nDCG@10 over all three ways of asking. `keyword` is keyword search alone, `fuzzy` adds the list that
corrects misspelled words, `vector` is the embedding model's list alone, and `hybrid` is all three, as the server runs.

Without an embedding model:

| Fixture | Questions | `keyword` | `fuzzy` |
|---|---|---|---|
| `adr` | 26 | 0.70 / 0.49 / 0.52 | 0.73 / 0.51 / 0.54 |
| `handbook` | 14 | 0.86 / 0.58 / 0.64 | 0.90 / 0.59 / 0.65 |
| `numbered` | 7 | 0.95 / 0.85 / 0.88 | 1.00 / 0.90 / 0.93 |
| `planted` | 5 | 0.60 / 0.53 / 0.55 | 0.67 / 0.60 / 0.62 |
| `scheduler` | 13 | 0.82 / 0.60 / 0.65 | 0.87 / 0.61 / 0.67 |
| `rfcs` | 60 | 0.55 / 0.50 / 0.46 | 0.57 / 0.53 / 0.48 |

With `bge-small-en-v1.5`, the default:

| Fixture | Questions | `keyword` | `fuzzy` | `vector` | `hybrid` |
|---|---|---|---|---|---|
| `adr` | 26 | 0.70 / 0.49 / 0.52 | 0.73 / 0.51 / 0.54 | 0.87 / 0.64 / 0.69 | 0.78 / 0.57 / 0.61 |
| `handbook` | 14 | 0.86 / 0.58 / 0.64 | 0.90 / 0.59 / 0.65 | 1.00 / 0.82 / 0.86 | 1.00 / 0.74 / 0.80 |
| `numbered` | 7 | 0.95 / 0.83 / 0.86 | 1.00 / 0.89 / 0.92 | 1.00 / 0.86 / 0.90 | 1.00 / 0.90 / 0.92 |
| `planted` | 5 | 0.60 / 0.53 / 0.55 | 0.67 / 0.60 / 0.62 | 1.00 / 0.97 / 0.98 | 1.00 / 0.90 / 0.93 |
| `scheduler` | 13 | 0.82 / 0.60 / 0.65 | 0.87 / 0.61 / 0.67 | 1.00 / 0.83 / 0.87 | 1.00 / 0.75 / 0.82 |
| `rfcs` | 60 | 0.52 / 0.47 / 0.43 | 0.55 / 0.50 / 0.46 | 0.51 / 0.41 / 0.39 | 0.62 / 0.53 / 0.50 |

On the small fixtures the vector list alone scores best or close to it. On the RFCs, where every document speaks of the
same language, it scores lowest, and all three lists together put more of the answers among the passages than any other
configuration, with a model or without. How high the first answer stands is another matter: there `hybrid` with the
model and `fuzzy` without one score the same.
