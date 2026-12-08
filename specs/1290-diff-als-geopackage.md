# XtfDiffProcess um neues Ausgabeformat ergänzen (#1290)

## Umsetzung

**Reihenfolge.** Zuerst ein Release des XTF-Diff-Tools mit der exakten Lage, dann ein Build des ilitools-wrappers, der sie mitgibt, zuletzt geopilot mit den Pins auf diesen Build.

**Exakte Lage.** Mit der neuen Option `--exact-locations` trägt jeder Eintrag des Diffs neben `oldLocation` und `newLocation` die Felder `oldExactLocation` und `newExactLocation`: dieselbe Lage, aber mit Kreisbögen und ungerundet, als ISO-WKB in 2D, geschrieben als Hex-String. Mehrere Geometrien ergeben eine `GEOMETRYCOLLECTION`, ohne Lage fehlt das Feld. Der Wrapper hebt die Tool-Version und gibt die Option immer mit, wie `--locations`; sein Vertrag bleibt. Die Visualisierung zeigt weiter die angenäherte Lage, weil OpenLayers keine Kurven liest.

**Ausgabe.** `XtfDiffResult` bekommt `GpkgDiff` vom Typ `IPipelineFile[]`, das Diff als GeoPackage `diff.gpkg`, benannt nach Format und Inhalt wie `XtfLog`. `Diff` bleibt das JSON des Tools. Wie `Diff` ist `GpkgDiff` leer, wenn sich die Stände nicht vergleichen lassen, und anders als `Diff` auch ohne Änderungen: Ein GeoPackage mit lauter leeren Tabellen zeigt in QGIS nichts, und dass es keine Änderungen gibt, sagt schon die Status-Nachricht. Leer bleibt es auch, wenn das Diff Lagen hat, aber keine exakten: Dann ist der Wrapper zu alt, und eine Warnung im Log nennt seine Mindestversion. So laufen Pipelines, die `GpkgDiff` nicht verwenden, mit einem älteren Wrapper weiter.

**Lesen.** `XtfDiffProcess` liest das Diff mit `DiffFileReader` und zählt die Änderungen in der gelesenen Liste; `CountChangesAsync` fällt weg. `DiffFileReader` und `DiffChange` ziehen dafür von `Processes/XtfDiffVisualization` nach `Processes/XtfDiff` und bleiben intern. `DiffChange` bekommt `OldExactLocation` und `NewExactLocation`, nicht serialisiert (`[JsonIgnore]`), damit sie nicht in die Visualisierung gehen. Weil der Reader streng liest, scheitert an einem Diff ohne `oid` oder mit unbekanntem `changeType` neu schon der Schritt des Vergleichs und nicht erst die Visualisierung.

**Datei.** Ein neuer `DiffGpkgWriter` schreibt die Datei mit `Microsoft.Data.Sqlite` nach GeoPackage 1.4: `application_id` und `user_version`, `gpkg_spatial_ref_sys` mit den drei Pflichteinträgen und EPSG:2056, `gpkg_contents`, `gpkg_geometry_columns` und in `gpkg_extensions` die Kurventypen (`gpkg_geom_MULTICURVE`, `gpkg_geom_MULTISURFACE`). Pooling ist aus wie in `GpkgMetadataExtractorProcess`, damit die Datei danach frei ist. Die Koordinaten übernimmt er unverändert und weist sie als LV95 aus.

Die Datei hat immer alle sieben Tabellen, auch leere, damit ein gespeichertes QGIS-Projekt seine Layer wiederfindet:

| Tabelle | Inhalt | Geometrie |
| --- | --- | --- |
| `old_points`, `old_lines`, `old_polygons` | Teile von `oldExactLocation` | `MULTIPOINT`, `MULTICURVE`, `MULTISURFACE` |
| `new_points`, `new_lines`, `new_polygons` | Teile von `newExactLocation` | ebenso |
| `no_location` | Änderungen ohne Lage in beiden Ständen | keine, `data_type` `attributes` |

Eine Änderung ergibt eine Zeile in jeder Tabelle, in die ein Teil ihrer Lage fällt, in der Reihenfolge des Diffs. Eine geänderte Fläche steht also in `old_polygons` und `new_polygons`, ein hinzugefügtes Objekt nur in Tabellen mit `new_`. Neben `fid` und `geom` hat jede Tabelle die Felder des JSON als Textspalten mit denselben Namen: `oid`, `changeType`, `valueType`, `interlisName`, `attributePath`, `oldValue` und `newValue`, Listen und Strukturen als kompaktes JSON, wie `DiffFileReader` sie liefert. Dazu kommt `objectChangeType`, die Art des Objekts wie auf der Karte der Visualisierung: der `changeType` der Änderung desselben Objekts mit `valueType` `object`, sonst `changed`. Nach dieser Spalte kategorisiert, erscheint eine ergänzte Geometrie an einem geänderten Objekt als geändert und nicht als hinzugefügt. Einen Stil bringt die Datei nicht mit.

**Geometrie.** Der Writer rechnet keine Geometrie. Er liest nur den Aufbau der WKB, also Byte-Reihenfolge, Typ und Anzahl der Teile, und trennt damit die Teile einer `GEOMETRYCOLLECTION` und der Multi-Typen nach Art: Punkte, Kurven (`LINESTRING`, `CIRCULARSTRING`, `COMPOUNDCURVE`) und Flächen (`POLYGON`, `CURVEPOLYGON`). Die Teile kopiert er byte-gleich in den Multi-Typ der Tabelle, hinter einen GeoPackage-Header mit SRS 2056 und ohne Envelope. Ein anderer Typ, etwa mit Z, lässt wie ein zu alter Wrapper nur `GpkgDiff` leer, und eine Warnung im Log nennt den Typ. Eine Datei, der diese Änderung fehlt, sähe aus, als gäbe es sie nicht. Einen räumlichen Index gibt es nicht (`shortcut:`, QGIS zeigt die Layer auch ohne; nachrüsten, wenn grosse Diffs träge werden).

**Pins und Doku.**

- Stub `Geowerkstatt.IlitoolsWrapperApi` und Image auf den Build mit den exakten Lagen; der CHANGELOG nennt ihn als Mindestversion.
- `basicPipeline.yaml`: Der Schritt `comparison` bietet `GpkgDiff` mit `Download` an.
- `docs/pipeline/Prozessoren/xtf-diff.md`: `GpkgDiff` unter *Output* mit Tabellen, Spalten, LV95 und Kreisbögen; bei `Diff` die exakte Lage; das Beispiel bietet `GpkgDiff` wie `Diff` mit `Download` an.
- CHANGELOG unter *Added*.

## Code-Review

- `XtfDiffResult.GpkgDiff`: neu in der Pipeline-Definition. Die Namen der Tabellen und Spalten sind ein Vertrag mit den Lieferanten, die in QGIS darauf aufbauen.

## Prüfung

- Tests zu `DiffGpkgWriter`, die die Datei mit `Microsoft.Data.Sqlite` zurücklesen:
  - Das Golden File des neuen Tool-Releases mit `--locations` und `--exact-locations` ersetzt `xtfDiffToolDiff.json`: die Pflichtteile des GeoPackage samt `gpkg_extensions`; jeder Teil einer exakten Lage byte-gleich in der richtigen Tabelle, im Multi-Typ hinter dem Header mit SRS 2056; die Werte wie im JSON.
  - WKB in beiden Byte-Reihenfolgen. Eine `GEOMETRYCOLLECTION` aus Punkt, Kurve und Fläche ergibt je eine Zeile in drei Tabellen; ein `MULTISURFACE` und ein `CURVEPOLYGON` derselben Lage ergeben einen `MULTISURFACE` mit allen Flächen.
  - `withoutLocations.json`: alle sieben Tabellen, Zeilen nur in `no_location`.
  - `objectChangeType`: `added` beim hinzugefügten Objekt, `changed` bei einer ergänzten Geometrie an einem geänderten Objekt.
- `XtfDiffProcessTest`: `GpkgDiff` enthält `diff.gpkg`, wenn es Änderungen gibt, und ist leer ohne Änderungen, bei `NotComparable`, bei Lagen ohne exakte und bei einem unbekannten Typ wie `POINT Z`, die letzten beiden mit Warnung. Die Tests der Status-Nachricht brauchen vollständige Einträge, weil der Reader streng liest.
- Visualisierung: Die exakten Lagen erscheinen nicht in ihrem JSON.
- Smoke-Test mit `TestData/XtfDiff` in der Pipeline `xtf_diff`: `diff.gpkg` herunterladen und in QGIS ziehen.
  1. Die Layer liegen in LV95 bei Sauge, passend zur Landeskarte.
  2. `a...02` steht nur in `old_polygons`, `a...03` nur in `new_polygons`. Die Bögen von `a...04` und `e...24` bleiben beim Hineinzoomen rund, und das Stützpunkt-Werkzeug zeigt pro Bogen drei Punkte.
  3. Die Einzelobjekte (`c...`) stehen nur in `no_location`, `e...14` steht in `new_polygons` und `new_lines`.
  4. Nach `objectChangeType` kategorisiert, sind hinzugefügte, gelöschte und geänderte Objekte unterscheidbar; `a...06` gilt als geändert.
- CI ist grün.
