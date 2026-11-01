---
status: proposed
date: 2026-04-20
decision-makers: the platform team
---
# Offer a GraphQL endpoint to partners

## Context and Problem Statement

Partners fetch an order and then each of its lines, one request per line.

## Decision Outcome

Chosen option: "GraphQL endpoint", because a partner could then fetch an
order with all its lines in one request.
