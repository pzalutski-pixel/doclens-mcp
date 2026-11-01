# Cache rendered pages at the edge

* Status: superseded by [ADR-0009](0009-cache-with-one-shared-layer.md)
* Date: 2026-02-10

## Context and Problem Statement

Rendering the catalogue pages costs most of the response time.

## Decision Outcome

Chosen option: "edge cache", because the content delivery network can keep a
rendered catalogue page for five minutes.
