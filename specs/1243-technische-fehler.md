# Technische Fehler von Schritten vollständig erfassen und hängende Schritte begrenzen (#1243)

## Begriffe

- **Technischer Fehler** (neu): Ein Fehler, der nichts über die Daten sagt, etwa ein Speicher oder Dienst, der versagt. Ein Prozessor meldet ihn mit einer Exception. Ein Ergebnis eines Prozessors, etwa «passt nicht» oder «ungültig», gilt dagegen als Urteil über die Daten.
- **Laufausgang** (erweitert): `Crashed` gilt auch, wenn sich die Pipeline beim Start nicht erzeugen lässt.
- **Verarbeitung** (geändert): Lässt sich ihre Pipeline beim Start nicht erzeugen, bleibt von der Verarbeitung das Protokoll zurück. Ein abgelehnter Start und ein Fehler der Datenbank lassen weiter keine Verarbeitung zurück.
- **Retirement** (geändert): Hat die Verarbeitung einen verlassenen Prozessor, wartet das Retirement, bis er endet.

## Umsetzung

**Grundsatz.** Ein Prozessor löst bei einem technischen Fehler eine Exception aus. Sein Schritt endet mit `Error`, die Ursache steht im Protokoll, und der Lieferant sieht den Fehlerhinweis des Schritts.

**Verschluckte Fehler.** `XtfMatcher`, `InterlisVersionDetection` (auch im `XtfMetadataExtractor`) und `GpkgMetadataExtractor` machen heute aus jedem Fehler beim Lesen ein Urteil über die Daten. Neu bleibt das nur, wenn sich die Datei nicht parsen lässt: kein XML, keine oder eine beschädigte SQLite-Datenbank. Jeder andere Fehler beim Lesen lässt den Schritt scheitern. Der `Ili2GpkgClient` wirft, wenn sich eine Ausgabedatei nicht schreiben lässt, statt «nicht bestanden» zu melden.

**ilitools.** Läuft die Zeitgrenze von ilitools-wrapper ab, beendet der Wrapper den Aufruf bei ilivalidator, ili2gpkg und xtfdiff mit dem gRPC-Status `ABORTED` statt mit `success = false`. `DEADLINE_EXCEEDED` und `CANCELLED` macht der gRPC-Kanal in geopilot zu einem Abbruch ohne Grund. Endet eine Antwort ohne Status, werfen die Clients in geopilot ebenfalls. Wrapper und geopilot lassen sich in beliebiger Reihenfolge ausrollen.

**Erzeugen der Pipeline.** Der Start im Web lehnt ein Mandat, dessen Pipeline nicht in der Pipeline-Definition steht, vorab mit 400 ab. Wirft danach das Erzeugen der Pipeline, endet die Verarbeitung sofort als `Failed` mit Laufausgang `Crashed`, ohne Schritte, und gibt ihren Upload frei. Im Protokoll steht die eigentliche Ursache, auch wenn der Konstruktor eines Prozessors geworfen hat.

Die Start-Endpunkte antworten dann mit 202 und der Id, im Web wie bei der maschinellen Lieferung, damit Wizard und Clients nur einen Weg für eine fehlgeschlagene Verarbeitung kennen. Antwort und Statusabfrage zeigen `failed` mit dem Fehlerhinweis für einen technischen Fehler, die Vorbereitung steht auf `Cancelled`.

Eine Verarbeitung mit Laufausgang gilt nie als gescheiterter Preflight, weder in der Statusantwort noch im Statusdokument oder in der Protokollansicht. Sonst sähe der Lieferant den Text des Preflights, der ihn auf seine Dateien verweist.

**Zeitgrenze.** `Processing:JobTimeout` greift hart, auch für einen Prozessor, der das `CancellationToken` nicht beachtet oder synchron blockiert. Läuft das Token ab, wartet geopilot nicht mehr auf den Prozessor: Sein Schritt endet mit `Cancelled`, der Lauf mit dem Laufausgang, den das Token bestimmt, nach der Zeitgrenze also `TimedOut`.

Ein verlassener Prozessor rechnet im Prozess weiter, bis er von selbst endet oder die Instanz neu startet (`shortcut:`). Er zählt nicht mehr gegen `Processing:MaxConcurrentJobs`, und für verlassene Prozessoren gibt es kein Limit. geopilot entsorgt ihn erst, wenn er endet, und loggt sein Ende als Warnung, ausser er endet mit dem Abbruch. Bis dahin behandelt das Retirement die Verarbeitung wie eine laufende: Sie bleibt mit ihrem Arbeitsverzeichnis, und nach `Processing:JobRetention` warnt jeder Lauf des Aufräumdienstes.

**Andere Repos.** Die Änderung am Wrapper läuft in dessen Repo. Im VSA-Plugin stellen der Matcher und die GeoPackage-Erzeugung auf den Grundsatz um. Den Grund eines gescheiterten Imports bringt die GeoPackage-Erzeugung ins Protokoll, etwa als Statusmeldung oder als Download des Logs. Das Ticket ist erledigt, wenn beide Änderungen ausgerollt sind.

**Doku.**

- `docs/pipeline/pluginSystem.md`: der Grundsatz, und dass geopilot nach Ablauf des Tokens nicht mehr auf den Prozessor wartet.
- `docs/MaschinelleLieferung.md`: Ein 202 kann schon `failed` melden.
- `docs/pipeline/Prozessoren/xtf-matcher.md` und `gpkg-metadaten.md`: was als unlesbar gilt.
- `IIlivalidatorClient` und `IIli2GpkgClient`: die Exception bei einem technischen Fehler.
- Dazu `docs/Ausfuehrungsprotokoll.md` (Protokoll ohne Schritte mit `Crashed`), README zu `Processing:JobTimeout` und `Processing:MaxConcurrentJobs`, Swagger der Start-Endpunkte und CHANGELOG (202 unter Changed, der Rest unter Fixed).

## Code-Review

- `JobLifecycle.StartAsync`, `ProcessingController.StartJobAsync` und die Starts in `SubmissionController`: Kunden bauen auf der API auf. Ein Fehler beim Erzeugen der Pipeline gibt 202 statt 400 oder 500.
- `PipelineStep` und `docs/pipeline/pluginSystem.md`: neues architektonisches Konzept, auf das Plugins aufbauen. geopilot verlässt einen Prozessor, der nicht auf den Abbruch reagiert.
- `IIlivalidatorClient` und `IIli2GpkgClient` in PipelineCore: Plugins bauen darauf auf. Sie werfen neu, wo sie bisher «nicht bestanden» meldeten.

## Prüfung

- Ein Lesefehler aus dem Upload-Speicher lässt den Schritt scheitern. Eine Datei, die kein XML oder keine GeoPackage ist, gilt weiter als nicht passend oder unlesbar. Die ilitools-Clients werfen bei Fehlerstatus und bei einer Antwort ohne Status.
- Der Schritt eines Prozessors, der das Token nicht beachtet, endet nach Ablauf des Tokens sofort mit `Cancelled`, asynchron wie synchron blockierend. Entsorgt wird der Prozessor erst, wenn er endet. Bis dahin wartet das Retirement, und nach `JobRetention` warnt der Aufräumdienst. Mit kurzem `JobTimeout` endet der Lauf als `TimedOut`, und bei `MaxConcurrentJobs` 1 läuft danach eine zweite Verarbeitung.
- Wirft der Konstruktor eines Prozessors, gibt der Start 202. Das Protokoll hält die Verarbeitung mit `Failed`, `Crashed` und der Message des Konstruktors fest, der Upload ist freigegeben. Antwort und Statusabfrage zeigen `failed` mit dem Fehlerhinweis und ohne den Text der Exception. Weder sie noch die Protokollansicht zeigen einen gescheiterten Preflight. Ein Mandat, dessen Pipeline nicht in der Pipeline-Definition steht, gibt im Web 400.
- Smoke-Test im Wizard und als maschinelle Lieferung. Unter der Id zeigt das Protokoll im Admin-Portal jeweils die Ursache.
  - Erzeugen der Pipeline: nach dem Start von geopilot `<Storage:PipelineDirectory>` durch eine Datei gleichen Namens ersetzen.
  - Upload-Speicher, nur im Wizard: mit `Upload:Backend` `Direct` und ohne ClamAV einer hochgeladenen XTF-Datei vor dem Start das Leserecht entziehen.
  - Zeitgrenze des Wrappers: mit der neuen Version und `PROCESSING_TIMEOUT_MINUTES` 1 eine XTF-Datei liefern, deren Prüfung länger dauert. Der Schritt zeigt den Fehlerhinweis statt «nicht bestanden».
- CI ist grün.
