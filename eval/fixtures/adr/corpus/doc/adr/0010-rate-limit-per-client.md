# Rate limit the partner API per client

* **Status:** accepted
* **Date:** 2026-03-18

## Context and Problem Statement

One partner's batch jobs slowed the API down for every other partner.

## Decision Outcome

Chosen option: "token bucket per client", because each partner then gets one
hundred requests a minute whatever the others send.
