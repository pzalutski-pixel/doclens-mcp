# Job Scheduler

The scheduler assigns jobs to workers.

## Reordering

A re-ordered job finishes its current step before rerouting.
Reordering never cancels a running step.

## Priorities

Jobs are scheduled strictly by priority; ties break by submission time.

## Retries

A failed step is retried at most three times.
