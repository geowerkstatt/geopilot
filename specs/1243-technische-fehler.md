# Technische Fehler von Schritten vollständig erfassen und hängende Schritte begrenzen (#1243)

## Begriffe

- **Technischer Fehler** (neu): Ein Fehler, der nichts über die Daten sagt, etwa ein Speicher oder Dienst, der versagt. Ein Prozessor meldet ihn mit einer Exception (er wirft :D). Ein Ergebnis eines Prozessors, etwa «passt nicht» oder «ungültig», ist dagegen immer ein Urteil über die Daten.
- **Laufausgang** (erweitert): `Crashed` gilt auch, wenn sich die Pipeline beim Start nicht erzeugen lässt.
- **Verarbeitung** (geändert): Von einer Verarbeitung bleibt das Protokoll zurück, wenn sich ihre Pipeline beim Start nicht erzeugen lässt. Ein abgelehnter Start und ein Fehler der Datenbank lassen weiter keine Verarbeitung zurück.

## Umsetzung

**Grundsatz.** Ein Prozessor löst bei einem technischen Fehler eine Exception aus. Sein Schritt endet dann mit `Error`, die Exception steht als `ErrorMessage` im Protokoll, und der Lieferant sieht den Fehlerhinweis des Schritts.

**Lesefehler.** `XtfMatcher` (`ExtractIliModelsAsync`) und `InterlisVersionDetection` fangen nur noch `XmlException`. Eine Datei, die kein lesbares XML ist, passt also weiter nicht, und der `XtfMatcher` loggt sie mit dem Grund auf Information. Jede andere Exception lässt den Schritt scheitern, auch beim `XtfMetadataExtractor`, der `InterlisVersionDetection` ebenfalls nutzt.

**ilitools.** Wenn die Zeitgrenze von ilitools-wrapper abläuft, beendet der Wrapper den Aufruf mit einem gRPC-Fehlerstatus statt mit `success = false`, bei ilivalidator, ili2gpkg und xtfdiff. Die Clients in geopilot lösen dann schon heute eine `RpcException` aus. Ein Werkzeug, das mit einem Exit-Code ungleich 0 endet, bleibt «nicht bestanden», bis der Wrapper einen Absturz sicher von ungültigen Daten unterscheiden kann. Wrapper und geopilot lassen sich in beliebiger Reihenfolge ausrollen. In geopilot lösen `IlivalidatorClient`, `Ili2GpkgClient` und `XtfDiffClient` eine Exception aus, wenn die Antwort ohne Status endet, statt das als nicht bestanden zu melden.

**Erzeugen der Pipeline.** Der Start im Web lehnt ein Mandat, dessen Pipeline nicht in der Pipeline-Definition steht, mit 400 ab, bevor geopilot die Pipeline erzeugt. Die maschinelle Lieferung prüft das schon.

Wenn danach `GetUsedBindingTypes` oder `CreatePipeline` in `JobLifecycle.StartAsync` eine Exception auslöst, schreibt geopilot statt des Rollbacks einen Startsatz mit Terminal-Status `Failed`, Laufausgang `Crashed` und der Exception als `FailureReason`, ohne Schritte und ohne Heartbeat. Danach gibt es den Upload frei wie nach jedem Absturz. Fehler der Datenbank enden weiter mit Rollback und 500.

Die Start-Endpunkte antworten dann mit 202 und der Id, im Web wie bei der maschinellen Lieferung. So brauchen Wizard und Clients nur einen Weg für eine fehlgeschlagene Verarbeitung. Die Antwort entsteht wie die Statusabfrage aus dem Protokoll und zeigt die Verarbeitung als fehlgeschlagen, mit dem Fehlerhinweis für einen technischen Fehler. Ein Lauf ohne Schritte, aber mit Laufausgang, gilt dabei nicht als gescheiterter Preflight, weder in der Statusantwort noch im Statusdokument oder in der Protokollansicht. Sonst sähe der Lieferant den Text des Preflights, der ihn auf seine Dateien verweist.

**Zeitgrenze.** Statt einer neuen Zeitgrenze pro Schritt greift `Processing:JobTimeout` hart, denn einen kleineren Wert für einzelne Schritte braucht heute niemand. `PipelineStep.ExecuteProcess` ruft den Prozessor über `Task.Run` auf und wartet nur noch, bis das `CancellationToken` des Laufs abläuft (`WaitAsync`). So greift die Grenze auch bei einem Prozessor, der synchron blockiert. Auf einen Prozessor, der das Token nicht beachtet, wartet geopilot nicht mehr. Sein Schritt endet mit `Cancelled`, und der Lauf bekommt den Laufausgang, den das Token bestimmt, nach der Zeitgrenze also `TimedOut`. Die Verarbeitung endet damit als `Cancelled`, behält ihren Upload und zeigt den Fehlerhinweis der Zeitüberschreitung.

Eine Fortsetzung auf dem verlassenen Task loggt sein Ende als Warnung. Die Stelle bekommt einen `shortcut:`-Kommentar: Ein verlassener Prozessor rechnet im Prozess weiter, bis er von selbst endet oder die Instanz neu startet.

**Andere Repos.** Die Änderung am Wrapper läuft in seinem Repo und nutzt nicht `DEADLINE_EXCEEDED`, denn den meldet der Kanal in geopilot als Abbruch ohne Grund. Im VSA-Plugin stellen der Matcher und die GeoPackage-Erzeugung in dessen Repo auf den Grundsatz um. Das Ticket ist erledigt, wenn beide Änderungen ausgerollt sind.

**Doku.**

- `docs/pipeline/pluginSystem.md`: der Grundsatz bei `PipelineProcessRun`, und beim `CancellationToken`, dass geopilot nach seinem Ablauf nicht mehr auf den Prozessor wartet.
- `docs/Ausfuehrungsprotokoll.md`: Ein Protokoll ohne Schritte mit `Crashed` heisst, dass sich die Pipeline beim Start nicht erzeugen liess.
- README, Absatz mit `Processing:JobTimeout`: Die Grenze greift auch für einen Prozessor, der das Token nicht beachtet.
- Swagger der Start-Endpunkte: 202 auch bei einem technischen Fehler beim Erzeugen der Pipeline.
- CHANGELOG unter Fixed.

## Code-Review

- `JobLifecycle.StartAsync`, `ProcessingController.StartJobAsync` und die Starts in `SubmissionController`: Kunden bauen auf der API auf. Ein Fehler beim Erzeugen der Pipeline gibt 202 statt 400 oder 500.
- `PipelineStep.ExecuteProcess` und `docs/pipeline/pluginSystem.md`: neues architektonisches Konzept, auf das Plugins aufbauen. geopilot verlässt einen Prozessor, der nicht auf den Abbruch reagiert.

## Prüfung

- `XtfMatcherProcessTest`: `RunAsync` löst eine Exception aus, wenn `OpenReadAsync` einer Datei eine `IOException` auslöst, beim Lesen der Modelle wie beim Erkennen der Version. Eine Datei, die kein XML ist, passt weiter nicht.
- `IlivalidatorClientTest` und entsprechende Tests für `Ili2GpkgClient` und `XtfDiffClient`: Eine Antwort ohne Status führt zu einer Exception, ebenso eine mit Fehlerstatus.
- `PipelineStepTest`: Ein Prozessor, der das Token nicht beachtet, endet nach dessen Ablauf sofort mit `Cancelled`, asynchron wie synchron blockierend. Sein späteres Ende steht als Warnung im Log.
- `ProcessingRunnerTest`: Mit kurzem `JobTimeout` endet ein Lauf mit einem solchen Prozessor als `TimedOut`, und mit `MaxConcurrentJobs` 1 läuft danach eine zweite Verarbeitung.
- `JobLifecycleTest`: Wenn `CreatePipeline` eine Exception auslöst, hat das Protokoll einen Lauf mit `Failed`, `Crashed` und der Exception, ohne Schritte. Er lebt nicht, und der Upload ist freigegeben.
- `ProcessingControllerTest`, `SubmissionControllerTest`: Ein Start, bei dem die Factory eine Exception auslöst, gibt 202 mit der Id. Die Antwort zeigt `failed` und den Fehlerhinweis für einen technischen Fehler, ohne Preflight mit `Error` und ohne den Text der Exception. Ein Start im Web mit einem Mandat, dessen Pipeline fehlt, gibt 400.
- `RecordingOutcomesTest`: Ein Lauf ohne Schritte mit `Crashed` gilt nicht als gescheiterter Preflight.
- Smoke-Test im Wizard und als maschinelle Lieferung. Unter der Id zeigt das Protokoll im Admin-Portal jeweils die Ursache.
  - Erzeugen der Pipeline: Mit `dotnet run` nach dem Start `<Storage:PipelineDirectory>` durch eine Datei gleichen Namens ersetzen und mit der Pipeline aus `basicPipeline_01.yaml` starten. Der Wizard zeigt den Fehlerhinweis, nicht den Text des Preflights.
  - Upload-Speicher: Mit `Upload:Backend` `Direct` und `ClamAV:Enabled` `false` einer hochgeladenen XTF-Datei vor dem Start das Leserecht entziehen. Der Schritt des Matchers zeigt den Fehlerhinweis statt einer Meldung zu den Daten.
  - Zeitgrenze des Wrappers: Mit der neuen Version des Wrappers und `PROCESSING_TIMEOUT_MINUTES` 1 eine XTF-Datei liefern, deren Prüfung länger dauert. Der Schritt der Validierung zeigt den Fehlerhinweis statt «nicht bestanden».
- CI ist grün.
