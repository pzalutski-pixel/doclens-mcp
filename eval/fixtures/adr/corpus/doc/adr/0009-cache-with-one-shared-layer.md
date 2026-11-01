# 9. Cache with one shared layer

Date: 2026-03-11

## Status

Accepted

Supersedes [6. Cache API responses in process](0006-cache-api-responses-in-process.md)

Supersedes [5. Cache rendered pages at the edge](0005-cache-pages-at-the-edge.md)

## Context

Two caches with different lifetimes made price changes show up at different
times on the pages and in the partner API.

## Decision

Rendered pages and API responses are cached in one shared cache in front of
the service, and every entry is dropped when a price changes.

## Consequences

A price change is visible everywhere at the same moment.
