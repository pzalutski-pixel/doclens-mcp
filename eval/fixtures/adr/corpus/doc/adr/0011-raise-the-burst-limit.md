# 11. Raise the burst limit for nightly imports

Date: 2026-04-01

## Status

Accepted

Amends [10. Rate limit the partner API per client](0010-rate-limit-per-client.md)

## Context

Nightly imports send their requests in bursts and hit the per-client limit
although their daily total is small.

## Decision

Between one and five in the morning a client may send a burst of five hundred
requests before its bucket is empty.

## Consequences

The nightly imports finish without retries.
