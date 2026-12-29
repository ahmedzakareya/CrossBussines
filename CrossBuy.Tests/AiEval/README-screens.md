# Screen-choice sets (AI development plan, phase 0 — 2026-12-29)

- `screens-dev.jsonl` — the development set. Its misses may be read and worked on.
- `screens-heldout.jsonl` — THE HELD-OUT SET. Written once, for measuring only. A miss here is reported and
  never answered with a word taken from it; the day it is tuned on, it stops being an honest check.

Each line: `{"id","q","want"}`; `want` is one or more screen ids separated by `|`, or `none`.
Run: `CROSSBUY_SCREENS_EVAL=1 CROSSBUY_SCREENS_EVAL_SET=dev|heldout|<path>` with
`--filter FullyQualifiedName~The_real_engine_measured` (needs the local engine on :8091).
The report (per-module and none/out-of-scope scores) is written to `C:\temp\cb-ai-eval`.

These are written questions. As the question trail (AskTrail) fills, real questions — especially the ones
marked not useful — are added here with the answer an expert would give, never the one that was disliked.
