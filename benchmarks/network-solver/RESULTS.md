# Network solver at 100,000 segments — ADR-322 condition 3

Measured 2026-12-08 on the development machine (Windows 11, .NET 9, Release, workstation GC), `Program.cs` here,
`NetBench.exe 224`: a perturbed grid of 224 × 224 junctions 100 m apart around Ankara, each street with three interior
vertices, 10 % one-way, speeds 30–90 km/h, named by row and column.

| Measure | Result |
|---|---|
| Segments / edges / junctions / parts | 99,904 / 99,904 / 50,176 / 1 |
| Build (`RoadNetwork.Build`, from segments already read) | **283 ms** |
| Graph memory (GC heap before and after, segments kept) | **30.9 MB** |
| Route, 100 random pairs, time cost, A* | median 5.1 ms, p95 22.4 ms, max 35.1 ms |
| Route, time cost, Dijkstra | median 5.3 ms, p95 9.4 ms, max 19.2 ms |
| Route, distance cost, A* | median 1.8 ms, p95 5.6 ms, max 14.0 ms |
| Route, distance cost, Dijkstra | median 3.0 ms, p95 8.3 ms, max 11.0 ms |
| Service area 10 min (54,759 pieces reached): reach | median 9.0 ms, max 25.5 ms |
| Service-area polygons, breaks 5 and 10, trim 100 m | median 247 ms, max 317 ms |
| Closest facility, 100 incidents × 10 facilities, nearest 1 | 117 ms total (1.2 ms per incident) |
| The same reversed, nearest 3 | 329 ms total |

**Reading.** Building is cheap beside reading 100,000 rows from a layer (the read is measured through the server in
condition 4). A* helps under distance and not under time, because the time heuristic divides by the fastest street
(90 km/h) and most streets are slower; Dijkstra's p95 is better there. The polygon grid dominates a service area — a
10-minute area here spans ~15 km, so the 20 m cell grid is close to the 4-million-cell cap. Not tuned further: a
quarter of a second for a 10-minute isochrone over 100,000 segments is inside what a client waits for a service area.
