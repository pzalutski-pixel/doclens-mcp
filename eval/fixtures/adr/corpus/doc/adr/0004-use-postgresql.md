# Use PostgreSQL as the primary database

* Status: accepted 2026-02-03
* Deciders: the platform team
* Date: 2026-02-03

## Context and Problem Statement

The service stores accounts, orders and audit entries, and needs
transactions across all three.

## Considered Options

* PostgreSQL
* A document store

## Decision Outcome

Chosen option: "PostgreSQL", because it gives us transactions across tables
and the team already runs it in production.

### Positive Consequences

* One backup procedure for every table.
