# Auswahl einer bestehenden Lieferung für XTF-Diff (#1078)

## Begriffe

**Starteingabe**: Was eine Pipeline beim Start einer Verarbeitung verlangt und weder aus dem Upload noch aus der Pipeline-Definition kommt. Hier eine Datei einer früheren Lieferung für einen XTF-Diff. Die Pipeline deklariert die Eingabe unter `start_inputs` mit Id, Typ, Anzeigenamen und `config`. Der Typ bestimmt, wer antwortet und welche Antworten erlaubt sind. Im Code: `StartInput`. Das Admin-Portal zeigt den Begriff im Protokoll, unter «Vorbereitung» und als Herkunft einer Eingabe.

_Übersetzungen_: EN start input, FR une entrée de démarrage, IT un input di avvio

**Erneuter Start**: Die neue Verarbeitung bekommt zusätzlich dieselben Antworten auf die Starteingaben wie die abgebrochene.

## Umsetzung

**Definition.** `start_inputs` kommt mit dem Typ `previous_delivery_asset_select` ins Schema und in `PipelineConfig`. Dessen `config` filtert, welche Dateien einer Lieferung zur Wahl stehen. Wie bei den Matchern gelten die Filter zusammen. Ein leerer Filter schränkt nichts ein:

- `fileExtensions`: die erlaubten Endungen.
- `deliveringStep`: ein Schritt derselben Pipeline. Zur Wahl stehen nur Dateien, die der Schritt in der früheren Lieferung geliefert hat. So fällt etwa das Fehlerprotokoll eines Validierungsschritts weg, und meist bleibt pro Lieferung eine Datei. Den liefernden Schritt nennt das Protokoll der früheren Lieferung (`RecordingArtifact` mit `Kind` `Delivery`), ohne dass geopilot eine Datei liest. Es zählt die Id des Schritts, auch wenn die frühere Lieferung mit einer anderen Pipeline lief, etwa vor dem Wechsel auf die Pipeline mit dem Diff. Die Auswahl von Lieferungen ohne Protokoll fällt mit `deliveringStep` weg (Lieferungen aus der Zeit vor dem Protokoll).

Beim Laden gelten die Prüfungen aus ADR 0018. Dazu prüft geopilot, dass `deliveringStep` einen Schritt derselben Pipeline nennt, der Dateien in die Lieferung gibt (Ausgabeaktion `Delivery`). Sonst bliebe die Auswahl immer leer. Als gelesen gilt eine Starteingabe nur, wenn ein Schritt sie mit `${start_input(id)}` als Eingabe nimmt. Nennt sie nur eine Condition, lehnt geopilot die Definition ab, denn niemand läse die gewählte Datei.

**Lauf.** `${start_input(id)}` ist eine weitere Quelle der Eingaben eines Schritts (`InputBinder`, `InputCompiler`). Ohne Antwort verhält die Quelle sich wie ein übersprungener Schritt: In einer Liste entfällt sie, ein einzelner Parameter bekommt `null`, wenn er es zulässt. Sonst scheitert der Schritt mit einer Meldung, die die Starteingabe nennt. Mit Antwort ist der Wert von `${start_input(id)}` die Datei des Assets als `IPipelineFile`. geopilot holt sie über `IAssetFileStore` erst, wenn ein Schritt sie liest, für jeden Schritt als eigene Kopie. Ist das Asset gelöscht, scheitert der Schritt.

Die Antworten gibt geopilot beim Lauf mit, neben den Dateien des Uploads. Dafür bekommt `IPipeline.Run` eine Überladung. Ein Plugin-Test übergibt sie an dieselbe Stelle. ADR 0018 sah dafür `PipelineFactory.Builder()` vor. Das geht nicht, weil geopilot eine Factory für alle Verarbeitungen baut, die Antworten aber zu einer Verarbeitung gehören.

In Conditions ist `[start_input.id]` die Datei oder `null` (`PipelineExtensions.ToExpressionParameters`), ohne dass geopilot die Datei holt. Die Doku nennt nur `== null` und `!= null`, wie bei Dateien aus Schritten. Bei den Werten einer Condition zeigt das Protokoll eine Datei mit ihrem Dateinamen statt dem Klassennamen, auch bei Dateien aus Schritten (`PipelineStep.RenderValue`).

**Auswahl.** `GET api/v1/mandate/{id}/startinputs` liefert die Starteingaben der Pipeline des Mandats mit Id, Typ und Anzeigenamen. Für `previous_delivery_asset_select` kommen alle wählbaren Lieferungen mit passender Datei dazu, die neueste zuerst. Jede hat Id, Datum und ihre passenden Dateien mit Asset-Id und Dateinamen. Wählbar ist eine nicht gelöschte Lieferung zum selben Mandat, nach derselben Regel wie der Vorgänger (`FilterDeliveriesVisibleTo`). Eine Starteingabe eines Typs, für den der Start keine Antwort annimmt, fehlt in der Liste.

Die Regel ist bewusst offen. Ein Mitglied liest über einen Schritt auch Dateien aus Lieferungen seiner Kolleginnen und Kollegen, auch erzeugte, die nie zum Download angeboten wurden. Ist ein Lieferant in mehreren Organisationen des Mandats, zählt seine Lieferung für alle. Beides ist erwünscht. Wer es trennen will, nutzt ein Konto pro Organisation.

Ohne Anmeldung ist die Liste leer. Ein Maschinen-Client gilt wie in der Mandatsübersicht als anonym. Darf der Aufrufer für das Mandat keine Verarbeitung starten (`GetMandateForSupplierAsync`), antwortet der Endpunkt mit 404, wie die Auswahl des Vorgängers bei einem fremden Mandat. So verrät er keine nicht öffentlichen Mandate.

Als `shortcut:` markiert: Der Endpunkt liefert alle wählbaren Lieferungen auf einmal, ohne Paging. Das braucht es erst, wenn eine Organisation in einem Mandat sehr viele Lieferungen hat.

**Wizard.** Nach der Wahl des Mandats ruft der Wizard die Starteingaben ab und fragt unter dem Mandat nach Lieferung und Datei. Vorausgewählt ist die neueste Lieferung und, wenn sie genau eine passende Datei hat, diese Datei. Hat sie mehrere, wählt der Lieferant selbst. Das weicht vom Issue ab, das immer eine Datei vorauswählt: Eine beliebige von mehreren könnte unbemerkt die falsche sein. Gibt es nichts zu wählen, zeigt der Wizard einen Hinweis. Feste Texte bleiben neutral («Lieferung», «Datei»), den Zweck nennt der Anzeigename aus der Pipeline.

Starten lässt sich erst, wenn der Abruf beendet ist, und nicht, solange eine Lieferung ohne Datei gewählt ist. Scheitert der Abruf, zeigt der Wizard den Fehler, und der Start läuft ohne Antwort. Lehnt geopilot den Start mit 400 ab, etwa weil die gewählte Lieferung inzwischen gelöscht ist, zeigt der Wizard den Fehler wie heute und lädt die Auswahl neu.

**Start.** `StartJobRequest` bekommt `startInputs` mit einem Objekt pro Starteingabe, bei `previous_delivery_asset_select` mit der Asset-Id (`assetId`). So kann ein weiterer Typ eigene Felder ergänzen, ohne den Aufruf zu brechen. `JobLifecycle.StartAsync` prüft jede Antwort mit der Regel ihres Typs und bindet sie wie die Lieferabsicht an den `ProcessingJob`. Ein fehlendes und ein nicht wählbares Asset lehnt geopilot mit 400 und derselben Meldung ab. Ebenso lehnt geopilot eine Antwort ohne Asset-Id ab, eine auf eine Id, die die Pipeline nicht als Starteingabe deklariert, und eine auf einen Typ, für den der Start keine Regel kennt. Jede Antwort eines Maschinen-Clients weist geopilot ebenso ab. Clients wählen vorerst nichts, könnten aber über den Start im Web antworten, denn die Regel der Auswahl zählt sie zu ihren Organisationen. Beim erneuten Start schickt der Wizard dieselben Antworten nochmals (`rerunProcessing`). Weist geopilot sie ab, bleibt die Verarbeitung abgebrochen wie bei einem abgelaufenen Upload.

**Protokoll.** Beim Start hält das Protokoll jede Starteingabe der Pipeline fest, wie ADR 0018 es verlangt: mit Lieferung, Asset, Dateiname und dem Hash aus der Abgabe (`Asset.FileHash`), oder ohne Antwort. Dafür kommt mit einer Migration die Tabelle `RecordingStartInputs` dazu, eine Zeile pro Starteingabe. So bleibt die Wahl sichtbar, auch wenn ein Schritt vor dem Diff scheitert und keiner sie liest. Dateiname und Hash bleiben, auch wenn die Lieferung gelöscht wird. Das Admin-Portal zeigt die Antworten unter «Vorbereitung», `GET api/v1/recording/{jobId}` als `startInputs`.

Liest ein Schritt eine Starteingabe, verzeichnet das Protokoll sie zudem als seine Eingabe mit der neuen Herkunft `StartInput` (`InputOrigin`). In `Reference` steht die Id der Starteingabe, dazu Dateiname, Grösse und der Hash aus der Antwort. Die Lieferung steht bei der Antwort vom Start.

Als `shortcut:` markiert: Den Hash rechnet geopilot beim Lesen nicht nach, wie heute bei Weitergabe und Upload. Prüfen müsste das die Ablage, für alle, die gelieferte Dateien lesen.

**Doku.** `docs/pipeline/Pipelines.md`, das Schema, `GLOSSARY.md` (Starteingabe, erneuter Start), `docs/Ausfuehrungsprotokoll.md` (Antworten beim Start, Herkunft `StartInput`), `docs/pipeline/pluginSystem.md` (Antworten an `IPipeline.Run`) und `docs/MaschinelleLieferung.md` (Starteingaben bleiben ohne Antwort). CHANGELOG unter Added: Pipelines can ask the supplier for a file of an earlier delivery before the start (`start_inputs`), and the execution protocol records the choice.

## Code-Review

- Neu in der Pipeline-Definition: `start_inputs`, `previous_delivery_asset_select` mit seinen Filtern, `${start_input(id)}`, `[start_input.id]` und die Prüfungen beim Laden.
- Neues Konzept: Starteingaben, an die Verarbeitung gebunden in `JobLifecycle.StartAsync`.
- Sicherheitsrelevant, weil es um Autorisierung geht und der Endpunkt anonym erreichbar ist: `GET api/v1/mandate/{id}/startinputs` und die Prüfung beim Start. Zu prüfen ist:
  - Wählbar sind nur Lieferungen der Organisationen des Lieferanten zum selben Mandat.
  - Ohne Anmeldung und für einen Maschinen-Client ist nichts wählbar, auch am Start im Web.
  - Ein Mandat, für das der Aufrufer nicht starten darf, ergibt 404.
  - Ein fehlendes und ein nicht erlaubtes Asset ergeben dieselbe Antwort.
  - Ein Schritt liest nur das geprüfte Asset.

## Prüfung

- Laden: Jede Prüfung beim Laden lehnt eine Definition ab, die sie verletzt, auch `deliveringStep` ohne Lieferung und eine Starteingabe, die nur eine Condition nennt.
- Lauf über `IPipeline.Run`: Mit Antwort bekommt der Schritt die Datei als eigene Kopie. Ohne Antwort entfällt sie in einer Liste, ein nullbarer Parameter bekommt `null`, ein anderer lässt den Schritt mit der Meldung scheitern, und `[start_input.id] == null` überspringt den Schritt.
- Auswahl und Start:
  - Eine Kollegin derselben Organisation kann die Lieferung ihres Kollegen wählen.
  - Nicht wählbar sind Lieferungen anderer Organisationen, anderer Mandate und gelöschte.
  - Eine Lieferung, die mit einer anderen Pipeline, aber demselben liefernden Schritt lief, ist wählbar.
  - Das Fehlerprotokoll eines Validierungsschritts steht nicht zur Wahl, und Lieferungen ohne passende Datei fehlen in der Liste.
  - Ohne Anmeldung und als Maschinen-Client ist die Liste leer, und ein Start mit Antwort ergibt 400. Ein Mandat, für das der Aufrufer nicht starten darf, ergibt 404.
  - Ein fremdes und ein erfundenes Asset ergeben dieselbe Antwort.
- Ein nach dem Start gelöschtes Asset lässt den Schritt scheitern.
- Protokoll: Die Wahl steht beim Start, auch wenn ein Schritt vor dem Diff scheitert. Ohne Wahl steht die Starteingabe ohne Antwort da. Der lesende Schritt zeigt die Eingabe mit Datei und Hash. Beides bleibt nach dem Löschen der Lieferung.
- Cypress: Vorauswahl übernehmen, ändern und entfernen. Hinweis, wenn es nichts zu wählen gibt. Kein Start vor dem Ende des Abrufs und mit einer Lieferung ohne Datei. Nach einer 400 lädt die Auswahl neu. Der erneute Start schickt dieselbe Antwort.
- Smoke-Test lokal mit einer Pipeline mit XTF Diff: ein XTF liefern, eine geänderte Fassung hochladen, die frühere Lieferung wählen, die Differenz herunterladen.
