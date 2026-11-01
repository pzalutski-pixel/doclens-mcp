---
status: rejected
date: 2026-02-20
decision-makers: the platform team
---
# Write logs as plain text

## Context and Problem Statement

The log aggregator can read plain text and JSON lines.

## Decision Outcome

Chosen option: "plain text", because people read the logs on the servers
more often than the aggregator does.

### Consequences

* Good, because nothing new has to be learned.
