# Keep the search index in OpenSearch

Date: 2026-03-24

## Status

Accepted

## Context

The search service answers catalogue queries with typo tolerance, and its
index is rebuilt from the catalogue every night.

## Decision

The search index lives in an OpenSearch cluster of three nodes, and nothing
but the nightly rebuild writes to it.

## Consequences

A lost index is rebuilt rather than restored.
