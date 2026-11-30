---
status: accepted
date: 2026-03-04
decision-makers: the platform team
---
# Store sessions in the database

## Context and Problem Statement

Running Redis only for sessions costs an on-call rotation of its own, and the
sessions table would be small.

## Decision Outcome

Chosen option: "sessions table", because login sessions then live in the
PostgreSQL database with everything else and expire after twelve hours.

### Consequences

* Good, because one service fewer has to be kept running.
