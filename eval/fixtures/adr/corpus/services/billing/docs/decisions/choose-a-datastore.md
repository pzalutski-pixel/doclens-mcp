---
status: accepted
date: 2026-03-20
decision-makers: the billing team
---
# Keep invoices in PostgreSQL

## Context and Problem Statement

The billing service issues invoices that must never change once they are
sent, and finance reads them back for years.

## Decision Outcome

Chosen option: "PostgreSQL", because invoices are kept in an append-only
table with the rest of the billing data and backed up with it.
