# ASR latency — CPU vs GPU (same FSC-250 subset, beam=1)

CPU = device=cpu int8 (current production config). GPU = device=cuda float16 (idle RTX 3080). WER from the beam=5 accuracy pass.

| model | FSC WER% | CPU p50 ms | GPU p50 ms | speedup | CPU p95 | GPU p95 |
|---|---|---|---|---|---|---|
| tiny.en | 6.06 | 454 | 127 | 3.6x | 500 | 176 |
| base.en | 4.33 | 831 | 144 | 5.8x | 919 | 178 |
| distil-small.en | 5.55 | 2032 | 162 | 12.6x | 2229 | 198 |
| small ← prod | 2.90 | 2258 | 194 | 11.6x | 2429 | 228 |
| small.en ← rec | 2.54 | 2215 | 195 | 11.4x | 2451 | 238 |
| distil-medium.en | 3.46 | 4989 | 220 | 22.7x | 5311 | 277 |
| medium.en | 2.08 | 5991 | 299 | 20.0x | 6899 | 363 |
