# ADR 0007: Single deployable worker host with logical workers

## Status
Accepted

## Context
The initial deployment favors operational simplicity while preserving a clean path to independent horizontal scaling.

## Decision
Deploy one `GodForge.Worker` host initially, but isolate consumers and handlers by queue/job type. Contracts must allow later extraction into separate processes without changing Domain/Application behavior.

## Consequences
### Positive
- Simpler local and initial production deployment.

### Negative
- One process can suffer noisy-neighbor effects and requires careful concurrency limits.

## Implementation Constraints
- No giant universal consumer.
- Each logical worker owns explicit queue, timeout, retry and metrics configuration.
