# 3. Store sessions in Redis

Date: 2026-02-02

## Status

Superseded by [8. Store sessions in the database](0008-store-sessions-in-the-database.md)

Supersedes [2. Store sessions in memory](0002-store-sessions-in-memory.md)

## Context

The service now runs as three processes behind a load balancer, and a session
made by one process must be readable by the others.

## Decision

Login sessions are kept in a shared Redis instance with a time to live of
twelve hours.

## Consequences

Redis becomes a service the application cannot start without.
