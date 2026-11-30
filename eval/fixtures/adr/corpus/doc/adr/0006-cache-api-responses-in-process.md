# 6. Cache API responses in process

Date: 2026-02-12

## Status

Accepted

## Context

The partner API asks for the same price lists many times a minute.

## Decision

Each web process keeps the price lists it served in a local cache for sixty
seconds.

## Consequences

Two processes may answer with price lists up to a minute apart.
