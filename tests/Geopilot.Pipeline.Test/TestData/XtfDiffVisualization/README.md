# Fixtures of the XTF diff

The diff reader, the XTF diff visualization and the GeoPackage of the XTF diff read these files.

- `xtfDiffToolDiff.json`: the diff of the INTERLIS 2.4 test data of geowerkstatt/XTF-Diff-Tool v1.2.22, `DiffToolTest1_2.4.xtf` against `DiffToolTest2_2.4.xtf` in `src/test/data/IntegrationTest/`, written by the jar of that release with `--locations --exact-locations` and indented with two spaces. Without `oldExactLocation` and `newExactLocation` it equals the file before, `ExpectedDiff_2.4_locations.json` of v1.1.21. It covers every change and value type and the arcs; its exact locations are all little endian, none is a `GEOMETRYCOLLECTION`.
- The other files are written by hand, each for one case of the tests.
