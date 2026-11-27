# Paper-pilot complexity norms — 21-bin table (SOURCE OF TRUTH)

Archived 2026-07-18 from the 2026-07-15 design session (raw data provided by the experimenter).
Any segment-boundary change re-aggregates from THIS table; never re-derive segment norms from
the rounded per-segment numbers in the protocol.

## ERRATUM 2026-07-27 — S4 anchor corrected 16.4 → 15.5, norms rescale to 0/0.61/0.87/1.00

Reproduction against the experimenter's raw phase sheet exposed three defects in the
2026-07-15 published values; all corrected below and in the thesis / protocol:

1. **P1/P2 S4 values 10.7/13.4 were an arithmetic error.** Their raw last timing
   (7:50.26 = 470.26 s / 9:51.55 = 591.55 s) is a **merged cell spanning phases 5+6 =
   official 86–106, 55 pieces** (that's why their ph6 row is empty). The published values
   are exactly those times ÷ 44 (the ph4 piece count — wrong row). Correct: **8.55 / 10.76 s/pc**.
   (The old "ph2/ph6" P1/P2 phase list in the Data section below reflected the same error.)
2. **The archived S2 P3 cell 23.09 was the *uncapped* value.** ph2 has a 3:30 max stuck;
   capped (−30 s): **22.40**. The published segment mean 13.6 only reproduces with 22.40,
   i.e. the 07-15 mean was computed capped but the uncapped number was archived.
3. **The published S4 mean 16.4** reconstructs as P3/P4 aggregated over official 86–106
   whole (no 88-boundary split) + the erroneous P1/P2 values (gives 16.5 ≈ 16.4).

**Corrected S4 (88–106, 49 pcs; straddling bin 86–90 pro-rated by pieces 6/12; P3's ph6
7:00 max stuck capped −240 s):** P1 8.55 / P2 10.76 / P3 21.30 / P4 21.58 → mean **15.5**.
Mean column S1–S3 unchanged (10.5/13.6/14.9). New norms: **0.00 / 0.61 / 0.87 / 1.00**
(denominator 5.9 → 5.08; near-pure linear rescale, so LMM interaction t/p unchanged).
S2↔S3 separation 0.21 → 0.26; the old-boundary (41–65) comparison becomes 0.11 → 0.26.
Note: the confirmatory LMM covariate comes from the formal paper group's
`segment_complexity.csv` (S1/S3 anchors), NOT these pilot norms — reported statistics
are untouched by this erratum.

**Raw phase sheet (P1/P2 phase-level + P3 phase-level, mm:ss; archived 2026-07-27):**

| Phase | Official | Pieces | P1 | P2 | P3 |
|---|---|---|---|---|---|
| 1 | 1–20 | 51 | 5:05.76 | 6:52.97 | 10:37 |
| 2 | 21–34 | 44 | 5:04.57 | 6:20.63 | 16:30 (max stuck 3:30) |
| 3 | 35–60 | 50 | 5:43.33 | 6:32.30 | 24:38 (max stuck 9:30) |
| 4 | 61–85 | 44 | 5:37.25 | 6:44.66 | 26:43 (max stuck 11:00) (wrong 1) |
| 5+6 | 86–106 | 55 | 7:50.26 (merged) | 9:51.55 (merged) | ph5 86–91: 3:05 (wrong 1); ph6 92–106: 19:43 (max stuck 7:00) (wrong 2) |

## Data

- **P3, P4**: bin-level timing (paper instructions, full 77243 build). P3 = novice, one session
  with several large comprehension stucks; P4 = clean full build, 78 min.
- **P1, P2** (experienced builders): only paper-phase-level s/piece exists — ph1 (1–20): 6.0 / 8.1,
  ph2 (21–34): 6.9 / 8.7, ph3 (35–60): 6.9 / 7.8, ph4 (61–85): 7.7 / 9.2, ph5+6 merged
  (86–106, 55 pcs): 8.55 / 10.76. (Values per the 2026-07-27 erratum; the raw phase sheet is
  archived above. The previously listed "ph4 6.2/7.5" and "ph6 10.7/13.4" were wrong-denominator
  artifacts.)
- **P3 capping**: single stuck episodes are capped at 3:00 to match the study's capped-time DV
  semantics. Stucks inside measured segments: ph2 3:30 (S2, −30 s), bin 46–50 9:30 (S3,
  bin 13.80 → **7.35 min**), ph6 7:00 (S4, −240 s). Bins 81–85 (14:35) and ph4 11:00 lie in the
  experimenter infill (61–87), outside all measured segments.

| Official steps | Pieces | P3 (min) | P4 (min) |
|---|---|---|---|
| 1–5 | 10 | 2.03 | 2.22 |
| 6–10 | 12 | 1.62 | 2.37 |
| 11–15 | 12 | 2.82 | 3.55 |
| 16–20 | 17 | 3.88 | 5.12 |
| 21–26 | 17 | 6.78 | 6.23 |
| 27–30 | 15 | 5.45 | 3.12 |
| 31–34 | 12 | 4.70 | 2.65 |
| 35–40 | 13 | 1.97 | 5.62 |
| 41–45 | 8 | 1.02 | 1.60 |
| 46–50 | 7 | 13.80 | 4.95 |
| 51–55 | 12 | 4.30 | 4.75 |
| 56–60 | 10 | 3.37 | 2.42 |
| 61–65 | 12 | 2.55 | 2.13 |
| 66–70 | 8 | 4.30 | 3.50 |
| 71–76 | 6 | 1.22 | 1.98 |
| 77–80 | 10 | 4.00 | 2.93 |
| 81–85 | 8 | 14.58 | 3.52 |
| 86–90 | 12 | 2.65 | 4.00 |
| 91–95 | 11 | 3.88 | 6.70 |
| 96–100 | 14 | 10.87 | 4.35 |
| 101–106 | 18 | 5.32 | 4.57 |
| **TOTAL** | **244** | **101.10** | **78.27** |

## Aggregation method (validated by exact reproduction of the published 2026-07-15 values)

Per segment: s/piece per pilot (P3 capped; P1/P2 = phase value, piece-weighted across phases when
a segment spans a phase boundary) → **unweighted mean of the four pilots** → normalize with the
fixed anchors **S1 = 10.5 (→0.00), S4 = 15.5 (→1.00)** (S4 anchor per 2026-07-27 erratum;
the 07-15 publication used the erroneous 16.4).

Reproduction check: old S3 (41–65) → P1 6.73 / P2 7.73 / P3 22.76 / P4 19.41 → mean 14.16 →
norm 0.62 on the old-anchor scale, matching the published 14.1 / 0.61 to rounding
(0.73 on the corrected-anchor scale).

## Segment norms (FINAL boundaries, S3 = 35–60 since 2026-07-18; values per 2026-07-27 erratum)

| Segment | Official | Pieces | P1 | P2 | P3 (capped) | P4 | Mean s/pc | Norm score |
|---|---|---|---|---|---|---|---|---|
| S1 | 1–20 | 51 | 6.0 | 8.1 | 12.18 | 15.60 | 10.5 | **0.00** |
| S2 | 21–34 | 44 | 6.9 | 8.7 | 22.40 | 16.36 | 13.6 | **0.61** |
| S3 | 35–60 | 50 | 6.9 | 7.8 | 21.61 | 23.21 | **14.9** | **0.87** |
| S4 | 88–106 | 49 | 8.55 | 10.76 | 21.30 | 21.58 | **15.5** | **1.00** |

Notes on the 2026-07-18 S3 re-aggregation:
- 35–60 falls **entirely inside paper phase 3**, so P1/P2 enter exactly (no adjacent-phase
  approximation — cleaner than the old 41–65 norm, which had to borrow ph4 for official 61–65).
- S2↔S3 separation improved from 0.08 (0.53 vs 0.61) to **0.21 (0.53 vs 0.74)** — dropping the
  easy 61–65 tail (12 pcs, ~11–13 s/pc) and adding 35–40 raised S3's mean.
- Monotonicity caveat unchanged: norms still increase with segment order (see protocol §12).
