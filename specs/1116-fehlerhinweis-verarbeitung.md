# Verarbeitung nennt keinen Grund, wenn sie nicht an einem Schritt scheitert (#1116)

## Begriffe

- **Fehlerhinweis** (erweitert): Auch eine Verarbeitung bekommt einen Fehlerhinweis, wenn ein technischer Fehler ausserhalb der Schritte, die Zeitüberschreitung oder das Herunterfahren sie beendet. Der Text nennt diesen Grund und die Id der Verarbeitung als Referenz für den Support. Die Einzelheiten, etwa die Exception, stehen nur im Protokoll. Im Code: `ProcessingJobResponse.FailureNotice`.

## Umsetzung

**Wann.** Der Fehlerhinweis hängt nur vom Laufausgang im Protokoll ab (`Recordings.RunOutcome`).

Bei `Crashed` und `Interrupted` meldet er einen technischen Fehler. `Crashed` heisst, dass eine Exception ausserhalb der Schritte den Lauf beendet hat, etwa beim Speichern der Downloads nach einem Schritt oder der Lieferdateien nach dem letzten Schritt. `Interrupted` heisst, dass geopilot die Verarbeitung abgebrochen hat, weil die Datenbank zu lange nicht erreichbar war. Diesen Laufausgang schreibt geopilot aber nur, wenn die Datenbank zurück ist, bevor das Schreiben des Endzustands aufgibt. Meist ist sie es nicht: Dann gilt der Lauf als tot, und die Statusabfrage antwortet 404.

Bei `TimedOut` meldet er die Zeitüberschreitung, bei `ShutDown` das Herunterfahren.

`Completed` bekommt keinen Fehlerhinweis, ebenso eine Verarbeitung ohne Laufausgang. Bei `Completed` lief die Pipeline zu Ende, und ihre Schritte melden das Ergebnis selbst.

Der Fehlerhinweis wird nicht gespeichert, und es braucht keine Migration. Die Abbildung des Protokolls auf die Statusantwort leitet ihn ab und liest dafür nur den Laufausgang. Deshalb gelangt kein Text einer Exception in die Antwort.

**Feld.** `ProcessingJobResponse` bekommt das Feld `FailureNotice` (`LocalizedText?`), in JSON `failureNotice`. Es trägt den Fehlerhinweis der Verarbeitung und ist sonst `null`. Die Antwort `202` beim Start hat nie einen Fehlerhinweis, weil der Lauf dann noch keinen Laufausgang hat. Die Beschreibung in Swagger sagt, dass das Feld nur einen festen Text trägt und nie den Text einer Exception. Der Wizard leitet den Text nicht selbst aus `runOutcome` ab, weil das Statusdokument ihn ohnehin vom Server braucht. So gibt es jeden Text nur einmal.

**Texte.** Drei feste `LocalizedText` in `DtoMapperExtensions` neben `PreflightFailedMessageTemplate`, auf Deutsch, Englisch, Französisch und Italienisch, mit der Id für `{jobId}`:

> Bei der Verarbeitung ist ein technischer Fehler aufgetreten. Bitte wenden Sie sich an den Support. Referenz für den Support: {jobId}.

> Die Verarbeitung hat die maximale Dauer überschritten und wurde abgebrochen. Bitte wenden Sie sich an den Support. Referenz für den Support: {jobId}.

> Die Verarbeitung wurde wegen Wartungsarbeiten an geopilot abgebrochen. Bitte versuchen Sie es erneut. Referenz für den Support: {jobId}.

Wie der Fehlerhinweis eines Schritts raten die ersten beiden nicht zu einem weiteren Versuch, denn ob er hilft, weiss geopilot nicht: Ein Speicher, der nicht erreichbar ist, kommt wieder, eine falsche Berechtigung nicht, und eine Zeitüberschreitung hängt von Datenmenge und Last ab. Wie oft ein maschineller Client nach `failed` wiederholt, regelt die Doku. Nur der dritte rät zu einem weiteren Versuch, und zwar ohne «später»: Wer ihn liest, hat ihn von einer laufenden Instanz bekommen.

**Wizard.** Endet eine Verarbeitung, zeigt der Knoten der Verarbeitung im Stepper heute die Meldungen der Bedingungen und, gibt es keine, den Zustand «Fehlgeschlagen» oder «Abgebrochen» (`deliveryProvider.tsx`). Neu folgt auf die Meldungen der Bedingungen der Fehlerhinweis der Verarbeitung, und den Zustand zeigt der Knoten nur noch, wenn es beides nicht gibt. Am erneuten Start nach dem Herunterfahren ändert sich nichts, denn der Wizard startet neu, bevor er Meldungen zeigt. Gibt er auf, etwa nach zwei erneuten Starts, zeigt der Knoten den Fehlerhinweis zum Herunterfahren.

**Statusdokument.** `SubmissionController.BuildResponse` nimmt den Fehlerhinweis in `messages` auf. Er steht nach den Meldungen der Schritte und hat das Gewicht `error`. Im Feld `step` steht `processing`, weil der Fehlerhinweis zu keinem Schritt gehört. Die Meldung, dass geopilot die Lieferung nicht erstellen konnte, steht schon heute so in `messages`, mit `step` `delivery`. Am Zustand des Versuchs ändert sich nichts: `state` ist wie heute `failed`.

**Doku.**

- `docs/MaschinelleLieferung.md` unter «Status abfragen», beim Absatz zu `messages`: Wenn die Verarbeitung nicht an einem Schritt scheitert, sondern an einem technischen Fehler, an der Zeitüberschreitung oder am Herunterfahren von geopilot, steht dort ihr Fehlerhinweis mit `step` `processing` und `error`. Für jeden Fehlerhinweis gilt: Endet auch der nächste Versuch mit `failed`, wendet sich der Client mit der Id an den Support.
- Swagger: `failureNotice` an `ProcessingJobResponse`, und `step` an `SubmissionMessage` nennt `processing`.
- `GLOSSARY.md`: Der Eintrag Fehlerhinweis nennt auch die Verarbeitung. Wenn es den Eintrag noch nicht gibt, legt diese Umsetzung ihn nur mit diesem Fall an.
- CHANGELOG unter Fixed: Scheitert eine Verarbeitung nicht an einem Schritt, sondern an einem technischen Fehler (etwa beim Speichern der Downloads oder der Lieferdateien), an der Zeitüberschreitung oder am Herunterfahren von geopilot, nennen der Wizard und das Statusdokument einer maschinellen Lieferung den Grund und eine Referenz für den Support. Die Statusabfrage liefert ihn im neuen Feld `failureNotice`.

## Prüfung

- `DtoMapperExtensionsTest` als Tabellentest über den Laufausgang: `Crashed` und `Interrupted` ergeben den Hinweis auf den technischen Fehler, `TimedOut` den auf die Zeitüberschreitung, `ShutDown` den auf das Herunterfahren, je in vier Sprachen mit der Id. `Completed` und leer ergeben keinen. Die Antwort `202` hat keinen.
- `ProcessingRunnerTest`: Wenn sich die Downloads nach einem Schritt nicht speichern lassen, endet der Lauf mit `Crashed`, und der Schritt bleibt auf `Success`. Die bestehenden Tests `JobFailsWhenItsDeliveryFilesCannotBeStaged` und `JobIsCancelledWhenTheTimeoutHitsWhileItsDeliveryFilesAreStaged` prüfen zusätzlich den Laufausgang `Crashed` und `TimedOut`.
- `ProcessingControllerTest`: Ein Lauf im Protokoll hat `Crashed` und einen `FailureReason` mit Serverpfad. Die serialisierte Antwort enthält den Fehlerhinweis mit der Id, aber nicht den Pfad.
- `SubmissionControllerTest`: Derselbe Lauf als Versuch meldet `failed` und in `messages` den Fehlerhinweis mit `processing` und `error`, ohne den Pfad.
- Cypress mit Intercept wie in `delivery.cy.ts`:
  - Eine Verarbeitung endet mit `state` `failed`, grünen Schritten und `failureNotice`, und der Knoten der Verarbeitung zeigt den Text. Ebenso mit `state` `cancelled` und `runOutcome` `timedOut`.
  - Nach zwei erneuten Starts mit `runOutcome` `shutDown` zeigt der Knoten den Text statt «Abgebrochen».
- Smoke-Test:
  - Nach dem Start `<Storage:AssetsDirectory>/staging` durch eine Datei gleichen Namens ersetzen. Dann angemeldet und mit Lieferrecht eine Pipeline mit einer Ausgabe `Delivery` starten. Der Wizard zeigt grüne Schritte und den Hinweis auf den technischen Fehler mit der Id. Unter dieser Id zeigt das Protokoll im Admin-Portal die Exception.
  - `Processing:JobTimeout` auf wenige Sekunden setzen und eine Verarbeitung mit einem längeren Schritt starten: Der Wizard zeigt den Hinweis auf die Zeitüberschreitung.
  - Beide Fälle als maschinelle Lieferung: `messages` enthält denselben Text mit `processing` und `error`.
  - Eine maschinelle Lieferung mit einem längeren Schritt starten, die Instanz sauber stoppen und wieder starten: `messages` enthält den Hinweis auf das Herunterfahren.
  - `Interrupted` prüft nur der Tabellentest, denn auslösen liesse er sich nur mit genauem Timing der Datenbank.
- CI ist grün, auch der Abgleich der generierten Typen, die das neue Feld enthalten.
