# Upstream

| Project | Repository | Tag | Commit | Date |
|---|---|---|---|---|
| Tesseract | https://github.com/tesseract-ocr/tesseract | 5.5.5 | 4292f6890aa86ef64eba32090358f40f69dd6d28 | 2026-11-26 |
| Leptonica (via Leptonica.Managed) | https://github.com/DanBloomberg/leptonica | 1.87.0 | | |

Build variant ported: `DISABLED_LEGACY_ENGINE=ON`, `FAST_FLOAT=ON`, `GRAPHICS_DISABLED`.

## Upstream fixes after 5.5.5 adopted

| Commit | Fix |
|---|---|
| de9252bb | QSPLINE constructor: no read of xpts[pointcount] for a segment that starts after the last point (`pointindex < pointcount` guard) |
| eb309eef | fix2 in blobs.cpp: the `gapmin` product is calculated with 64 bits (outlines taller than 2317 pixels) |
| 1350d38e | cutline in blobs.cpp: squared deviations, their sum and the `10 * area` limit use 64 bits |

Rule: only fixes for undefined behaviour or crashes are adopted ahead of a reference bump. For inputs
where 5.5.5 has undefined behaviour, our results follow the fixed upstream code. For all other inputs
results are unchanged.
