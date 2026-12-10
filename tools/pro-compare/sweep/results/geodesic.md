# Buffers: what D-397 left refused, against ArcGIS Pro 3.7 — 2026-12-10

Not a module of arcpy but a cut across Buffer, PairwiseBuffer and MultipleRingBuffer (`cases/geodesic.py`), each case
building its own input the same way on both sides: a three-segment line in UTM 35N, a three-segment line at 60° N in
WGS 84, points and a line beside the antimeridian (WGS 84 and Web Mercator), points near both poles (WGS 84 and NSIDC
polar stereographic, EPSG 3413), and a square in UTM 35N for the rings.

**First run (grapy at 67ab2b66): MATCH 2, REFUSED 7, GRAPY-ERROR 10, DIFF 1 (20 cases). Now: MATCH 23 of 23** (three
MultipleRingBuffer cases were added after the first run). Every case also has Pro's number of parts. The fixes are
pinned in `src/grapy/tests/test_geodesic_buffer.py` (`SidesEndsAndSeamsAsProBuildsThem`).

| Case | First | Now | What Pro does (and grapy now) |
|---|---|---|---|
| Buffer.GEODESIC.FLAT.utm, .FLAT.north | REFUSED | MATCH | the line's buffer ended square at its end vertices |
| Buffer.GEODESIC.LEFT/RIGHT.utm, .LEFT.north | REFUSED | MATCH | one side of the line, and with ROUND ends a quarter circle at each end on that side |
| Buffer.GEODESIC.LEFT.FLAT.utm, .RIGHT.FLAT.north | REFUSED | MATCH | the bare one-sided strip |
| Buffer.PLANAR.LEFT.utm | DIFF | MATCH | **found here:** the planar buffer has the same quarter circles; grapy wrote the bare strip |
| Buffer.PLANAR.RIGHT.FLAT.utm | MATCH | MATCH | |
| Buffer.antimeridian.point, .west, .line, .planar_wgs84 | GRAPY-ERROR | MATCH | cut at the antimeridian into two parts, at −180 and 180 |
| Buffer.antimeridian.webmercator | GRAPY-ERROR | MATCH | the same cut, at ±20,037,508 m |
| PairwiseBuffer.antimeridian, MultipleRingBuffer.antimeridian | GRAPY-ERROR | MATCH | as Buffer |
| Buffer.pole.north, .south | GRAPY-ERROR | MATCH | one polygon spanning every longitude, closed along ±90° |
| Buffer.pole.polarstereographic | GRAPY-ERROR | MATCH | a plain disc round the pole |
| PairwiseBuffer.GEODESIC.north | MATCH | MATCH | |
| MultipleRingBuffer.NONE.utm, .NONE.OUTSIDE_ONLY.utm | — | MATCH | **found here:** under NONE each buffer is whole and they overlap, the widest written first; grapy cut bands as under ALL |
| MultipleRingBuffer.ALL.OUTSIDE_ONLY.utm | — | MATCH | bands, the narrowest first |

Area within 1.2e-4 of Pro's in every Buffer case (1.4e-3 for PairwiseBuffer and the rings, whose circles Pro writes
with fewer vertices); the comparator's tolerance is 5e-3.

**How (grapy/_geodesic.py).** A line's run is buffered one-sided or square-ended in its own azimuthal equidistant
projection; runs overlap by one densified step so a square run end is covered by its neighbour. A piece whose rings
jump across ±180° is unwrapped, a ring that turns through 360° is closed along the pole's latitude, and the result is
cut back into [−180, 180]; projected data takes the piece straight from its AEQD unless that crosses the projection's
own seam, where it is cut in longitude and latitude first.

**What else carried it.** Arcade's BufferGeodetic now densifies along its geodesic segments and uses the same
construction (204 m off on a 2,000 km line before, under 4 m now; `test_arcade_more`).
