---
date: 2026-05-28
decision-makers: the platform team
---
# Sign the webhooks sent to partners

## Context and Problem Statement

A partner cannot tell a webhook the service sent from one somebody forged.

## Considered Options

* HMAC signatures
* Mutual TLS

## Decision Outcome

Chosen option: "HMAC signatures", because a partner checks each webhook
with a shared secret and no certificate has to be issued.

### Consequences

* Good, because partners need no new infrastructure.
