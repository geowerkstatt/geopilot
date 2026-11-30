# Verarbeitung nennt keinen Grund, wenn sie nicht an einem Schritt scheitert (#1116)

## Begriffe

- **Fehlerhinweis** (erweitert): Auch eine Verarbeitung bekommt einen Fehlerhinweis, wenn ein technischer Fehler ausserhalb der Schritte, die Zeitüberschreitung oder das Herunterfahren sie beendet. Der Text nennt diesen Grund und die Id der Verarbeitung als Referenz für den Support. Die Einzelheiten, etwa die Exception, stehen nur im Protokoll. Im Code: `ProcessingJobResponse.FailureNotice`.

## Umsetzung

**Wann.** Der Fehlerhinweis hängt nur vom Laufausgang im Protokoll ab (`Recordings.RunOutcome`):

| Laufausgang | Fehlerhinweis |
|---|---|
| `Crashed`, `Interrupted` | technischer Fehler |
| `TimedOut` | Zeitüberschreitung |
| `ShutDown` | Herunterfahren |
| `Completed` | keiner, die Schritte melden das Ergebnis selbst |
| leer | keiner |

Der Fehlerhinweis wird nicht gespeichert. Die Abbildung des Protokolls auf die Statusantwort leitet ihn ab und liest dafür nur den Laufausgang. So gelangt kein Text einer Exception in die Antwort.

**Feld.** `ProcessingJobResponse` bekommt `FailureNotice` (`LocalizedText?`), in JSON `failureNotice`, sonst `null`. Swagger sagt, dass das Feld nur einen festen Text trägt, nie den Text einer Exception. Der Wizard leitet den Text nicht selbst aus `runOutcome` ab, weil das Statusdokument ihn ohnehin vom Server braucht. So gibt es jeden Text nur einmal.

**Texte.** Drei feste `LocalizedText` in `DtoMapperExtensions` neben `PreflightFailedMessageTemplate`, auf Deutsch, Englisch, Französisch und Italienisch, mit der Id für `{jobId}`:

> Bei der Verarbeitung ist ein technischer Fehler aufgetreten. Bitte wenden Sie sich an den Support. Referenz für den Support: {jobId}.

> Die Verarbeitung hat die maximale Dauer überschritten und wurde abgebrochen. Bitte wenden Sie sich an den Support. Referenz für den Support: {jobId}.

> Die Verarbeitung wurde wegen Wartungsarbeiten an geopilot abgebrochen. Bitte versuchen Sie es erneut. Referenz für den Support: {jobId}.

Wie der Fehlerhinweis eines Schritts raten die ersten beiden nicht zu einem weiteren Versuch, denn ob er hilft, weiss geopilot nicht: Ein Speicher, der nicht erreichbar ist, kommt wieder, eine falsche Berechtigung nicht, und eine Zeitüberschreitung hängt von Datenmenge und Last ab. Nur der dritte rät dazu, und zwar ohne «später»: Wer ihn liest, hat ihn von einer laufenden Instanz bekommen.

**Wizard.** Am Ende einer Verarbeitung zeigt der Knoten der Verarbeitung im Stepper (`deliveryProvider.tsx`) nach den Meldungen der Bedingungen neu den Fehlerhinweis. «Fehlgeschlagen» oder «Abgebrochen» zeigt er nur noch, wenn es beides nicht gibt. Nach dem Herunterfahren startet der Wizard wie bisher neu, bevor er Meldungen zeigt. Erst wenn er aufgibt, etwa nach zwei erneuten Starts, erscheint der Fehlerhinweis.

**Statusdokument.** `SubmissionController.BuildResponse` nimmt den Fehlerhinweis nach den Meldungen der Schritte in `messages` auf, mit `error` und mit `step` `processing`, weil er zu keinem Schritt gehört. So steht dort schon heute die Meldung, dass geopilot die Lieferung nicht erstellen konnte, mit `step` `delivery`. `state` bleibt `failed`.

**Doku.**

- `docs/MaschinelleLieferung.md` unter «Status abfragen», beim Absatz zu `messages`: Scheitert die Verarbeitung nicht an einem Schritt, steht dort ihr Fehlerhinweis mit `step` `processing` und `error`. Für jeden Fehlerhinweis gilt: Endet auch der nächste Versuch mit `failed`, wendet sich der Client mit der Id an den Support.
- Swagger: `step` an `SubmissionMessage` nennt `processing`.
- `GLOSSARY.md`: Der Eintrag Fehlerhinweis nennt auch die Verarbeitung. Gibt es ihn noch nicht, legt diese Umsetzung ihn nur mit diesem Fall an.
- CHANGELOG unter Fixed: Wizard und Statusdokument nennen den Grund, die Statusabfrage im neuen Feld `failureNotice`.

## Prüfung

- `DtoMapperExtensionsTest` als Tabellentest über die Tabelle oben, je in vier Sprachen mit der Id.
- `ProcessingControllerTest`: Ein Lauf im Protokoll hat `Crashed` und einen `FailureReason` mit Serverpfad. Die serialisierte Antwort enthält den Fehlerhinweis mit der Id, aber nicht den Pfad.
- `SubmissionControllerTest`: Derselbe Lauf als Versuch meldet `failed` und in `messages` den Fehlerhinweis mit `processing` und `error`, ohne den Pfad.
- Cypress mit Intercept wie in `delivery.cy.ts`: Der Knoten der Verarbeitung zeigt `failureNotice` bei `state` `failed` und bei `cancelled`, nach zwei erneuten Starts mit `runOutcome` `shutDown` statt «Abgebrochen».
- Smoke-Test im Wizard und als maschinelle Lieferung, deren `messages` denselben Text mit `processing` und `error` enthält:
  - Technischer Fehler: Nach dem Start `<Storage:AssetsDirectory>/staging` durch eine Datei gleichen Namens ersetzen und angemeldet mit Lieferrecht eine Pipeline mit einer Ausgabe `Delivery` starten. Unter der Id zeigt das Protokoll im Admin-Portal die Exception.
  - Zeitüberschreitung: `Processing:JobTimeout` auf wenige Sekunden setzen und eine Verarbeitung mit einem längeren Schritt starten.
  - Herunterfahren, nur als maschinelle Lieferung: mit einem längeren Schritt starten, die Instanz sauber stoppen und wieder starten.
- CI ist grün, auch der Abgleich der generierten Typen.
