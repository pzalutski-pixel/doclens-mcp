# 2. Store sessions in memory

Date: 2026-01-09

## Status

Superseded by [3. Store sessions in Redis](0003-store-sessions-in-redis.md)

## Context

The service runs as a single process and a login session only has to live
as long as that process does.

## Decision

Login sessions are kept in the memory of the web process and are lost when
it restarts.

## Consequences

A deploy logs every user out.
